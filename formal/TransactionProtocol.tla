----------------------------- MODULE TransactionProtocol -----------------------------
(***
 Conduit transaction lifecycle — formal model of the core request execution
 framework: Server.SharedKernel/MediatR/TransactionBehavior.cs,
 Server.SharedKernel/Persistence/IUnitOfWork.cs and
 Server.Infrastructure/Data/UnitOfWork.cs (EF Core execution strategy),
 with Server.SharedKernel/MediatR/ExceptionHandlingBehavior.cs inside it.

 The contract under test (the intended framework semantics, per
 IUnitOfWork's documentation and TransactionBehavior's commit/rollback
 rule):

   * A command request opens a transaction; the handler runs inside it;
     a successful Result (Ok/Created/NoContent) authorizes the commit, an
     unsuccessful Result authorizes the rollback.
   * The unit of work wraps the whole lifecycle in the EF Core execution
     strategy: a retryable database exception on an attempt may be retried;
     a logical command may have multiple attempts, each with fresh
     transactional state.
   * A completed attempt disposes its transaction and audit scope, and its
     outcome is recorded — committed, rolled back, or honestly ambiguous.

 Implementation facts this model encodes (from the source, 2026-12-15):

   1. TransactionBehavior delegates everything to
      UnitOfWork.ExecuteInTransactionAsync; the commit/rollback decision is
      `result.IsSuccess` (Status \in {Ok, Created, NoContent}).
   2. UnitOfWork's strategy lambda: BeginTransactionAsync, then AuditScope
      creation, then try { operation; success -> CommitAsync (through the
      CommitOwnedTransactionAsync seam — round-6 §2; the commit captures
      bind to THAT statement) + audit fields; failure Result ->
      RollbackAsync + audit fields } catch { bounded-token RollbackAsync +
      the Exception field + the record PERSISTS (D-E — no discard) +
      rethrow of the ORIGINAL exception (a failed cleanup never masks it,
      D-X). Round-6 §2 — the exception path's classification: a
      PRE-COMMIT failure with a confirmed cleanup establishes RolledBack
      (the transaction was open; the rollback settled it); a failure AFTER
      the commit was ISSUED keeps the classification ABSENT and records
      the CommitIssued fact — the cleanup's outcome does not establish the
      commit's outcome (the provider's rollback-after-commit can silently
      no-op on a completed transaction: SA1 Q1's three outcomes). The
      await-using disposals (transaction, then audit scope) run at lambda
      end — outside the try/catch.
   3. ExceptionHandlingBehavior is registered INSIDE TransactionBehavior
      (MediatRConfigs order: Tracing, Logging, Transaction,
      ExceptionHandling, handler; MediatR reverses DI order so first-
      registered is outermost). Ordinary handler exceptions are converted
      to Results — DbUpdateConcurrency/duplicate-key -> Conflict,
      command timeout -> Unavailable, OperationCanceledException -> Canceled
      (D-H: an environmental, expected end, not an internal failure),
      everything else -> CriticalError. TransientRetryException and
      transient SqlExceptions are deliberately rethrown so the EF Core
      execution strategy can retry the complete attempt; the global
      exception handler maps final failure after retries are exhausted.
   4. The provider is configured with UseSqlServer and
      EnableRetryOnFailure(maxRetryCount: 1), so CreateExecutionStrategy()
      retries once: two total attempts. MaxAttempts=2/TRUE is the configured
      reality; 1/FALSE is the historical single-attempt control.
   5. Handlers flush through the repositories inside the open transaction
      (Ardalis RepositoryBase auto-saves per mutation), so the handler's
      effects are written before any commit decision; a rollback undoes
      the rows. Effect 1 is contractually exactly-once — the framework
      offers no idempotency mechanism, the guarantee must come from the
      database (UniqueConstraintOnEffect1). Effect 2 duplicates harmlessly.
   6. The audit DatabaseTransactionEvent is written on the commit path
      (TransactionStatus=Committed), on the failure-Result path
      (RolledBack) and — since round 4 (D-E) — on the exception path too.
      Round-6 §2 — the exception path's classification: pre-commit failure
      + confirmed cleanup -> RolledBack; commit-issued failure -> NO
      classification plus the CommitIssued fact (the cleanup cannot
      establish the commit's outcome); cleanup itself failed -> no
      classification. Every exception-path record carries the Exception
      field. The pre-round-4 implementation DISCARDED the exception-path
      record; the auditDiscarded variable retains that historical fact
      (constant FALSE). Audit scope lifecycle independence is Milestone
      C's subject (TransactionAudit.tla).
   7. Rollback (cleanup) runs on an INDEPENDENT, bounded cancellation
      token (D-X) — a cancelled request token no longer abandons or masks
      the cleanup; CancelAbandonsCleanup models the abandoned-cleanup
      hazard of the pre-round-4 supplied-token behaviour. The
      ambiguous-commit window (commit lands, acknowledgement lost) is real
      for SQL Server (CommitAckLost).
    8. The admission boundary (round-5 §2): TransactionBehavior observes the
       request token ONCE at entry — an already-cancelled request returns
       Result.Canceled without acquiring a transaction, executing the handler
       or writing a record (CancelBeforeEntry: settled, unrecorded).
       Cancellation racing the guard (firing after the entry observation)
       admits the attempt: BeginAttempt1 proceeds, the handler observes the
       token, cleanup settles the owned state — TLC's nondeterminism between
       CancelBeforeEntry and BeginAttempt1 from the same cancelled-at-Idle
       state represents exactly that race. Round 4 had production open a
       transaction for every admitted request (D-X's CancellationToken.None
       begin) because the model had no cancelled-before-begin state; round 5
       reversed the accommodation — the model gained the state, production
       gained the guard, and the independent cleanup bound is PRESERVED (it
       guards cleanup AFTER ownership, not admission).
       PreCancelledAdmitted = TRUE is the round-4 defect world (no guard —
       the already-cancelled request still begins an attempt): the control's
       regression fixture, caught by the witness PreCancelledSettlesUnrecorded.

 Refinement notes (deliberately left to C# refinements, documented here):
   * After CommitAckLost the pre-round-4 implementation's catch ran
     RollbackAsync on an already-completed transaction, which threw and
     masked the original exception; the corrected implementation records
     the honest outcome and rethrows the original. Round-6 §2 refined the
     classification rule: the rollback-after-commit has three provider
     outcomes (real wire rollback / silent no-op on the completed
     transaction / throw — SA1 Q1), so a confirmed cleanup does NOT
     establish "the commit did not land": any failure after the commit was
     issued leaves the record unclassified (with the CommitIssued fact),
     whatever the cleanup did. The model records the honest outcome
     (Ambiguous) instead of the exception-masking dance.
   * Which exception escapes (and thus which HTTP provenance the client
     sees) is Milestone B's subject (RequestPipeline.tla).

 TOCTOU / split points (deliberately NOT atomic):
   * CommitIssued (decision: the commit call runs) vs CommitConfirmed
     (observation: the acknowledgement arrives) — the environment may lose
     the acknowledgement between them.
   * HandlerCompleted (the operation declaration completes — every
     outcome — with the ACTUAL returned Result status captured at that
     boundary) vs the hidden result branch (HandlerSucceeds / HandlerFails /
     HandlerThrows* / HandlerDuplicateEffect1) vs the commit/rollback
     decision that consumes the result. The branch is not observed at a
     single C# statement, but it is no longer unconstrained: each branch
     requires the observed outcome (observedOutcome, mapped from the
     captured status) to equal its own, so a hidden branch cannot
     substitute an outcome the observation contradicts. The recorded
     commit/rollback path then confirms the permitted branch —
     CommitIssued's guard requires IsSuccess, RollbackIssued's ~IsSuccess.
   * Attempt end vs the strategy's retry decision: RetryIsolation requires
     the next attempt to start from fresh transactional state.

 Mutation knobs (constants) — each defect setting is a regression fixture
 proving the corresponding property catches the defect:
   CommitRequiresSuccess     FALSE = the commit path ignores the handler
                             result (NoCommitOnFailure must catch it).
   RetryOnTransientFailure   TRUE = the configured SQL Server execution
                             strategy retries retryable attempt ends. FALSE =
                             the historical single-attempt control.
   UniqueConstraintOnEffect1 FALSE = effect 1 has no database uniqueness
                             guarantee (NoDuplicateEffects must catch the
                             duplicate). TRUE = the database carries the
                             exactly-once guarantee.
   MaxAttempts               attempt bound (1..3). The configured production
                             scenario uses 2 (one retry); 1 is the historical
                             single-attempt control.
   DisposalCanFail           TRUE = the attempt's disposal does not
                             complete (TransactionCleanup must catch it).
   CancelAbandonsCleanup     TRUE = cancellation mid-rollback abandons the
                             cleanup silently (CancellationSafety must
                             catch it).
   PrematureSuccess          TRUE = the command settles as committed
                             before the acknowledgement confirms
                             (SuccessRequiresCommit must catch it).
   MisreportAmbiguous        TRUE = an ambiguous commit is represented as
   AsRolledBack              rolled back (OutcomeSoundness must catch it).
   ObservationManufacturesHistory
                             TRUE = a defective durable read creates durable
                             effects instead of revealing them (the temporal
                             ObservationDoesNotMutateReality property catches it).
   RetryCarriesState         TRUE = a retry inherits the previous attempt's
                             transactional state (RetryIsolation must catch
                             it).
   ProtocolEnabled           FALSE = attempts never begin (the
                             liveness-blocking control: blocking every
                             request must fail the witnesses).
   PreCancelledAdmitted      TRUE = the round-4 defect world: the entry
                             guard does not exist — an already-cancelled
                             request still begins an attempt (the witness
                             PreCancelledSettlesUnrecorded must catch it).
   CancelAtEntry             FALSE = the environment cannot cancel before
                             any attempt (the liveness world: the attempt
                             narrative assumes the request is not cancelled
                             at entry — the guard path is verified by the
                             trace stage and the pre-cancelled control
                             instead). TRUE elsewhere: the cancel-vs-begin
                             race exists and the admission guard resolves it.

 Assumptions (liveness spec only):
   A1 WF_vars(StrategyProgress)  — the strategy does not postpone a begun
      attempt's settlement forever.
   A2 SF_vars(CleanupSettles)    — a rollback or disposal that starts
      eventually settles. NOTE: CleanupSettles ⊆ StrategyProgress, so A2
      is subsumed by A1's weak fairness EXCEPT for the strong-fairness
      upgrade it carries (SF fires on ANY infinitely often enabled
      occurrence, WF only on an enabled step that is actually taken):
      A2 is kept deliberately — cleanup settles even under the weaker
      scheduling A1 alone would allow. The redundancy is a strength
      upgrade, not an inconsistency.

 Property inventory (stable ids; formal/verification/requirements.json):
   SAFETY   TypeOK
            NoCommitOnFailure        a failed handler result cannot authorize
                                     a commit
            SuccessRequiresCommit    the command settles as committed only
                                     with a confirmed commit
            SingleTerminalOutcome    an attempt is never recorded committed
                                     and rolled back
            TransactionCleanup       a completed attempt retains no owned,
                                     undisposed transaction
            CancellationSafety       cancellation cannot silently abandon
                                     required cleanup
            RetryIsolation           a subsequent attempt inherits no
                                     invalid transactional state
            NoDuplicateEffects       effect 1 commits at most once across
                                     the command's attempts
            OutcomeSoundness         an ambiguous outcome is never recorded
                                     as confirmed or rolled back
   PROGRESS Settles (every begun attempt settles)
   WITNESS  WitnessAttempted, WitnessCommitted, WitnessRolledBack,
            WitnessRetried, WitnessAmbiguousCommit,
            PreCancelledSettlesUnrecorded
   CONTROLS (each expected-rejected, diagnostic pinned in
             formal/verification/requirements.json)
            TransactionControlCommit.cfg      CommitRequiresSuccess FALSE
                                              -> NoCommitOnFailure
            TransactionControlNoUnique.cfg    UniqueConstraintOnEffect1 FALSE
                                              -> NoDuplicateEffects
            TransactionControlAmbiguous.cfg   MisreportAmbiguousAsRolledBack
                                              TRUE -> OutcomeSoundness
            TransactionControlRetryState.cfg  RetryCarriesState TRUE
                                              -> RetryIsolation
            TransactionControlCleanup.cfg     DisposalCanFail TRUE
                                              -> TransactionCleanup
            TransactionControlCancel.cfg      CancelAbandonsCleanup TRUE
                                              -> CancellationSafety
            TransactionControlPremature.cfg   PrematureSuccess TRUE
                                              -> SuccessRequiresCommit
            TransactionNoProgress.cfg         ProtocolEnabled FALSE
                                              (witness spec) -> WitnessAttempted
            TransactionControlPreCancelled.cfg
                                              PreCancelledAdmitted TRUE
                                              (witness spec) -> PreCancelledSettlesUnrecorded
 ***)

EXTENDS Integers, FiniteSets, TLC, ResultVocab

CONSTANTS
    CommitRequiresSuccess,      \* TRUE: the commit path requires handler success.
    RetryOnTransientFailure,    \* TRUE: the strategy retries retryable attempt ends.
    UniqueConstraintOnEffect1,  \* TRUE: the database carries effect 1's exactly-once guarantee.
    MaxAttempts,                \* attempt bound: 2 = configured one-retry production bound.
    DisposalCanFail,            \* TRUE: disposal can fail to complete.
    CancelAbandonsCleanup,      \* TRUE: cancellation mid-rollback abandons cleanup.
    PrematureSuccess,           \* TRUE: settle as committed before confirmation.
    MisreportAmbiguousAsRolledBack, \* TRUE: represent an ambiguous commit as rolled back.
    ObservationManufacturesHistory, \* TRUE: a defective durable read creates durable effects.
    RetryCarriesState,          \* TRUE: a retry inherits the previous attempt's state.
    ProtocolEnabled,            \* TRUE: requests begin attempts (progress knob).
    PreCancelledAdmitted,       \* TRUE: no entry guard — cancelled requests still begin (defect world).
    CancelAtEntry,              \* TRUE: the environment may cancel before any attempt — the
                                \* race the admission guard resolves. FALSE in the liveness
                                \* world: the attempt narrative assumes the request is not
                                \* cancelled at entry (the guard path is verified by the trace
                                \* stage and the pre-cancelled control, not by the
                                \* attempt-narrative witnesses).
    AllowDoubleTerminal         \* TRUE: a second durable observation may record a
                                \* different terminal outcome for the same attempt (defect world).

VARIABLES
    attemptNo,          \* 0 = no attempt begun; 1..MaxAttempts the current attempt
    txState,            \* "Idle"|"Opening"|"Open"|"Handler"|"Deciding"|"Committing"|"RollingBack"|"Disposing"|"AttemptDone"
    handlerResult,      \* "Pending"|"Success"|"Failure"|"Conflict"|"Unavailable"|"Critical"|"Canceled"
    dbOutcome,          \* application knowledge of the database outcome; "Ambiguous" means unobserved
    actualDbOutcome,    \* independent durable database outcome for the current attempt
    committedOutcome,   \* caller's settled/known outcome; "None" means no confirmed classification
    committedAttempts,  \* application records of committed attempts (SUBSET of 1..3)
    rolledBackAttempts, \* application records of rolled-back attempts (SUBSET of 1..3)
    durableCommittedAttempts, \* actual per-attempt durable commits (SUBSET of 1..3)
    durableRolledBackAttempts, \* actual per-attempt durable rollbacks (SUBSET of 1..3)
    cancelled,          \* the request's cancellation token has fired
    cancelDuringCleanup,\* the token fired while cleanup was in flight
    effects1Commits,    \* how many attempts durably committed effect 1 (0..MaxAttempts)
    effects2Commits,    \* how many attempts durably committed effect 2 (0..MaxAttempts)
    observationChangedEffects, \* TRUE when the defective durable read created history
    ownedTx,            \* the current attempt still owns a transaction
    auditDiscarded,     \* the current attempt's exception path discarded the audit scope
                         \* (pre-round-4 fact; D-E records instead — constant FALSE)
    disposed,           \* the current attempt's transaction was disposed
    observedOutcome     \* the handler result status OBSERVED at the operation
                        \* declaration's completion boundary — the actual
                        \* returned Result's status, mapped through OutcomeOf.
                        \* "Unobserved" = the current attempt's handler has not
                        \* completed (or the observation has not been recorded).

vars == <<attemptNo, txState, handlerResult, dbOutcome, actualDbOutcome, committedOutcome,
         committedAttempts, rolledBackAttempts, durableCommittedAttempts,
         durableRolledBackAttempts, cancelled, cancelDuringCleanup,
         effects1Commits, effects2Commits, observationChangedEffects,
         ownedTx, auditDiscarded, disposed, observedOutcome>>

TxStates == {"Idle", "Opening", "Open", "Handler", "Deciding", "Committing",
             "RollingBack", "TransientRollingBack", "Disposing", "AttemptDone"}
Outcomes == {"None", "Committed", "RolledBack", "Ambiguous"}
SettledOutcomes == {"None", "Committed", "RolledBack"}

(* The observed handler-outcome vocabulary. The completion boundary captures
   the ACTUAL returned Result's status (result.Status.ToString()); OutcomeOf
   maps it to the handler-outcome abstraction used by the result branches.
   The mapping is implementation-faithful: Result.IsSuccess holds for Ok,
   Created and NoContent (Server.SharedKernel/Result/Result.cs), so those
   map to "Success"; ExceptionHandlingBehavior's conversion targets map to
   their outcome names (Canceled included — D-H); every other status is a
   plain unsuccessful Result ("Failure"). "Unobserved" means the observation
   has not happened yet. *)
ObservedStatuses == {"Ok", "Created", "NoContent", "Error", "NotFound",
                     "Invalid", "Unauthorized", "Forbidden", "Conflict",
                     "CriticalError", "Unavailable", "Canceled"}
ObservedOutcomes == {"Unobserved", "Success", "Failure", "Conflict",
                     "Unavailable", "Critical", "Canceled"}
SettledStatuses == {"Committed", "RolledBack", "Absent", "NoRecord"}
OutcomeOf(status) ==
    CASE status = "Ok" -> "Success"
    [] status = "Created" -> "Success"
    [] status = "NoContent" -> "Success"
    [] status = "Conflict" -> "Conflict"
    [] status = "Unavailable" -> "Unavailable"
    [] status = "CriticalError" -> "Critical"
    [] status = "Canceled" -> "Canceled"
    [] OTHER -> "Failure"
AttemptNums == 1..3

(* The framework's success rule (Result.IsSuccess) and the Results set
   come from ResultVocab — the shared vocabulary: Success -> Ok;
   Failure, Conflict, Unavailable, Critical -> unsuccessful Results. *)

Init == 
    /\ attemptNo = 0
    /\ txState = "Idle"
    /\ handlerResult = "Pending"
    /\ dbOutcome = "None"
    /\ actualDbOutcome = "None"
    /\ committedOutcome = "None"
    /\ committedAttempts = {}
    /\ rolledBackAttempts = {}
    /\ durableCommittedAttempts = {}
    /\ durableRolledBackAttempts = {}
    /\ cancelled = FALSE
    /\ cancelDuringCleanup = FALSE
    /\ effects1Commits = 0
    /\ effects2Commits = 0
    /\ observationChangedEffects = FALSE
    /\ ownedTx = FALSE
    /\ auditDiscarded = FALSE
    (* Deliberate deviation from the house "pin booleans FALSE" rule: the
       transaction does not exist yet at Init, so there is nothing to
       dispose — TRUE expresses "no undisposed transaction remains" and is
       re-pinned FALSE by BeginAttempt1 (the only Idle exit) before any
       invariant's antecedent can observe it. Verified safe either way. *)
    /\ disposed = TRUE
    /\ observedOutcome = "Unobserved"

(* -----------------------------------------------------------------------
   Request entry + the strategy's retry. TransactionBehavior: commands only
   (queries bypass — Milestone B). The retry starts attempt n+1; with the
   knob on, fresh transactional state (RetryIsolation); the mutant carries
   the previous attempt's state over.
   ----------------------------------------------------------------------- *)
(* @link {"bind":[{"id":"ConduitTransaction::BeginAttempt1","source":{"symbol":"M:Server.SharedKernel.MediatR.TransactionBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogInformation(\"Starting journaled command execution for {RequestName}\", typeof(TRequest).Name);"}}],"capture":[{"binding":"ConduitTransaction::BeginAttempt1","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition"}]} *)
BeginAttempt1 ==
    /\ ProtocolEnabled
    /\ attemptNo = 0
    /\ attemptNo' = 1
    /\ txState' = "Opening"
    /\ handlerResult' = "Pending"
    /\ dbOutcome' = "None"
    /\ actualDbOutcome' = "None"
    /\ observedOutcome' = "Unobserved"
    /\ ownedTx' = FALSE
    /\ auditDiscarded' = FALSE
    /\ disposed' = FALSE
    /\ UNCHANGED <<committedOutcome, committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts,
                   cancelled, cancelDuringCleanup, effects1Commits,
                   effects2Commits, observationChangedEffects>>

RetryAttempt(n) ==
    /\ ProtocolEnabled
    /\ RetryOnTransientFailure
    /\ txState = "AttemptDone"
    /\ committedOutcome = "None"        \* nothing settled -> retryable end
    /\ attemptNo = n
    /\ n < MaxAttempts
    /\ attemptNo' = n + 1
    /\ txState' = "Opening"
    /\ handlerResult' = (IF RetryCarriesState THEN handlerResult ELSE "Pending")
    /\ dbOutcome' = (IF RetryCarriesState THEN dbOutcome ELSE "None")
    /\ actualDbOutcome' = "None"
    /\ observedOutcome' = "Unobserved"   \* the new attempt's handler has not run
    /\ ownedTx' = FALSE
    /\ auditDiscarded' = FALSE
    /\ disposed' = FALSE
    /\ UNCHANGED <<committedOutcome, committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts,
                   cancelled, cancelDuringCleanup, effects1Commits,
                   effects2Commits, observationChangedEffects>>

(* Nullary wrapper used by the correspondence hidden-action manifest. TlaLink
   represents a hidden unary action as an existential over actor values; the
   retry action's argument is an attempt number, not an actor. *)
RetryAttemptHidden == \E n \in AttemptNums : RetryAttempt(n)

(* -----------------------------------------------------------------------
   Transaction creation. BeginTransactionAsync and AuditScope creation run
   OUTSIDE the try/catch: a creation failure has no transaction to clean
   and propagates to the strategy as an exception (the attempt ends; with
   retries live it is retryable).
   ----------------------------------------------------------------------- *)
(* @link {"bind":[{"id":"ConduitTransaction::TransactionCreated","source":{"symbol":"M:Server.Infrastructure.Data.CommandRetryCoordinator.ExecuteAsync``1(Server.SharedKernel.Persistence.CommandExecutionContext,System.Func{System.IServiceProvider,System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"unitOfWork.ReserveCommand(command, attemptId);"}}],"capture":[{"binding":"ConduitTransaction::TransactionCreated","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition"}]} *)
TransactionCreated ==
    /\ txState = "Opening"
    /\ txState' = "Open"
    /\ ownedTx' = TRUE
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   auditDiscarded, disposed,
                   observedOutcome>>

TransactionCreationFails ==
    /\ txState = "Opening"
    /\ txState' = "AttemptDone"
    /\ dbOutcome' = "RolledBack"        \* nothing durable; the attempt ended
    /\ actualDbOutcome' = "RolledBack"
    /\ rolledBackAttempts' = rolledBackAttempts \cup {attemptNo}
    /\ durableRolledBackAttempts' = durableRolledBackAttempts \cup {attemptNo}
    /\ disposed' = TRUE                \* nothing was opened; cleanup trivially complete
    /\ UNCHANGED <<attemptNo, handlerResult, committedOutcome, committedAttempts,
                   durableCommittedAttempts, cancelled, cancelDuringCleanup,
                   effects1Commits, effects2Commits, observationChangedEffects,
                   ownedTx, auditDiscarded, observedOutcome>>

(* @link {"bind":[{"id":"ConduitTransaction::HandlerRunning","source":{"symbol":"M:Server.Infrastructure.Data.CommandRetryCoordinator.ExecuteAsync``1(Server.SharedKernel.Persistence.CommandExecutionContext,System.Func{System.IServiceProvider,System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogDebug(\"Logical command transaction started for {CommandId} on attempt {Attempt}\", command.CommandId, attempt);"}}],"capture":[{"binding":"ConduitTransaction::HandlerRunning","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition"}]} *)
HandlerRunning ==
    /\ txState = "Open"
    /\ handlerResult = "Pending"
    /\ txState' = "Handler"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, committedOutcome, committedAttempts,
                   rolledBackAttempts, durableCommittedAttempts, durableRolledBackAttempts,
                   cancelled, cancelDuringCleanup, effects1Commits, effects2Commits,
                   observationChangedEffects, actualDbOutcome, ownedTx, auditDiscarded,
                   disposed, observedOutcome>>

(* The handler's declaration completes — on EVERY outcome — and the capture
   records the ACTUAL returned Result's status at that boundary (before the
   commit/rollback decision). Completion alone is evidence of completion,
   not of success; the captured status is what independently observes the
   handler outcome. The hidden result branches below are constrained by the
   observed outcome (observedOutcome), so the transaction decision can no
   longer retroactively determine — or the hidden branch substitute — the
   handler's result: an implementation that commits an unsuccessful Result
   is rejected because the observed status contradicts the commit branch. *)
(* @link {"bind":[{"id":"ConduitTransaction::HandlerCompleted","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.ExecuteInTransactionAsync``1(System.Func{System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"LocalDeclarationStatement","tokens":"string observedStatus = result.Status . ToString ( ) ;"}}],"capture":[{"binding":"ConduitTransaction::HandlerCompleted","actor":"\"pipeline\"","operation":"\"transaction\"","point":"complete","classification":"transition","reason":"The unit of work observes the actual returned Result before choosing commit or rollback."}]} *)
HandlerCompleted ==
    /\ txState = "Handler"
    /\ txState' = "Deciding"
    /\ UNCHANGED <<attemptNo, handlerResult, observedOutcome, dbOutcome,
                   committedOutcome, committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts,
                   cancelled, cancelDuringCleanup, effects1Commits,
                   effects2Commits, observationChangedEffects, actualDbOutcome, ownedTx, auditDiscarded, disposed>>

(* The observed handler outcome: the statement that follows the operation
   declaration records the ACTUAL returned Result's status in a local
   (`string observedStatus = result.Status.ToString();`) BEFORE the
   commit/rollback decision. The captured local is the handler outcome
   observed independently of the transaction decision — the hidden result
   branches below require the mapped observed outcome to equal their own,
   so neither the decision nor a hidden branch can substitute an outcome
   the observation contradicts. *)
(* @link {"bind":[{"id":"ConduitTransaction::HandlerOutcomeObserved","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.ExecuteInTransactionAsync``1(System.Func{System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"LocalDeclarationStatement","tokens":"string observedStatus = result.Status.ToString();"}}],"capture":[{"binding":"ConduitTransaction::HandlerOutcomeObserved","actor":"\"pipeline\"","operation":"\"transaction\"","point":"complete","classification":"transition","arguments":["observedStatus"],"reason":"The actual returned Result status captured from the local at the completion boundary — before the commit/rollback decision; the observed outcome constrains the hidden result branch."}]} *)
HandlerOutcomeObserved(status) ==
    /\ txState = "Deciding"
    /\ observedOutcome = "Unobserved"   \* once per attempt: the bound C#
                                         \* statement executes exactly once;
                                         \* without this guard the observation
                                         \* could re-fire and overwrite the
                                         \* outcome, stalling "Deciding"
    /\ observedOutcome' = OutcomeOf(status)
    /\ UNCHANGED <<attemptNo, txState, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed>>

(* -----------------------------------------------------------------------
   The result branch — HIDDEN from the trace (scope.json declares these
   hidden): the branch token is shared between outcomes, so no single
   C# statement discriminates it. Each branch now requires the OUTCOME
   OBSERVED at the completion boundary (observedOutcome, captured from
   the actual returned Result status) to equal its own outcome — a hidden
   branch can no longer substitute an outcome the observation contradicts,
   and the recorded commit/rollback path merely confirms what the observed
   outcome already permits. Each branch fires from the completed state
   (result Pending) and records the handler's Result.
   ----------------------------------------------------------------------- *)

(* The handler succeeds and writes both effects (pending until commit).
   With the uniqueness guarantee live and effect 1 already committed by a
   previous attempt, the handler's write hits the constraint instead —
   HandlerDuplicateEffect1. *)
HandlerSucceeds ==
    /\ txState = "Deciding"
    /\ handlerResult = "Pending"
    /\ observedOutcome = "Success"
    /\ (~UniqueConstraintOnEffect1 \/ effects1Commits = 0)
    /\ handlerResult' = "Success"
    /\ UNCHANGED <<attemptNo, txState, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* A previous attempt committed effect 1 and the database carries the
   guarantee: this attempt's write violates it — a duplicate-key
   DbUpdateException, which ExceptionHandlingBehavior maps to Conflict. *)
HandlerDuplicateEffect1 ==
    /\ txState = "Deciding"
    /\ handlerResult = "Pending"
    /\ observedOutcome = "Conflict"
    /\ UniqueConstraintOnEffect1
    /\ effects1Commits >= 1
    /\ handlerResult' = "Conflict"
    /\ UNCHANGED <<attemptNo, txState, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* The handler returns an unsuccessful Result (the framework's normal
   failure path — no exception, no retry): rollback follows. *)
HandlerFails ==
    /\ txState = "Deciding"
    /\ handlerResult = "Pending"
    /\ observedOutcome = "Failure"
    /\ handlerResult' = "Failure"
    /\ UNCHANGED <<attemptNo, txState, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* A transient handler exception that ExceptionHandlingBehavior deliberately
   rethrows. Unlike an ordinary exception-to-Result conversion, the unit of
   work's catch rolls back and rethrows to the execution strategy. The
   distinct rollback state keeps the attempt's persisted RolledBack fact
   separate from the caller's unsettled outcome, which remains None so the
   strategy may retry. *)
HandlerTransientFailure ==
    /\ txState = "Handler"
    /\ txState' = "TransientRollingBack"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed, observedOutcome>>

HandlerTransientRollbackConfirmed ==
    /\ txState = "TransientRollingBack"
    /\ dbOutcome' = "RolledBack"
    /\ actualDbOutcome' = "RolledBack"
    /\ rolledBackAttempts' = rolledBackAttempts \cup {attemptNo}
    /\ durableRolledBackAttempts' = durableRolledBackAttempts \cup {attemptNo}
    /\ txState' = "Disposing"
    /\ UNCHANGED <<attemptNo, handlerResult, committedOutcome, committedAttempts,
                   durableCommittedAttempts, cancelled, cancelDuringCleanup,
                   effects1Commits, effects2Commits, observationChangedEffects,
                   ownedTx, auditDiscarded, disposed, observedOutcome>>

(* ExceptionHandlingBehavior's classification of an ordinary handler
   exception — these mapped outcomes are UNSUCCESSFUL Results, so the
   strategy sees normal completion and the attempt rolls back. Transient
   exceptions rethrown by the behavior use HandlerTransientFailure instead. *)
HandlerThrowsConflict ==
    /\ txState = "Deciding"
    /\ handlerResult = "Pending"
    /\ observedOutcome = "Conflict"
    /\ handlerResult' = "Conflict"
    /\ UNCHANGED <<attemptNo, txState, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

HandlerThrowsUnavailable ==
    /\ txState = "Deciding"
    /\ handlerResult = "Pending"
    /\ observedOutcome = "Unavailable"
    /\ handlerResult' = "Unavailable"
    /\ UNCHANGED <<attemptNo, txState, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* Ordinary exceptions become CriticalError. Transient database exceptions
   and TransientRetryException instead take HandlerTransientFailure above,
   because ExceptionHandlingBehavior rethrows them to the execution strategy.
   OperationCanceledException is NO LONGER among them: D-H classifies it as
   Canceled (an environmental, expected end), so the HTTP provenance and the
   audit classification stay truthful. *)
HandlerThrowsCritical ==
    /\ txState = "Deciding"
    /\ handlerResult = "Pending"
    /\ observedOutcome = "Critical"
    /\ handlerResult' = "Critical"
    /\ UNCHANGED <<attemptNo, txState, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

HandlerThrowsCanceled ==
    /\ txState = "Deciding"
    /\ handlerResult = "Pending"
    /\ observedOutcome = "Canceled"
    /\ handlerResult' = "Canceled"
    /\ UNCHANGED <<attemptNo, txState, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* -----------------------------------------------------------------------
   The commit path: decision (CommitIssued) vs observation
   (CommitConfirmed) — the acknowledgement may be lost between them.
   ----------------------------------------------------------------------- *)
(* @link {"bind":[{"id":"ConduitTransaction::CommitIssued","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.CommitOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await transaction.CommitAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitTransaction::CommitIssued","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition"}]} *)
CommitIssued ==
    /\ txState = "Deciding"
    /\ (CommitRequiresSuccess => IsSuccess(handlerResult))
    /\ txState' = "Committing"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* The database durably committed; the acknowledgement arrives. The
   attempt's outcome is recorded committed; the audit scope carries
   TransactionStatus=Committed (written at disposal — Milestone C). *)
(* @link {"bind":[{"id":"ConduitTransaction::CommitConfirmed","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.CommitOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await transaction.CommitAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitTransaction::CommitConfirmed","actor":"\"pipeline\"","operation":"\"transaction\"","point":"commit","classification":"transition"}]} *)
CommitConfirmed ==
    /\ txState = "Committing"
    /\ dbOutcome = "None"
    /\ actualDbOutcome = "None"
    /\ dbOutcome' = "Committed"
    /\ actualDbOutcome' = "Committed"
    /\ committedOutcome' = "Committed"
    /\ committedAttempts' = committedAttempts \cup {attemptNo}
    /\ durableCommittedAttempts' = durableCommittedAttempts \cup {attemptNo}
    /\ effects1Commits' = effects1Commits + 1
    /\ effects2Commits' = effects2Commits + 1
    /\ txState' = "Disposing"
    /\ UNCHANGED <<attemptNo, handlerResult, cancelled, cancelDuringCleanup,
                   rolledBackAttempts, durableRolledBackAttempts, ownedTx,
                   auditDiscarded, disposed, observedOutcome,
                   observationChangedEffects>>

(* The mutant's premature success: the command settles as committed while
   the acknowledgement is still outstanding. *)
PrematureSuccessSettle ==
    /\ PrematureSuccess
    /\ txState = "Committing"
    /\ committedOutcome' = "Committed"
    /\ UNCHANGED <<attemptNo, txState, handlerResult, dbOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* The environment's ambiguous commit: the database durably committed but
   the acknowledgement was lost (CommitAsync threw or timed out). The
   implementation's catch runs its rollback on the completed transaction —
   three provider outcomes (SA1 Q1): a real wire rollback, a SILENT NO-OP
   on the completed transaction, or a throw on the dead-connection zombie
   probe. The caller cannot tell the first two apart, so round-6 §2: the
   record claims NO classification whatever the cleanup did (it persists —
   D-E — carrying the CommitIssued fact and the Exception field). The
   durable effects landed; the attempt's known outcome is Ambiguous and
   the command has NOT settled — nothing confirmed. (The mutant
   MisreportAmbiguousAsRolledBack records the ambiguity as rolled back —
   the silent-representation hazard OutcomeSoundness forbids.) *)
CommitAckLost ==
    /\ txState = "Committing"
    /\ dbOutcome = "None"
    /\ actualDbOutcome = "None"
    /\ actualDbOutcome' = "Committed"
    /\ durableCommittedAttempts' = durableCommittedAttempts \cup {attemptNo}
    /\ effects1Commits' = effects1Commits + 1
    /\ effects2Commits' = effects2Commits + 1
    /\ UNCHANGED <<attemptNo, txState, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableRolledBackAttempts,
                   cancelled, cancelDuringCleanup, auditDiscarded, ownedTx, disposed,
                   observedOutcome, observationChangedEffects>>

(* The commit statement faulted. The capture observes only the statement's
   fault. Both the pre-commit-failure and lost-acknowledgement worlds enter
   the same observable state: the durable outcome remains Ambiguous until an
   independent database observation refines it. The caller's settled outcome
   remains None; no rolledBackAttempts fact is inferred. *)
(* @link {"bind":[{"id":"ConduitTransaction::CommitFaultObserved","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.CommitOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await transaction.CommitAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitTransaction::CommitFaultObserved","actor":"\"pipeline\"","operation":"\"transaction\"","point":"fault","classification":"transition"}]} *)
CommitFaultObserved ==
    /\ txState = "Committing"
    /\ dbOutcome = "None"
    (* The hidden lost-acknowledgement action may already have landed the
       durable commit while leaving the application state unchanged. *)
    /\ actualDbOutcome \in {"None", "Committed"}
    /\ dbOutcome' = "Ambiguous"
    /\ committedOutcome' = (IF MisreportAmbiguousAsRolledBack
                           THEN (IF actualDbOutcome = "Committed" THEN "RolledBack" ELSE "None")
                           ELSE "None")
    /\ auditDiscarded' = TRUE
    /\ txState' = "Disposing"
    /\ UNCHANGED <<attemptNo, handlerResult, committedAttempts, rolledBackAttempts,
                   durableCommittedAttempts, durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits,
                   observationChangedEffects, ownedTx, disposed, observedOutcome,
                   actualDbOutcome>>

(* The commit-fault cleanup can settle the transaction as rolled back in the
   database without giving the application a confirmed rollback observation.
   This hidden environmental transition is required before the independent
   DurableCommitObserved read can reveal the pre-existing durable fact. *)
CommitFaultRollback ==
    /\ txState = "Disposing"
    /\ dbOutcome = "Ambiguous"
    /\ actualDbOutcome = "None"
    /\ IsSuccess(handlerResult)
    /\ actualDbOutcome' = "RolledBack"
    /\ durableRolledBackAttempts' = durableRolledBackAttempts \cup {attemptNo}
    /\ UNCHANGED <<attemptNo, txState, handlerResult, dbOutcome, committedOutcome,
                    committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                    cancelled, cancelDuringCleanup, effects1Commits, effects2Commits,
                    observationChangedEffects, ownedTx, auditDiscarded, disposed,
                    observedOutcome>>

(* Independent durable-state observation: a second database context reads
   the actual outcome after the pipeline returns. This action refines the
   environment's Ambiguous state without changing the caller's unclassified
   settled outcome. *)
(* @link {"bind":[{"id":"ConduitTransaction::DurableCommitObserved","source":{"symbol":"M:Program.Main(System.String[])","syntax":"LocalDeclarationStatement","tokens":"string durableDatabaseOutcome = durableAuthorCount > 0 ? \"Committed\" : \"RolledBack\";"}}],"capture":[{"binding":"ConduitTransaction::DurableCommitObserved","actor":"\"pipeline\"","operation":"\"transaction\"","point":"complete","classification":"transition","arguments":["durableDatabaseOutcome"]}]} *)
DurableCommitObserved(outcome) ==
    /\ txState = "AttemptDone"
    /\ (AllowDoubleTerminal \/ dbOutcome = "Ambiguous")
    /\ IsSuccess(handlerResult)
    /\ outcome \in {"Committed", "RolledBack"}
    (* A correct read reveals the current attempt's pre-existing durable
       fact.  The durable sets, not the application's Ambiguous knowledge,
       constrain the result; observation therefore cannot manufacture it. *)
    /\ ((~ObservationManufacturesHistory => (AllowDoubleTerminal \/ outcome = actualDbOutcome)))
    /\ ((~ObservationManufacturesHistory =>
           ((AllowDoubleTerminal \/ (outcome = "Committed" <=> attemptNo \in durableCommittedAttempts)) /\
            (AllowDoubleTerminal \/ (outcome = "RolledBack" <=> attemptNo \in durableRolledBackAttempts)))))
    (* The defect world permits a committed read without durable history. *)
    /\ ((ObservationManufacturesHistory /\ outcome = "Committed") =>
           attemptNo \notin durableCommittedAttempts)
    /\ dbOutcome' = outcome
    /\ actualDbOutcome' = (IF ObservationManufacturesHistory THEN outcome ELSE actualDbOutcome)
    /\ durableCommittedAttempts' = (IF ObservationManufacturesHistory /\ outcome = "Committed"
                                   THEN durableCommittedAttempts \cup {attemptNo}
                                   ELSE durableCommittedAttempts)
    /\ durableRolledBackAttempts' = (IF ObservationManufacturesHistory /\ outcome = "RolledBack"
                                    THEN durableRolledBackAttempts \cup {attemptNo}
                                    ELSE durableRolledBackAttempts)
    (* Only the defect world may manufacture durable business history. *)
    /\ effects1Commits' = (IF ObservationManufacturesHistory /\ outcome = "Committed" /\
                               attemptNo \notin durableCommittedAttempts
                          THEN effects1Commits + 1 ELSE effects1Commits)
    /\ effects2Commits' = (IF ObservationManufacturesHistory /\ outcome = "Committed" /\
                               attemptNo \notin durableCommittedAttempts
                          THEN effects2Commits + 1 ELSE effects2Commits)
    /\ committedAttempts' = (IF outcome = "Committed"
                            THEN committedAttempts \cup {attemptNo} ELSE committedAttempts)
    /\ rolledBackAttempts' = (IF outcome = "RolledBack"
                             THEN rolledBackAttempts \cup {attemptNo} ELSE rolledBackAttempts)
    /\ observationChangedEffects' = (ObservationManufacturesHistory /\ outcome = "Committed" /\
                                        attemptNo \notin durableCommittedAttempts)
    /\ UNCHANGED <<txState, attemptNo, handlerResult, committedOutcome, cancelled,
                   cancelDuringCleanup, ownedTx, auditDiscarded, disposed, observedOutcome>>

(* -----------------------------------------------------------------------
   The rollback path (the failure-Result decision; the audit scope carries
   TransactionStatus=RolledBack — written, not discarded).
   ----------------------------------------------------------------------- *)
RollbackIssued ==
    /\ txState = "Deciding"
    /\ ~IsSuccess(handlerResult)
    /\ txState' = "RollingBack"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* The failure-result branch's rollback completed and the outcome was
   recorded. Bound to the branch's completion log: it executes ONLY after
   RollbackAsync returned normally on the failure-Result path (the catch
   branch logs through LogError, never here), so the log firing is
   sound evidence that the rollback completed — not a message claiming
   more than the control flow guarantees. RollbackIssued (the rollback
   statement itself) stays hidden: its token text is shared with the
   catch branch's rollback. *)
(* @link {"bind":[{"id":"ConduitTransaction::RollbackConfirmed","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.ExecuteInTransactionAsync``1(System.Func{System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogWarning(\"Transaction rolled back due to operation failure. Result: {@Result}\", result);"}}],"capture":[{"binding":"ConduitTransaction::RollbackConfirmed","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition","reason":"Executes only after the failure-branch RollbackAsync returned normally; the catch branch logs through LogError instead."}]} *)
RollbackConfirmed ==
    /\ txState = "RollingBack"
    /\ dbOutcome' = "RolledBack"
    /\ actualDbOutcome' = "RolledBack"
    /\ committedOutcome' = "RolledBack"
    /\ rolledBackAttempts' = rolledBackAttempts \cup {attemptNo}
    /\ durableRolledBackAttempts' = durableRolledBackAttempts \cup {attemptNo}
    /\ txState' = "Disposing"
    /\ UNCHANGED <<attemptNo, handlerResult, committedAttempts, durableCommittedAttempts,
                   cancelled, cancelDuringCleanup, effects1Commits, effects2Commits,
                   observationChangedEffects, ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* Rollback failure (the exception path's rollback throws — e.g. the
   token was already cancelled, or the transaction completed): the
   implementation rethrows; the attempt ends with the outcome UNKNOWN and
   the audit scope discarded. *)
RollbackFails ==
    /\ txState = "RollingBack"
    /\ dbOutcome' = "Ambiguous"
    /\ committedOutcome' = "None"
    /\ auditDiscarded' = TRUE
    /\ txState' = "Disposing"
    /\ UNCHANGED <<attemptNo, handlerResult, committedAttempts,
                   rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled, cancelDuringCleanup,
                   effects1Commits, effects2Commits, observationChangedEffects,
                   actualDbOutcome, ownedTx, disposed, observedOutcome>>

(* Cancellation fires while the rollback is in flight. The implementation
   reuses the (now cancelled) token for the remaining rollback. The knob
   models the abandoned-cleanup hazard: the rollback is dropped, no
   outcome is recorded, and the transaction ownership is released
   silently — CancellationSafety must catch it. *)
CancelDuringCleanupAction ==
    /\ ~cancelled
    /\ txState = "RollingBack"
    /\ cancelled' = TRUE
    /\ cancelDuringCleanup' = TRUE
    /\ (IF CancelAbandonsCleanup
       THEN txState' = "AttemptDone"
            /\ dbOutcome' = "None"
            /\ committedOutcome' = "None"
            /\ ownedTx' = FALSE
            /\ disposed' = TRUE
            /\ UNCHANGED <<attemptNo, handlerResult, committedAttempts,
                          rolledBackAttempts, durableCommittedAttempts,
                          durableRolledBackAttempts, effects1Commits, effects2Commits,
                          auditDiscarded, actualDbOutcome, observedOutcome,
                          observationChangedEffects>>
       ELSE UNCHANGED <<txState, dbOutcome, committedOutcome, ownedTx,
                       disposed, attemptNo, handlerResult, committedAttempts,
                       rolledBackAttempts, durableCommittedAttempts,
                       durableRolledBackAttempts, effects1Commits, effects2Commits,
                       auditDiscarded, actualDbOutcome, observedOutcome,
                       observationChangedEffects>>)

(* The environment's cancellation: the client disconnects (or the request's
   token fires). Round-5 §2: at entry (attemptNo = 0) the cancellation is
   gated by CancelAtEntry — the liveness world disables it (the attempt
   narrative assumes the request is not cancelled at entry; the guard path
   is verified by the trace stage and the pre-cancelled control instead).
   Mid-attempt (attemptNo >= 1) the cancellation is always allowed — the
   handler observes it (the OCE route). The cancelled-at-Idle state this
   creates is the race the admission guard (CancelBeforeEntry) resolves:
   from it, CancelBeforeEntry and BeginAttempt1 are both enabled — TLC's
   nondeterminism between them represents exactly that race. *)
CancelRequest ==
    /\ ~cancelled
    /\ (CancelAtEntry \/ attemptNo >= 1)
    /\ cancelled' = TRUE
    /\ UNCHANGED <<attemptNo, txState, handlerResult, dbOutcome,
                   committedOutcome, committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* Round-5 §2 — the admission boundary: the request token was ALREADY
   cancelled when TransactionBehavior observed it at entry (the guard's
   early return). The attempt never begins: no transaction is acquired, no
   handler runs, no outcome record is written — the command settles
   unrecorded (CommandSettled "NoRecord"). The race counterpart: cancellation
   firing AFTER the guard check admits the attempt (BeginAttempt1 proceeds —
   the handler observes the token); TLC's nondeterminism between this action
   and BeginAttempt1 from the same cancelled-at-Idle state represents exactly
   that race. PreCancelledAdmitted = TRUE disables the guard — the round-4
   defect world (the already-cancelled request still begins an attempt). *)
(* @link {"bind":[{"id":"ConduitTransaction::CancelBeforeEntry","source":{"symbol":"M:Server.SharedKernel.MediatR.TransactionBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ReturnStatement","tokens":"return Result<T>.Canceled(new ErrorDetail(\"cancellationProvenance\", \"the request was already cancelled at transaction entry — no transaction acquired, no handler executed\"));"}}],"capture":[{"binding":"ConduitTransaction::CancelBeforeEntry","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition","reason":"The admission guard's early return: an already-cancelled request settles without an attempt — no transaction acquired, no handler executed, no record (invoke point of the return statement)."}]} *)
CancelBeforeEntry ==
    /\ cancelled
    /\ attemptNo = 0
    /\ txState = "Idle"
    /\ ~PreCancelledAdmitted
    /\ txState' = "AttemptDone"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed, observedOutcome>>

(* -----------------------------------------------------------------------
   Disposal + attempt settlement. Round-5 §3: the disposals run in the
   unit of work's finally — audit scope first, then transaction (the
   reverse-declaration order the old await-using produced) — with
   secondary failures logged, never propagated over the attempt's
   outcome. With DisposalCanFail the disposal does not complete and the
   ownership lingers — TransactionCleanup must catch it.
   ----------------------------------------------------------------------- *)
(* @link {"bind":[{"id":"ConduitTransaction::DisposeTransaction","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.DisposeOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction)","syntax":"ExpressionStatement","tokens":"await transaction.DisposeAsync();"}}],"capture":[{"binding":"ConduitTransaction::DisposeTransaction","actor":"\"pipeline\"","operation":"\"transaction\"","point":"complete","classification":"transition","reason":"The actual transaction DisposeAsync statement completed normally; containment of a later exception does not manufacture this success observation."}]} *)
DisposeTransaction ==
    /\ txState = "Disposing"
    /\ disposed' = TRUE
    /\ ownedTx' = FALSE
    /\ txState' = "AttemptDone"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   auditDiscarded,
                   observedOutcome>>

(* @link {"bind":[{"id":"ConduitTransaction::DisposeFails","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.DisposeOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction)","syntax":"ExpressionStatement","tokens":"await transaction.DisposeAsync();"}}],"capture":[{"binding":"ConduitTransaction::DisposeFails","actor":"\"pipeline\"","operation":"\"transaction\"","point":"fault","classification":"transition","reason":"The actual transaction DisposeAsync statement faulted; the surrounding catch contains the failure but leaves ownership unresolved in this model."}]} *)
DisposeFails ==
    /\ DisposalCanFail
    /\ txState = "Disposing"
    /\ disposed' = FALSE        \* disposal did not complete
    /\ ownedTx' = TRUE          \* the transaction is still owned...
    /\ txState' = "AttemptDone"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   auditDiscarded,
                   observedOutcome>>

(* The command settles when the attempt ends and the strategy stops
   retrying: a settled outcome, or the retry bound reached (or retries
   disabled — today's reality). A retryable end below the bound retries
   instead (StrategyRetries is the only enabled settlement path then).
   NOTE the name: SettleCommand ends the STRATEGY — it may settle with
   committedOutcome = "None" (the bound or retries-disabled ends), which
   is strategy-stop, not outcome-recorded; the outcome record is a
   separate concern (the audit model's WriteOutcomeRecord). *)
SettleCommand ==
    /\ txState = "AttemptDone"
    /\ (committedOutcome \in {"Committed", "RolledBack", "None"}
        \/ attemptNo >= MaxAttempts
        \/ ~RetryOnTransientFailure
        \* Round-5 §2: the guard-settled request — no attempt was ever begun —
        \* settles with the strategy stopped (the admission guard ends the
        \* request before any attempt exists).
        \/ (attemptNo = 0 /\ cancelled))
    /\ UNCHANGED <<attemptNo, txState, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

(* The command's TERMINAL observation: the persisted outcome record's
   TransactionStatus, or — on an unsuccessful Result — the returned status
   propagated to the caller. The observation is read back after disposal. *)
(* @link {"bind":[{"id":"ConduitTransaction::CommandSettled","source":{"symbol":"M:Program.Main(System.String[])","syntax":"LocalDeclarationStatement","tokens":"string commandResultStatus = ResultFailureMode ? PropagatedFailureResult!.Status.ToString() : persistedStatus;"}}],"capture":[{"binding":"ConduitTransaction::CommandSettled","actor":"\"pipeline\"","operation":"\"transaction\"","point":"complete","classification":"transition","arguments":["commandResultStatus"],"reason":"Actual terminal observation: unsuccessful Results propagate their status; durable outcomes use the persisted record read back after disposal."}]} *)
CommandSettled(status) ==
    /\ txState = "AttemptDone"
    /\ (status = "Committed" => committedOutcome = "Committed")
    /\ (status = "RolledBack" => committedOutcome = "RolledBack")
    /\ (status = "Absent" => committedOutcome = "None")
    /\ (status = "NoRecord" => committedOutcome = "None")
    /\ (status = "Invalid" => observedOutcome = "Failure")
    /\ UNCHANGED <<attemptNo, txState, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed, observedOutcome>>

(* The retry DECISION moment — a labelled stutter duplicating
   RetryAttempt's guard (no state change). It exists so the fairness set
   and the witnesses can reason about "the strategy chose to retry" as a
   distinct moment from "the retry ran"; harmless to matching, load-
   bearing for the liveness narrative. *)
StrategyRetries ==
    /\ txState = "AttemptDone"
    /\ committedOutcome = "None"
    /\ RetryOnTransientFailure
    /\ attemptNo < MaxAttempts
    /\ UNCHANGED <<attemptNo, txState, handlerResult, dbOutcome, committedOutcome,
                   committedAttempts, rolledBackAttempts, durableCommittedAttempts,
                   durableRolledBackAttempts, cancelled,
                   cancelDuringCleanup, effects1Commits, effects2Commits, observationChangedEffects, actualDbOutcome,
                   ownedTx, auditDiscarded, disposed,
                   observedOutcome>>

Next ==
    BeginAttempt1
    \/ RetryAttemptHidden
    \/ TransactionCreated \/ TransactionCreationFails
    \/ HandlerRunning
    \/ HandlerCompleted
    \/ \E s \in ObservedStatuses : HandlerOutcomeObserved(s)
    \/ HandlerSucceeds \/ HandlerDuplicateEffect1 \/ HandlerFails
    \/ HandlerThrowsConflict \/ HandlerThrowsUnavailable \/ HandlerThrowsCritical \/ HandlerThrowsCanceled
    \/ HandlerTransientFailure \/ HandlerTransientRollbackConfirmed
    \/ CommitIssued \/ CommitConfirmed \/ CommitAckLost \/ CommitFaultObserved \/ CommitFaultRollback
    \/ \E outcome \in {"Committed", "RolledBack"} : DurableCommitObserved(outcome)
    \/ PrematureSuccessSettle
    \/ RollbackIssued \/ RollbackConfirmed \/ RollbackFails
    \/ CancelDuringCleanupAction \/ CancelRequest \/ CancelBeforeEntry
    \/ DisposeTransaction \/ DisposeFails
    \/ SettleCommand \/ \E st \in SettledStatuses : CommandSettled(st) \/ StrategyRetries

Spec == Init /\ [][Next]_vars

(* -----------------------------------------------------------------------
   Fairness/assumption sets (A1-A2, module header).
   ----------------------------------------------------------------------- *)
StrategyProgress ==
    BeginAttempt1 \/ \E n \in AttemptNums : RetryAttempt(n)
    \/ TransactionCreated \/ TransactionCreationFails
    \/ HandlerRunning
    \/ HandlerCompleted
    \/ \E s \in ObservedStatuses : HandlerOutcomeObserved(s)
    \/ HandlerSucceeds \/ HandlerDuplicateEffect1 \/ HandlerFails
    \/ HandlerThrowsConflict \/ HandlerThrowsUnavailable \/ HandlerThrowsCritical \/ HandlerThrowsCanceled
    \/ HandlerTransientFailure \/ HandlerTransientRollbackConfirmed
    \/ CommitIssued \/ CommitConfirmed \/ CommitAckLost \/ CommitFaultObserved \/ CommitFaultRollback
    \/ RollbackIssued \/ RollbackConfirmed \/ RollbackFails
    \/ CancelRequest \/ CancelBeforeEntry \/ CancelDuringCleanupAction
    \/ DisposeTransaction \/ DisposeFails \/ SettleCommand \/ StrategyRetries

CleanupSettles == RollbackConfirmed \/ RollbackFails \/ DisposeTransaction \/ DisposeFails

Liveness ==
    Spec
    /\ WF_vars(StrategyProgress)   \* A1
    /\ SF_vars(CleanupSettles)     \* A2

(* -----------------------------------------------------------------------
   SAFETY.
   ----------------------------------------------------------------------- *)
TypeOK ==
    /\ attemptNo \in 0..MaxAttempts
    /\ txState \in TxStates
    /\ handlerResult \in Results
    /\ dbOutcome \in Outcomes
    /\ actualDbOutcome \in Outcomes
    /\ committedOutcome \in SettledOutcomes
    /\ committedAttempts \subseteq AttemptNums
    /\ rolledBackAttempts \subseteq AttemptNums
    /\ durableCommittedAttempts \subseteq AttemptNums
    /\ durableRolledBackAttempts \subseteq AttemptNums
    /\ committedAttempts \subseteq 1..attemptNo
    /\ rolledBackAttempts \subseteq 1..attemptNo
    /\ durableCommittedAttempts \subseteq 1..attemptNo
    /\ durableRolledBackAttempts \subseteq 1..attemptNo
    /\ durableCommittedAttempts \cap durableRolledBackAttempts = {}
    /\ cancelled \in BOOLEAN
    /\ cancelDuringCleanup \in BOOLEAN
    /\ effects1Commits \in 0..MaxAttempts
    /\ effects2Commits \in 0..MaxAttempts
    /\ observationChangedEffects \in BOOLEAN
    /\ ownedTx \in BOOLEAN
    /\ auditDiscarded \in BOOLEAN
    /\ disposed \in BOOLEAN
    /\ observedOutcome \in ObservedOutcomes

(* A committed attempt was authorized by a successful handler result. *)
NoCommitOnFailure ==
    dbOutcome = "Committed" => IsSuccess(handlerResult)

(* The command settles as committed only when the commit confirmed — a
   successful outcome never escapes before confirmation. *)
SuccessRequiresCommit ==
    committedOutcome = "Committed" => dbOutcome = "Committed"

(* One attempt, one terminal database record: no attempt is recorded both
   committed and rolled back. *)
SingleTerminalOutcome ==
    committedAttempts \cap rolledBackAttempts = {}

(* A completed attempt retains no owned, undisposed transaction. *)
TransactionCleanup ==
    txState = "AttemptDone" => disposed /\ ~ownedTx

(* Cancellation cannot silently abandon required cleanup: an attempt
   whose cleanup raced the token settles with a recorded outcome —
   never with the outcome silently dropped. *)
CancellationSafety == (txState = "AttemptDone" /\ cancelDuringCleanup)
        => dbOutcome \in {"Committed", "RolledBack", "Ambiguous"}

(* Retry isolation: an attempt in its opening phase carries fresh
   transactional state — no result, outcome, ownership, discard or
   disposal from a previous attempt. *)
RetryIsolation ==
    txState = "Opening" =>
        handlerResult = "Pending"
        /\ dbOutcome = "None"
        /\ ~ownedTx
        /\ ~auditDiscarded
        /\ ~disposed

(* Effect 1 is contractually exactly-once: at most one attempt durably
   commits it. With UniqueConstraintOnEffect1 the database rejects the
   duplicate at the handler's write; without the guarantee the invariant
   is violated by two committed attempts (the negative control). *)
NoDuplicateEffects ==
    effects1Commits <= 1

(* Outcome soundness: an ambiguous outcome is never recorded as confirmed
   or rolled back, and a durable outcome must be attached to the current
   attempt's durable record. Effect counters may contain earlier attempts,
   so the per-attempt sets are the sound identity boundary. Independent
   observation updates those sets idempotently. *)
OutcomeSoundness == (dbOutcome = "Ambiguous" => committedOutcome = "None") /\
    (dbOutcome = "Committed" => attemptNo \in committedAttempts) /\
    (dbOutcome = "RolledBack" => attemptNo \in rolledBackAttempts)

(* A durable read may update knowledge, never durable business history. *)
ObservationDoesNotMutateReality ==
    ~observationChangedEffects

(* -----------------------------------------------------------------------
   PROGRESS.
   ----------------------------------------------------------------------- *)
Settles ==
    [](attemptNo >= 1 /\ txState # "AttemptDone"
       => <>(txState = "AttemptDone"))

(* -----------------------------------------------------------------------
   WITNESSES (vacuity/reachability), settle-style escapes.
   ----------------------------------------------------------------------- *)
NonArrival ==
    txState = "AttemptDone"
    /\ (committedOutcome \in {"Committed", "RolledBack"}
        \/ attemptNo >= MaxAttempts
        \/ ~RetryOnTransientFailure)

WitnessAttempted ==
    <>(attemptNo >= 1)

(* Negated state invariants for dedicated reachability configurations. *)
NoCommittedWitness ==
    ~(committedOutcome = "Committed")
NoRolledBackWitness ==
    ~(committedOutcome = "RolledBack")
NoRetriedWitness ==
    ~(attemptNo >= 2)
NoAmbiguousCommitWitness ==
    ~(dbOutcome = "Ambiguous")
NoCleanupWitness ==
    ~(txState = "AttemptDone" /\ ~disposed)
NoCancellationWitness ==
    ~(txState = "AttemptDone" /\ cancelDuringCleanup)

WitnessCommitted ==
    <>(committedOutcome = "Committed") \/ <>[]NonArrival

WitnessRolledBack ==
    <>(committedOutcome = "RolledBack") \/ <>[]NonArrival

WitnessRetried ==
    <>(attemptNo >= 2) \/ <>[](attemptNo < 2 \/ NonArrival)

WitnessAmbiguousCommit ==
    <>(dbOutcome = "Ambiguous") \/ <>[]NonArrival

(* Round-5 §2 — the admission boundary's CONTROL property: the corrected
   world REACHES the guard-settled state — a request already cancelled at
   entry settles with no attempt, no handler, no record (CancelBeforeEntry).
   The defect world (the control: PreCancelledAdmitted = TRUE — no entry
   guard) has no such state: attemptNo = 0 never settles there (every
   attempt begins before any settle), so the witness fails — the control's
   pinned diagnostic names it. The bare form is deliberately NOT the
   liveness cfg's property: in the corrected world the race admits
   attempt-first fair behaviors (cancel-at-Idle, then BeginAttempt1 wins),
   which never reach the guard-settled state — the liveness world
   (CancelAtEntry = FALSE) carries the escaped sibling below instead. *)
PreCancelledSettlesUnrecorded ==
    <>(attemptNo = 0 /\ txState = "AttemptDone" /\ handlerResult = "Pending"
       /\ dbOutcome = "None" /\ committedOutcome = "None" /\ ~ownedTx /\ disposed)

(* Round-5 §2 — the liveness-world witness (settle-style escape, the
   siblings' pattern): the race has exactly two fair outcomes — the request
   guard-settles unrecorded (the first disjunct; verified directly by the
   trace stage and by the pre-cancelled control's pinned rejection), or it
   loses the race to an attempt and eventually sees the cancellation
   (attemptNo >= 1 and cancelled hold forever after — the attempt narrative's
   witnesses cover that behavior). The liveness world disables entry
   cancellation (CancelAtEntry = FALSE), so every fair behavior there takes
   the second disjunct — the property pins "the race's loser still settles"
   for the attempt narrative. *)
WitnessPreCancelledSettled ==
    PreCancelledSettlesUnrecorded \/ <>[](cancelled /\ attemptNo >= 1)

=============================================================================
