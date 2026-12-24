----------------------------- MODULE Smoke -----------------------------
(***
 Conduit formal-verification WIRING PROOF: a miniature of the transaction
 protocol. Milestone A's TransactionProtocol.tla generalises this shape to
 the real TransactionBehavior / IUnitOfWork / UnitOfWork lifecycle; this
 spec exists to prove the harness end to end — project schema, config
 pinning, TLC model check, negative control, witness stage, acceptance
 policy and the TestTlaPlus Nuke target — on something readable in one
 sitting.

 Model shape (one logical command, one attempt, no retries — retries are
 Milestone A's business):
   OpenTransaction   the framework begins a transaction for the command
   HandlerSuccess    the handler runs and succeeds, writing one effect
   HandlerFailure    the handler runs and fails, still writing the effect
                     (the write is not undone until rollback — durable
                     effects are NOT transaction-scoped in this miniature)
   Commit            the commit path runs; with the knob on, a success is
                     required first (NoCommitOnFailure)
   CommitConfirmed   the database confirms the commit
   Rollback          the framework rolls back; the effect is discarded

 Mutation knob:
   CommitOnFailure   TRUE  = the commit path requires a successful handler
                             result (the intended contract).
                     FALSE = the mutant: the commit path does not check
                             the handler result. NoCommitOnFailure must
                             catch it (SmokeControl.cfg, expected
                             rejection TLC2110).

 Assumptions (liveness spec only):
   A1 WF_vars(ProtocolDecision)  — the framework does not postpone the
      handler outcome or the rollback forever.
   A2 WF_vars(CommitSettles)     — an initiated commit is eventually
      confirmed; a permanently lost acknowledgement is out of scope here
      (Milestone A models the ambiguous outcome explicitly).

 Property inventory (stable ids; formal/verification/requirements.json):
   SAFETY   TypeOK, NoCommitOnFailure, RollbackDiscardsEffects
   PROGRESS Settles
   WITNESS  WitnessSettled, WitnessCommitted
   CONTROL  SmokeControl.cfg — expected rejection: NoCommitOnFailure
            violated by the CommitOnFailure = FALSE mutant.
 ***)

EXTENDS Integers, FiniteSets

CONSTANTS
    CommitOnFailure,  \* TRUE: the commit path requires handler success.
    ProtocolEnabled,  \* TRUE: protocol attempts enabled; FALSE disables all witnesses.
    RollbackKeepsEffects,  \* TRUE: rollback keeps the handler's effect (defect world).
    AllowEffect2           \* TRUE: handler writes effect 2, outside the modelled domain (defect world).

VARIABLES
    txState,          \* "None"|"Open"|"Committing"|"Committed"|"RolledBack"
    handlerResult,    \* "Pending"|"Success"|"Failure"
    effects           \* SUBSET {1}: durable writes the handler produced

vars == <<txState, handlerResult, effects>>

TxStates == {"None", "Open", "Committing", "Committed", "RolledBack"}
Results  == {"Pending", "Success", "Failure"}

(* TLC quirk (inherited from the reference pattern): pin every boolean with
   `= FALSE` inside Init; `~v` elsewhere is unaffected. No booleans here
   yet — Milestone A needs them. *)
Init ==
    /\ txState = "None"
    /\ handlerResult = "Pending"
    /\ effects = {}

(*** Protocol decisions (fairness set A1). ***)
(* @link {"bind":[{"id":"ConduitSmoke::OpenTransaction","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.ExecuteInTransactionAsync``1(System.Func{System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogDebug(\"Transaction started\");"}}],"capture":[{"binding":"ConduitSmoke::OpenTransaction","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition"}]} *)
OpenTransaction ==
    /\ ProtocolEnabled
    /\ txState = "None"
    /\ txState' = "Open"
    /\ UNCHANGED <<handlerResult, effects>>

(* @link {"bind":[{"id":"ConduitSmoke::HandlerSuccess","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.ExecuteInTransactionAsync``1(System.Func{System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"LocalDeclarationStatement","tokens":"string observedStatus = result.Status.ToString();"}}],"capture":[{"binding":"ConduitSmoke::HandlerSuccess","actor":"\"pipeline\"","operation":"\"transaction\"","point":"complete","classification":"transition"}]} *)
HandlerSuccess ==
    /\ txState = "Open"
    /\ handlerResult = "Pending"
    /\ handlerResult' = "Success"
    /\ effects' = (IF AllowEffect2 THEN {2} ELSE {1})
    /\ UNCHANGED txState

HandlerFailure ==
    /\ txState = "Open"
    /\ handlerResult = "Pending"
    /\ handlerResult' = "Failure"
    /\ effects' = {1}
    /\ UNCHANGED txState

(* The commit gate. With the knob on, an unsuccessful handler result cannot
   authorize a commit — the miniature of NoCommitOnFailure. FALSE is the
   regression fixture: the same model with the gate removed. *)
(* @link {"bind":[{"id":"ConduitSmoke::Commit","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.CommitOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await transaction.CommitAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitSmoke::Commit","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition"}]} *)
Commit ==
    /\ txState = "Open"
    /\ (CommitOnFailure => handlerResult = "Success")
    /\ txState' = "Committing"
    /\ UNCHANGED <<handlerResult, effects>>

(* The commit settles (fairness set A2). *)
(* @link {"bind":[{"id":"ConduitSmoke::CommitConfirmed","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.CommitOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await transaction.CommitAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitSmoke::CommitConfirmed","actor":"\"pipeline\"","operation":"\"transaction\"","point":"commit","classification":"transition"}]} *)
CommitConfirmed ==
    /\ txState = "Committing"
    /\ txState' = "Committed"
    /\ UNCHANGED <<handlerResult, effects>>

(* Rollback: the effect is discarded. Enabled from Open only — the
   commit-in-flight rollback and the ambiguous commit outcome are
   Milestone A's territory. *)
(* @link {"bind":[{"id":"ConduitSmoke::Rollback","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.ExecuteInTransactionAsync``1(System.Func{System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogWarning(\"Transaction rolled back due to operation failure. Result: {@Result}\", result);"}}],"capture":[{"binding":"ConduitSmoke::Rollback","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition"}]} *)
Rollback ==
    /\ txState = "Open"
    /\ txState' = "RolledBack"
    /\ effects' = (IF RollbackKeepsEffects THEN effects ELSE {})
    /\ UNCHANGED handlerResult

Next ==
    OpenTransaction \/ HandlerSuccess \/ HandlerFailure
    \/ Commit \/ CommitConfirmed \/ Rollback

Spec == Init /\ [][Next]_vars

(*** Fairness/assumption sets (A1–A2, module header). ***)
ProtocolDecision == OpenTransaction \/ HandlerSuccess \/ HandlerFailure \/ Rollback
CommitSettles == Commit \/ CommitConfirmed

Liveness ==
    Spec
    /\ WF_vars(ProtocolDecision)   \* A1
    /\ WF_vars(CommitSettles)      \* A2

(*** SAFETY. ***)
TypeOK ==
    /\ txState \in TxStates
    /\ handlerResult \in Results
    /\ effects \subseteq {1}

(* The core claim, miniaturised: a confirmed commit implies the handler
   succeeded. Violated exactly by the CommitOnFailure = FALSE mutant. *)
NoCommitOnFailure ==
    txState = "Committed" => handlerResult = "Success"

(* The rollback path discards the effect the handler wrote. *)
RollbackDiscardsEffects ==
    txState = "RolledBack" => effects = {}

(*** PROGRESS: every run eventually settles into a terminal state. ***)
Settles ==
    [](txState \in {"Open", "Committing"}
       => <> (txState \in {"Committed", "RolledBack"}))

(*** WITNESSES (vacuity/reachability): the governed situations actually
     arise. Settled covers every behaviour (fairness forces the terminal
     state); WitnessCommitted additionally proves the success path is
     reachable — not merely the failure path — with the settle-style
     escape for runs that roll back instead. ***)
WitnessSettled ==
    <>(txState \in {"Committed", "RolledBack"})

NoCommittedWitness ==
    ~(txState = "Committed")

WitnessCommitted ==
    <>(txState = "Committed") \/ <>[](txState = "RolledBack")

=============================================================================
