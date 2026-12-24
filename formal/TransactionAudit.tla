----------------------------- MODULE TransactionAudit -----------------------------
(***
 Conduit transaction auditing — formal model of the relationship between
 durable database effects and audit records, over the audit infrastructure
 documented in Server.Infrastructure/Data/UnitOfWork.cs (the NOTE comment on
 AuditScope independence), Server.Infrastructure/Data/AuditConfiguration.cs
 (file-log provider, InsertOnEnd creation policy, correlation-id enrichment)
 and Audit.EntityFramework's EntityFrameworkEvent scopes.

 The implementation facts this model encodes (from the source, 2026-12-15):

   1. Audit.NET scopes are independent and do not nest. Audit.EntityFramework
      owns its own EntityFrameworkEvent scope per SaveChangesAsync; the
      UnitOfWork owns a separate DatabaseTransactionEvent scope. The
      UnitOfWork cannot discard the entity events ("Believe me, I tried.").
   2. Entity events are emitted at flush time — inside the open
      transaction, per repository mutation (Ardalis RepositoryBase
      auto-saves). They are written BEFORE the commit/rollback decision and
      are never discarded: a rollback undoes the rows but NOT the audit
      trail — the correlated-mitigation design accepts this ("make it write
      an additional correlated log").
   3. The DatabaseTransactionEvent is written at scope disposal (InsertOnEnd:
      the event persists at scope end, not creation): commit path ->
      TransactionStatus=Committed + ResultStatus; failure-Result path ->
      TransactionStatus=RolledBack + ResultStatus; exception path ->
      fields set, then scope.Discard() -> NOT written.
   4. All records carry the request's CorrelationId (IUserContext), but no
      attempt marker: retries of one command share the correlation id, and
      entity events carry no attempt identity at all.
   5. Audit persistence is a file write at disposal: it can fail, and the
      process can die between the database decision and the record's
      persistence — the outcome record can go missing while entity events
      remain.

 The contract under test (what correct audit evidence must guarantee):

   * AuditSoundness: a rolled-back mutation's audit trail must carry the
     rollback context — entity events for a rolled-back attempt are
     unsound evidence if the outcome record is missing (they read as
     "something happened" with no rollback context).
   * AuditAttemptIsolation: records from different attempts must be
     separable — entity events need attempt identity (the framework's
     correlation id alone does not provide it across retries).
   * AuditOutcomeConsistency / NoFalseRollback: a written outcome record
     corresponds to the actual database outcome — never a committed
     transaction represented as rolled back, never a rolled-back mutation
     represented as committed.
   * MissingOutcomeIsUnknown: missing outcome evidence is not proof of
     success.
   * AuditCorrelationIntegrity: records remain attributable to the logical
     command.
   * AuditRecordUniqueness: one outcome record per attempt.

 Distinguishing guarantee from aspiration: the PRE-round-4 implementation
 discarded the outcome record on the exception path (knob
 ExceptionPathRecordsOutcome=FALSE) and tags entity events with no attempt
 identity (EntityEventsAttemptTagged=FALSE) — both broke the contract
 above; the controls replay them. The positive scenario models the audit
 infrastructure the contract requires (outcome recorded on every path,
 attempt-tagged entity events). Since round 4 (D-E) the implementation
 records on every path — the exception path is in the TRUE world; the
 FALSE world remains as the control's regression fixture. The attempt
 identity gap is still open — dormant under single-attempt semantics.

 Mutation knobs (constants) — each defect setting is a regression fixture:
   MaxAttempts                   attempt bound (retries share the correlation id).
   RetryEnabled                  TRUE: a settled attempt may be retried.
   ExceptionPathRecordsOutcome   FALSE = the pre-round-4 implementation: the
                                 exception path discards the outcome record
                                 (AuditSoundness catches the unsound trail —
                                 the control's fixture). TRUE = the current
                                 implementation (D-E): every path records.
   EntityEventsAttemptTagged     FALSE = the current implementation: entity
                                 events carry no attempt identity
                                 (AuditAttemptIsolation must catch the
                                 conflation). TRUE: tagged.
   CorrelationIdDropped          TRUE: records lose the correlation id
                                 (AuditCorrelationIntegrity must catch it).
   AuditPersistenceCanFail       TRUE: the process can die / persistence can
                                 fail before the outcome record lands
                                 (AuditSoundness must catch the lost record).
   MisreadMissingAsSuccess       TRUE: the reader interprets missing outcome
                                 evidence as success (MissingOutcomeIsUnknown
                                 must catch it).
   AuditFalseCommit              TRUE: an ambiguous attempt's record claims
                                 Committed (AuditOutcomeConsistency).
   AuditFalseRollback            TRUE: a committed attempt's record claims
                                 RolledBack (NoFalseRollback).
   DuplicateOutcomeRecord        TRUE: the outcome record is written twice
                                 (AuditRecordUniqueness).

 Assumptions (liveness spec only):
   A1 WF_vars(AuditProgress) — the attempt's flow (flush, decision,
      database outcome, recording, settling, retry) is not postponed
      forever. The reader (ReadAudit) and the failure knobs carry no
      fairness: reading and record loss may be postponed forever.

 Property inventory (stable ids; formal/verification/requirements.json):
   SAFETY   TypeOK
            AuditSoundness              rolled-back mutations carry rollback
                                        context in the trail
            AuditAttemptIsolation       entity events carry attempt identity
            AuditOutcomeConsistency     a Committed record matches the database
            NoFalseRollback             a committed attempt is never recorded
                                        rolled back
            MissingOutcomeIsUnknown     missing evidence is not success
            AuditCorrelationIntegrity   records attributable to the command
            AuditRecordUniqueness       one outcome record per attempt
   PROGRESS SettlesAudit
   WITNESS  WitnessAttemptSettled, WitnessEntityAudit, WitnessOutcomeRecorded,
            WitnessRolledBackAudited, WitnessRetriedAttempt
   CONTROLS (each expected-rejected, diagnostic pinned in
             formal/verification/requirements.json)
            AuditControlSoundness.cfg      ExceptionPathRecordsOutcome FALSE
                                           -> AuditSoundness
            AuditControlPersistence.cfg    AuditPersistenceCanFail TRUE
                                           -> AuditSoundness
            AuditControlIsolation.cfg      EntityEventsAttemptTagged FALSE
                                           -> AuditAttemptIsolation
            AuditControlFalseCommit.cfg    AuditFalseCommit TRUE
                                           -> AuditOutcomeConsistency
            AuditControlFalseRollback.cfg  AuditFalseRollback TRUE
                                           -> NoFalseRollback
            AuditControlMissingRead.cfg    MisreadMissingAsSuccess TRUE
                                           -> MissingOutcomeIsUnknown
            AuditControlCorrelation.cfg    CorrelationIdDropped TRUE
                                           -> AuditCorrelationIntegrity
            AuditControlDuplicate.cfg      DuplicateOutcomeRecord TRUE
                                           -> AuditRecordUniqueness
 ***)

EXTENDS Integers, FiniteSets, TLC, ResultVocab

CONSTANTS
    MaxAttempts,                  \* attempt bound (shared correlation id).
    RetryEnabled,                 \* TRUE: a settled attempt may be retried.
    ExceptionPathRecordsOutcome,  \* FALSE = current: exception path discards.
    EntityEventsAttemptTagged,    \* FALSE = current: entity events untagged.
    CorrelationIdDropped,         \* TRUE: records lose the correlation id.
    AuditPersistenceCanFail,      \* TRUE: record loss possible.
    MisreadMissingAsSuccess,      \* TRUE: missing evidence read as success.
    AuditFalseCommit,             \* TRUE: rolled-back recorded committed.
    AuditFalseRollback,           \* TRUE: committed recorded rolled back.
    DuplicateOutcomeRecord,       \* TRUE: record written twice.
    ProtocolEnabled               \* TRUE: attempts enabled; FALSE disables all audit witnesses.

VARIABLES
    attemptNo,            \* 0 = no attempt; 1..MaxAttempts the current attempt
    phase,                \* "Idle"|"Handler"|"Committing"|"RollingBack"|"Recording"|"Settled"|"Died"
    handlerResult,        \* "Pending"|"Success"|"Failure"
    dbOutcome,            \* "None"|"Committed"|"RolledBack"|"Ambiguous" — the
                         \* attempt's KNOWN outcome; "Ambiguous" = the database
                         \* did commit but the acknowledgment was lost (the
                         \* actual state is known only to the database). Same
                         \* epistemic phrasing as TransactionProtocol's
                         \* dbOutcome; the reader's verdict is separate (verdict).
    entityEventCount,     \* entity audit events flushed for the current attempt
    entityEventsUntagged, \* the current attempt's entity events carry no attempt identity
    correlationOk,        \* the current attempt's records carry the correlation id
    outcomeStatus,        \* the written outcome record's status: "None"|"Committed"|"RolledBack"
    outcomeRecordCount,   \* outcome records written for the current attempt (0..2)
    outcomeRecordMissing, \* the outcome record went missing (discarded/lost)
    exceptionPath,        \* the attempt ended through the catch (exception) path
    verdict,              \* the reader's conclusion: "None"|"Success"|"RolledBack"|"Unknown"
    processDied           \* the process died before the outcome record persisted

vars == <<attemptNo, phase, handlerResult, dbOutcome, entityEventCount,
         entityEventsUntagged, correlationOk, outcomeStatus,
         outcomeRecordCount, outcomeRecordMissing, exceptionPath, verdict,
         processDied>>

Phases == {"Idle", "Handler", "Committing", "RollingBack", "Recording", "Settled", "Died"}
DbOutcomes == {"None", "Committed", "RolledBack", "Ambiguous"}
Verdicts == {"None", "Success", "RolledBack", "Unknown"}
Outcomes == {"None", "Committed", "RolledBack"}

Init ==
    /\ attemptNo = 0
    /\ phase = "Idle"
    /\ handlerResult = "Pending"
    /\ dbOutcome = "None"
    /\ entityEventCount = 0
    /\ entityEventsUntagged = FALSE
    (* Deliberate deviation from the house "pin booleans FALSE" rule:
       correlation has not been dropped yet at Init — TRUE expresses
       "correlation intact" and is re-pinned by the exiting actions
       (BeginAttempt1/RetryAttempt/TransactionCreated) before any
       invariant's antecedent can observe it. Verified safe either way. *)
    /\ correlationOk = TRUE
    /\ outcomeStatus = "None"
    /\ outcomeRecordCount = 0
    /\ outcomeRecordMissing = FALSE
    /\ exceptionPath = FALSE
    /\ verdict = "None"
    /\ processDied = FALSE

(* -----------------------------------------------------------------------
   Attempts. Retries share the request's correlation id (the identity the
   audit trail uses); only attempt-tagged entity events separate them.
   ----------------------------------------------------------------------- *)
(* @link {"bind":[{"id":"ConduitAudit::BeginAttempt1","source":{"symbol":"M:Server.SharedKernel.MediatR.TransactionBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogInformation(\"Starting journaled command execution for {RequestName}\", typeof(TRequest).Name);"}}],"capture":[{"binding":"ConduitAudit::BeginAttempt1","actor":"\"audit\"","operation":"\"audit\"","point":"invoke","classification":"transition","reason":"The command-branch entry log \u2014 the attempt starts here; the same C# moment the transaction target binds as BeginAttempt1."}]} *)
BeginAttempt1 ==
    /\ ProtocolEnabled
    /\ attemptNo = 0
    /\ attemptNo' = 1
    /\ phase' = "Handler"
    /\ handlerResult' = "Pending"
    /\ dbOutcome' = "None"
    /\ entityEventCount' = 0
    /\ entityEventsUntagged' = ~EntityEventsAttemptTagged
    /\ correlationOk' = ~CorrelationIdDropped
    /\ outcomeStatus' = "None"
    /\ outcomeRecordCount' = 0
    /\ outcomeRecordMissing' = FALSE
    /\ exceptionPath' = FALSE
    /\ verdict' = "None"
    /\ processDied' = FALSE

(* The strategy retries only an attempt that ended through the exception
   path (UnitOfWork.cs's strategy lambda: a normal commit/rollback return
   ends the attempt; only an exception escapes the lambda for the strategy
   to retry). The same guard the transaction model's RetryAttempt carries
   via committedOutcome = "None". *)
RetryAttempt(n) ==
    /\ RetryEnabled
    /\ phase = "Settled"
    /\ exceptionPath
    /\ attemptNo = n
    /\ n < MaxAttempts
    /\ attemptNo' = n + 1
    /\ phase' = "Handler"
    /\ handlerResult' = "Pending"
    /\ dbOutcome' = "None"
    /\ entityEventCount' = 0
    /\ entityEventsUntagged' = ~EntityEventsAttemptTagged
    /\ correlationOk' = ~CorrelationIdDropped
    /\ outcomeStatus' = "None"
    /\ outcomeRecordCount' = 0
    /\ outcomeRecordMissing' = FALSE
    /\ exceptionPath' = FALSE
    /\ verdict' = "None"
    /\ processDied' = FALSE

(* The handler flushes entity events (Ardalis auto-save per mutation, inside
   the open transaction): before any decision, never discarded. *)
(* @link {"bind":[{"id":"ConduitAudit::FlushEntityEvents","source":{"symbol":"M:TestCommandHandler.Handle(TestCommand,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await _dbContext.SaveChangesAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitAudit::FlushEntityEvents","actor":"\"audit\"","operation":"\"audit\"","point":"complete","classification":"transition","reason":"One mutation plus one SaveChanges is the model's single entity-event flush (PV014: the handler's repository mutation auto-saves inside the open transaction).","arguments":["1"]}]} *)
FlushEntityEvents(count) ==
    /\ phase = "Handler"
    /\ entityEventCount = 0
    /\ count >= 1
    /\ entityEventCount' = count
    /\ entityEventsUntagged' = ~EntityEventsAttemptTagged
    /\ correlationOk' = ~CorrelationIdDropped
    /\ UNCHANGED <<attemptNo, phase, handlerResult, dbOutcome, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, exceptionPath,
                   verdict, processDied>>

(* PV014: every command handler calls >=1 repository mutation — and each
   mutation auto-saves (entity event) inside the open transaction, so the
   handler's result follows a flush. The gate forces the witness's
   situation to arise on every attempt. *)
HandlerReturns(res) ==
    /\ phase = "Handler"
    /\ handlerResult = "Pending"
    /\ entityEventCount > 0
    /\ handlerResult' = res
    /\ UNCHANGED <<attemptNo, phase, dbOutcome, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, exceptionPath,
                   verdict, processDied>>

(* The operation declaration completes — on EVERY outcome (the bound token
   is shared between outcomes): evidence of completion, not of success.
   The result branch (HandlerSucceeds / HandlerFails) is hidden; the
   recorded commit/rollback path discriminates the result. The same split
   as the transaction and pipeline targets' HandlerCompleted. *)
(* @link {"bind":[{"id":"ConduitAudit::HandlerCompleted","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.ExecuteInTransactionAsync``1(System.Func{System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"LocalDeclarationStatement","tokens":"var result = await operation(cancellationToken);"}}],"capture":[{"binding":"ConduitAudit::HandlerCompleted","actor":"\"audit\"","operation":"\"audit\"","point":"complete","classification":"transition","reason":"The operation declaration's completion \u2014 shared by every outcome; the hidden result branch and the commit/rollback path discriminate the result."}]} *)
HandlerCompleted ==
    /\ phase = "Handler"
    /\ UNCHANGED <<attemptNo, phase, handlerResult, dbOutcome, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, exceptionPath,
                   verdict, processDied>>

(* The result branch — hidden: no single C# observation discriminates the
   result at the shared completion token. *)
HandlerSucceeds == HandlerReturns("Success")
HandlerFails == HandlerReturns("Failure")

(* -----------------------------------------------------------------------
   The decision and the actual database outcome.
   ----------------------------------------------------------------------- *)
(* @link {"bind":[{"id":"ConduitAudit::StartCommit","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.CommitOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await transaction.CommitAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitAudit::StartCommit","actor":"\"audit\"","operation":"\"audit\"","point":"invoke","classification":"transition","reason":"The success branch's commit statement \u2014 the decision to commit, issued."}]} *)
StartCommit ==
    /\ phase = "Handler"
    /\ handlerResult = "Success"
    /\ phase' = "Committing"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, exceptionPath,
                   verdict, processDied>>

StartRollback ==
    /\ phase = "Handler"
    /\ handlerResult = "Failure"
    /\ phase' = "RollingBack"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, exceptionPath,
                   verdict, processDied>>

(* @link {"bind":[{"id":"ConduitAudit::CommitConfirmed","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.CommitOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await transaction.CommitAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitAudit::CommitConfirmed","actor":"\"audit\"","operation":"\"audit\"","point":"commit","classification":"transition","reason":"The commit statement's completion \u2014 the database outcome is committed."}]} *)
CommitConfirmed ==
    /\ phase = "Committing"
    /\ dbOutcome' = "Committed"
    /\ phase' = "Recording"
    /\ UNCHANGED <<attemptNo, handlerResult, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, exceptionPath,
                   verdict, processDied>>

(* The ambiguous commit: the database committed, the acknowledgement was
   lost. The entity events are sound context here (the mutation probably
   landed) but the outcome record cannot claim anything — it goes missing,
   and MissingOutcomeIsUnknown governs the reading. *)
CommitAmbiguous ==
    /\ phase = "Committing"
    /\ dbOutcome' = "Ambiguous"
    /\ exceptionPath' = TRUE
    /\ phase' = "Recording"
    /\ UNCHANGED <<attemptNo, handlerResult, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, verdict,
                   processDied>>

(* The commit failed before the database committed: the exception path —
   the catch's rollback succeeds, the attempt is rolled back. The record:
   ExceptionPathRecordsOutcome governs (FALSE = the pre-round-4 discard). *)
CommitFails ==
    /\ phase = "Committing"
    /\ dbOutcome' = "RolledBack"
    /\ exceptionPath' = TRUE
    /\ phase' = "Recording"
    /\ UNCHANGED <<attemptNo, handlerResult, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, verdict,
                   processDied>>

RollbackDone ==
    /\ phase = "RollingBack"
    /\ dbOutcome' = "RolledBack"
    /\ phase' = "Recording"
    /\ UNCHANGED <<attemptNo, handlerResult, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, exceptionPath,
                   verdict, processDied>>

RollbackFails ==
    /\ phase = "RollingBack"
    /\ dbOutcome' = "Ambiguous"
    /\ exceptionPath' = TRUE
    /\ phase' = "Recording"
    /\ UNCHANGED <<attemptNo, handlerResult, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, verdict,
                   processDied>>

(* -----------------------------------------------------------------------
   Recording the outcome (scope disposal — InsertOnEnd: the event persists
   here, not at creation).
   ----------------------------------------------------------------------- *)
RecordedStatus ==
    IF AuditFalseCommit /\ dbOutcome = "Ambiguous" THEN "Committed"
    ELSE IF AuditFalseRollback /\ dbOutcome = "Committed" THEN "RolledBack"
    ELSE dbOutcome

(* The outcome record's persistence outcome — the ACTUAL fact read back
   from the file provider's output after scope disposal (disposal precedes
   the unit of work's return, so the read-back observes a completed
   lifecycle). The captured value is the persisted record's TransactionStatus
   ("Committed"/"RolledBack") or the absence of a record ("NoRecord" — the
   provider's write failed; "Absent" — the record exists without a stamp):
   the observation represents evidence, not a mode-supplied expectation —
   the expected status belongs to the workload's verification assertion.
   A persisted classification must agree with the model's honest one
   (RecordedStatus); a missing record represents the persistence failure
   (the committed outcome stands — dbOutcome is untouched). *)
(* @link {"bind":[{"id":"ConduitAudit::WriteOutcomeRecord","source":{"symbol":"M:Program.Main(System.String[])","syntax":"LocalDeclarationStatement","tokens":"string persistedStatus = ReadPersistedTransactionStatus(auditDirectory);"}}],"capture":[{"binding":"ConduitAudit::WriteOutcomeRecord","actor":"\"audit\"","operation":"\"audit\"","point":"complete","classification":"transition","arguments":["persistedStatus"],"reason":"The persisted outcome record's actual TransactionStatus — read back from the file provider's output after disposal. The expected mode status belongs to the verification assertion, not to this observed fact."}]} *)
WriteOutcomeRecord(status) ==
    /\ phase = "Recording"
    /\ ( (status \in {"Committed", "RolledBack"}
         /\ status = RecordedStatus        \* the observed classification
         /\ (~(dbOutcome = "Ambiguous") \/ AuditFalseCommit)
                                            \* ambiguous: nothing to claim —
                                            \* unless the lie knob fabricates one
         /\ (dbOutcome # "RolledBack"       \* the failure-Result path records
             \/ ~exceptionPath              \* (TransactionStatus=RolledBack)
             \/ ExceptionPathRecordsOutcome))\* the exception path records when the
                                            \* stronger audit infrastructure is on
        )
        \/ (status \in {"Absent", "NoRecord"} /\ AuditPersistenceCanFail)
        \/ (status = "Absent" /\ dbOutcome = "Ambiguous")
                                               \* the record was not persisted with
                                               \* a usable classification — the
                                               \* provider's write failed (or the
                                               \* record carries no stamp). The
                                               \* persistence-failure knob gates
                                               \* the branch: soundness demands a
                                               \* record for a rolled-back attempt
                                               \* with entity events, so record
                                               \* loss is an acknowledged
                                               \* assumption, not a free choice.
                                               \* The audit-failure trace stage
                                               \* checks with the knob on.
    /\ outcomeRecordCount' =
        (IF status \in {"Committed", "RolledBack"}
        THEN outcomeRecordCount + (IF DuplicateOutcomeRecord THEN 2 ELSE 1)
        ELSE outcomeRecordCount)
    /\ outcomeStatus' =
        (IF status \in {"Committed", "RolledBack"} THEN status ELSE outcomeStatus)
    /\ outcomeRecordMissing' = (status \in {"Absent", "NoRecord"})
    /\ phase' = "Settled"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, entityEventCount,
                   entityEventsUntagged, correlationOk, exceptionPath, verdict,
                   processDied>>

(* The audit-persistence-failure execution's independent database
   observation (phase 5.1): the workload inspects the database AFTER the
   operation — the committed effect persists even though the audit provider's
   write failed — and records the observed framework behaviour (whether the
   provider failure escaped the request). The database outcome is thereby
   distinguished from the audit outcome: dbOutcome is untouched by the
   failed persistence (a committed transaction is not represented as rolled
   back merely because auditing failed), and the failed audit persistence
   produces no successful-persistence observation (WriteOutcomeRecord's
   missing-record branch carries the fact). The escape flag is an observed
   fact, not an assumption. *)
(* @link {"bind":[{"id":"ConduitAudit::AuditPersistenceObserved","source":{"symbol":"M:Program.Main(System.String[])","syntax":"LocalDeclarationStatement","tokens":"string dbObservedOutcome = authorCount > 0 ? \"Committed\" : \"Missing\";"}}],"capture":[{"binding":"ConduitAudit::AuditPersistenceObserved","actor":"\"audit\"","operation":"\"audit\"","point":"complete","classification":"transition","arguments":["dbObservedOutcome","escaped"],"reason":"The independent post-operation database inspection (the committed effect's presence) and the observed framework behaviour (whether the audit provider's failure escaped the request)."}]} *)
AuditPersistenceObserved(dbStatus, escapedAuditFailure) ==
    /\ phase = "Recording"
    /\ (dbStatus = "Committed" <=> dbOutcome = "Committed")
    /\ UNCHANGED <<attemptNo, phase, handlerResult, dbOutcome, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, outcomeRecordMissing, exceptionPath,
                   verdict, processDied>>

(* The exception path's discard (the current implementation): the
   DatabaseTransactionEvent is not written; the entity events remain. *)
DiscardOutcomeRecord ==
    /\ phase = "Recording"
    /\ dbOutcome = "RolledBack"
    /\ exceptionPath
    /\ ~ExceptionPathRecordsOutcome        \* the pre-round-4 implementation
    /\ outcomeRecordMissing' = TRUE
    /\ phase' = "Settled"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, exceptionPath, verdict, processDied>>

(* The ambiguous attempt: no sound record — the outcome goes missing. *)
RecordMissingAmbiguous ==
    /\ phase = "Recording"
    /\ dbOutcome = "Ambiguous"
    /\ outcomeRecordMissing' = TRUE
    /\ phase' = "Settled"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, exceptionPath, verdict, processDied>>

(* Record loss: the process dies / persistence fails between the database
   decision and the record's persistence (knob-gated). *)
LoseOutcomeRecord ==
    /\ AuditPersistenceCanFail
    /\ phase = "Recording"
    /\ outcomeRecordMissing' = TRUE
    /\ processDied' = TRUE
    /\ phase' = "Died"
    /\ UNCHANGED <<attemptNo, handlerResult, dbOutcome, entityEventCount,
                   entityEventsUntagged, correlationOk, outcomeStatus,
                   outcomeRecordCount, exceptionPath, verdict>>

(* -----------------------------------------------------------------------
   The reader: the audit-trail consumer concluding from the evidence.
   ----------------------------------------------------------------------- *)
ReadAudit ==
    /\ phase \in {"Settled", "Died"}
    /\ verdict' =
        (IF outcomeStatus = "Committed" THEN "Success"
        ELSE (IF outcomeStatus = "RolledBack" THEN "RolledBack"
        ELSE (IF outcomeRecordMissing THEN
            (IF MisreadMissingAsSuccess THEN "Success" ELSE "Unknown")
        ELSE verdict)))
    /\ UNCHANGED <<attemptNo, phase, handlerResult, dbOutcome,
                   entityEventCount, entityEventsUntagged, correlationOk,
                   outcomeStatus, outcomeRecordCount, outcomeRecordMissing,
                   exceptionPath, processDied>>

Next ==
    BeginAttempt1
    \/ \E n \in 1..MaxAttempts : RetryAttempt(n)
    \/ \E c \in 1..2 : FlushEntityEvents(c)
    \/ HandlerCompleted
    \/ HandlerSucceeds \/ HandlerFails
    \/ StartCommit \/ StartRollback
    \/ CommitConfirmed \/ CommitAmbiguous \/ CommitFails
    \/ RollbackDone \/ RollbackFails
    \/ \E st \in {"Committed", "RolledBack", "Absent", "NoRecord"} : WriteOutcomeRecord(st)
    \/ \E ds \in {"Committed", "Missing"} : \E b \in {TRUE, FALSE} : AuditPersistenceObserved(ds, b)
    \/ DiscardOutcomeRecord \/ RecordMissingAmbiguous
    \/ LoseOutcomeRecord
    \/ ReadAudit

Spec == Init /\ [][Next]_vars

(* -----------------------------------------------------------------------
   Fairness/assumption set (A1, module header).
   ----------------------------------------------------------------------- *)
AuditProgress ==
    BeginAttempt1 \/ \E n \in 1..MaxAttempts : RetryAttempt(n)
    \/ \E c \in 1..2 : FlushEntityEvents(c)
    \/ HandlerSucceeds \/ HandlerFails
    \/ StartCommit \/ StartRollback
    \/ CommitConfirmed \/ CommitAmbiguous \/ CommitFails
    \/ RollbackDone \/ RollbackFails
    \/ \E st \in {"Committed", "RolledBack", "Absent", "NoRecord"} : WriteOutcomeRecord(st)
    \/ \E ds \in {"Committed", "Missing"} : \E b \in {TRUE, FALSE} : AuditPersistenceObserved(ds, b)
    \/ DiscardOutcomeRecord \/ RecordMissingAmbiguous
    \/ LoseOutcomeRecord

FlushAction == \E c \in 1..2 : FlushEntityEvents(c)

Liveness ==
    Spec
    /\ WF_vars(AuditProgress)   \* A1
    /\ WF_vars(FlushAction)     \* every attempt's handler flushes (PV014:
                                \* command handlers call >=1 repository
                                \* mutation). NOTE: FlushAction ⊆
                                \* AuditProgress, so this WF is subsumed by
                                \* A1 — declared separately only so the
                                \* PV014 flush guarantee reads as its own
                                \* assumption line, not an A1 corollary.

(* -----------------------------------------------------------------------
   SAFETY.
   ----------------------------------------------------------------------- *)
TypeOK ==
    /\ attemptNo \in 0..MaxAttempts
    /\ phase \in Phases
    /\ handlerResult \in {"Pending", "Success", "Failure"}
    /\ dbOutcome \in DbOutcomes
    /\ entityEventCount \in 0..2
    /\ entityEventsUntagged \in BOOLEAN
    /\ correlationOk \in BOOLEAN
    /\ outcomeStatus \in Outcomes
    /\ outcomeRecordCount \in 0..2
    /\ outcomeRecordMissing \in BOOLEAN
    /\ exceptionPath \in BOOLEAN
    /\ verdict \in Verdicts
    /\ processDied \in BOOLEAN

(* A rolled-back mutation's trail carries the rollback context: entity
   events without the rolled-back outcome record read as "something
   happened" with no context — the independence problem the NOTE comment
   describes. The current implementation's exception-path discard
   (ExceptionPathRecordsOutcome=FALSE) violates it; record loss
   (AuditPersistenceCanFail) violates it too. *)
AuditSoundness ==
    phase \in {"Settled", "Died"}
        => dbOutcome # "RolledBack" \/ entityEventCount = 0
           \/ (outcomeRecordCount > 0 /\ outcomeStatus = "RolledBack")

(* Entity events carry attempt identity: untagged events conflate the
   attempts sharing one correlation id. The current implementation's
   untagged entity events violate it. *)
AuditAttemptIsolation ==
    ~entityEventsUntagged \/ entityEventCount = 0

(* A Committed outcome record matches the database. *)
AuditOutcomeConsistency ==
    outcomeStatus = "Committed" => dbOutcome = "Committed"

(* A committed attempt is never represented as definitively rolled back. *)
NoFalseRollback ==
    outcomeStatus = "RolledBack" => dbOutcome = "RolledBack"

(* Missing outcome evidence is not interpreted as success: a success
   verdict requires a written outcome record. *)
MissingOutcomeIsUnknown ==
    verdict = "Success" => outcomeRecordCount > 0

(* Records remain attributable to the logical command: records exist only
   when the correlation id is carried. *)
AuditCorrelationIntegrity ==
    entityEventCount > 0 \/ outcomeRecordCount > 0 => correlationOk

(* One outcome record per attempt. *)
AuditRecordUniqueness ==
    outcomeRecordCount <= 1

(* -----------------------------------------------------------------------
   PROGRESS.
   ----------------------------------------------------------------------- *)
SettlesAudit ==
    [](phase \in {"Handler", "Committing", "RollingBack", "Recording"}
       => <> (phase \in {"Settled", "Died"}))

(* -----------------------------------------------------------------------
   WITNESSES (vacuity/reachability), settle-style escapes.
   ----------------------------------------------------------------------- *)
WitnessAttemptSettled ==
    <>(phase \in {"Settled", "Died"})

WitnessEntityAudit ==
    <>(entityEventCount > 0)

(* The no-more-records regime: settled with the retry budget spent (or
   retries disabled) — absorbing, so a record can no longer be written. *)
NonArrivalRecorded ==
    phase = "Settled" \/ (attemptNo >= MaxAttempts \/ ~RetryEnabled)

(* Negated state invariants for dedicated reachability configurations.
   Retry reachability is deliberately separate from correlation identity:
   AuditCorrelationIntegrity and the CorrelationIdDropped control establish
   the latter; this witness proves only that a second attempt is reachable. *)
NoAttemptSettledWitness ==
    ~(phase \in {"Settled", "Died"})
NoEntityAuditWitness ==
    ~(entityEventCount > 0)
NoOutcomeRecordedWitness ==
    ~(outcomeRecordCount > 0)
NoRolledBackAuditedWitness ==
    ~(outcomeStatus = "RolledBack")
NoRetriedAttemptWitness ==
    ~(attemptNo >= 2)

WitnessOutcomeRecorded ==
    <>(outcomeRecordCount > 0) \/ <>[]NonArrivalRecorded

WitnessRolledBackAudited ==
    <>(outcomeStatus = "RolledBack") \/ <>[]NonArrivalRecorded

WitnessRetriedAttempt ==
    <>(attemptNo >= 2) \/ <>[](attemptNo < 2 \/ ~RetryEnabled \/ attemptNo >= MaxAttempts)

=============================================================================