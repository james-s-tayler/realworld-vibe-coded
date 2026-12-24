----------------------------- MODULE RetryProtocol -----------------------------
\* Dedicated retry contract for Round 7. This model is deliberately separate
\* from TransactionProtocol.tla: the transaction model checks the lifecycle,
\* while this model checks the logical-command/attempt boundary and the
\* SQL Server retry policy. The two are composed by the verification report and
\* the implementation correspondence, not by hiding one another's states.
\*
\* Current implementation evidence covers transient retry, bounded exhaustion,
\* deterministic failure, SQL error classification, fresh EF change tracking,
\* and durable exactly-once effects. The remaining identities and reconciliation
\* actions are explicit target contracts, not claims that every mechanism is
\* already implemented.

EXTENDS Naturals, FiniteSets

CONSTANTS MaxAttempts, RetryEnabled, BlindReplayAllowed,
          RetryAfterCancellationAllowed, ReconcileAvailable, UniqueEffect,
          AllowPayloadMismatch, AllowCrossTenantReplay, AllowDeterministicRetry,
          AllowAuditOmission, RetryReusesAttemptId, AllowBlindReconcile,
          AllowFalseSuccessReconcile, AllowFalseFailureReconcile, AllowOutcomeDrift, RetryCarriesEffect

VARIABLES attemptNo, phase, failureClass, retryCause, cancelled,
          retryAfterCancellation, effectCommits, attemptEffect,
          commandOutcome, reconciledOutcome, attemptIds, auditAttemptIds,
          payloadMismatch, crossTenantEffect, logicalCommands, durableJournal,
          admittedRequests

LogicalIds == {"command-a", "command-b"}
Tenants == {"tenant-a", "tenant-b"}
Payloads == {"payload-1", "payload-2"}
Principals == {"principal-a", "principal-b"}

Phases == {"Idle", "Running", "Failed", "Committing", "Committed",
           "Ambiguous", "Reconciled", "Terminal"}
FailureClasses == {"None", "Transient", "Deterministic", "Cancelled", "Ambiguous"}
CommandOutcomes == {"None", "Committed", "RolledBack", "Ambiguous"}
ReconciledOutcomes == {"None", "Committed", "RolledBack"}

vars == <<attemptNo, phase, failureClass, retryCause, cancelled,
          retryAfterCancellation, effectCommits, attemptEffect,
          commandOutcome, reconciledOutcome, attemptIds, auditAttemptIds,
          payloadMismatch, crossTenantEffect, logicalCommands, durableJournal,
          admittedRequests>>

Init ==
    /\ attemptNo = 0
    /\ phase = "Idle"
    /\ failureClass = "None"
    /\ retryCause = "None"
    /\ cancelled = FALSE
    /\ retryAfterCancellation = FALSE
    /\ effectCommits = 0
    /\ attemptEffect = 0
    /\ commandOutcome = "None"
    /\ reconciledOutcome = "None"
    /\ attemptIds = {}
    /\ auditAttemptIds = {}
    /\ payloadMismatch = FALSE
    /\ crossTenantEffect = 0
    /\ logicalCommands = {}
    /\ durableJournal = {}
    /\ admittedRequests = {}

\* A submission is admitted only when its logical identity, tenant and principal
\* have not already claimed the durable reservation. The admitted payload is
\* stored independently of any later handler mutation.
Admit(commandId, tenantId, principalId, payload) ==
    /\ phase = "Idle"
    /\ commandId \in LogicalIds
    /\ tenantId \in Tenants
    /\ principalId \in Principals
    /\ payload \in Payloads
    /\ \A other \in admittedRequests :
          other.commandId # commandId \/ other.tenantId # tenantId \/ other.principalId # principalId
    /\ admittedRequests' = admittedRequests \cup
          {[commandId |-> commandId, tenantId |-> tenantId,
            principalId |-> principalId, payload |-> payload, state |-> "Reserved"]}
    /\ UNCHANGED <<attemptNo, phase, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   commandOutcome, reconciledOutcome, attemptIds, auditAttemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal>>

\* A logical command begins one execution attempt. Attempt identity is unique
\* by construction; audit identity is a subset of the attempts that have ended.
(* @link {"bind":[{"id":"ConduitRetry::Begin","source":{"symbol":"M:Server.SharedKernel.MediatR.TransactionBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogInformation(\"Starting journaled command execution for {RequestName}\", typeof(TRequest).Name);"}}],"capture":[{"binding":"ConduitRetry::Begin","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition"}]} *)
Begin ==
    /\ phase = "Idle"
    /\ phase' = "Running"
    /\ attemptNo' = 1
    /\ attemptIds' = {1}
    /\ UNCHANGED <<failureClass, retryCause, cancelled, retryAfterCancellation,
                   effectCommits, attemptEffect, commandOutcome, reconciledOutcome,
                   auditAttemptIds, payloadMismatch, crossTenantEffect,
                   logicalCommands, durableJournal, admittedRequests>>

\* Reserve the logical command and its business outcome atomically. A competing
\* submission for the same identity observes this record instead of executing.
Reserve(commandId, tenantId, principalId, payload) ==
    /\ phase = "Running"
    /\ ~\E request \in admittedRequests :
          request.commandId = commandId /\ request.tenantId = tenantId
    /\ logicalCommands' = logicalCommands \cup
          {[commandId |-> commandId, tenantId |-> tenantId,
            principalId |-> principalId, payload |-> payload, state |-> "Reserved"]}
    /\ durableJournal' = durableJournal \cup
          {[commandId |-> commandId, tenantId |-> tenantId,
            principalId |-> principalId, payload |-> payload, state |-> "Reserved"]}
    /\ UNCHANGED <<attemptNo, phase, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   commandOutcome, reconciledOutcome, attemptIds, auditAttemptIds,
                   payloadMismatch, crossTenantEffect, admittedRequests>>

\* A later submission with the same durable identity returns the stored outcome.
ReplayReserved(commandId, tenantId, principalId) ==
    /\ phase = "Running"
    /\ \E record \in durableJournal :
          record.commandId = commandId /\ record.tenantId = tenantId
    /\ UNCHANGED <<attemptNo, phase, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   commandOutcome, reconciledOutcome, attemptIds, auditAttemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal,
                   admittedRequests>>

AdmitHidden == \E commandId \in LogicalIds, tenantId \in Tenants, principalId \in Principals, payload \in Payloads :
          Admit(commandId, tenantId, principalId, payload)
ReserveHidden == \E commandId \in LogicalIds, tenantId \in Tenants, principalId \in Principals, payload \in Payloads :
          Reserve(commandId, tenantId, principalId, payload)
ReplayReservedHidden == \E commandId \in LogicalIds, tenantId \in Tenants, principalId \in Principals :
          ReplayReserved(commandId, tenantId, principalId)

\* Only an explicitly transient failure is retry-eligible. The failed attempt's
\* durable effect is rolled back before the strategy considers another attempt.
TransientFailure ==
    /\ phase = "Running"
    /\ failureClass = "None"
    /\ phase' = "Failed"
    /\ failureClass' = "Transient"
    /\ auditAttemptIds' = auditAttemptIds \cup {attemptNo}
    /\ UNCHANGED <<attemptNo, retryCause, cancelled, retryAfterCancellation,
                   effectCommits, attemptEffect, commandOutcome, reconciledOutcome, attemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

DeterministicFailure ==
    /\ phase = "Running"
    /\ failureClass = "None"
    /\ phase' = "Terminal"
    /\ failureClass' = "Deterministic"
    /\ commandOutcome' = (IF effectCommits = 0 THEN "RolledBack" ELSE "Ambiguous")
    /\ auditAttemptIds' = auditAttemptIds \cup {attemptNo}
    /\ UNCHANGED <<attemptNo, retryCause, cancelled, retryAfterCancellation,
                   effectCommits, attemptEffect, reconciledOutcome, attemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

Cancel ==
    /\ phase \in {"Running", "Failed"}
    /\ ~cancelled
    /\ cancelled' = TRUE
    /\ auditAttemptIds' = auditAttemptIds \cup {attemptNo}
    /\ UNCHANGED <<phase, attemptNo, failureClass, retryCause, retryAfterCancellation,
                   effectCommits, attemptEffect, commandOutcome, reconciledOutcome,
                   attemptIds, payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

\* Cancellation is observed separately from the strategy's retry decision. The
\* corrected configuration settles without another attempt; the defect control
\* can make the retry decision while cancelled is already true.
SettleCancelled ==
    /\ phase \in {"Running", "Failed"}
    /\ cancelled
    /\ phase' = "Terminal"
    /\ failureClass' = "Cancelled"
    /\ commandOutcome' = (IF effectCommits = 0 THEN "None" ELSE "Ambiguous")
    /\ auditAttemptIds' = auditAttemptIds \cup {attemptNo}
    /\ UNCHANGED <<attemptNo, retryCause, cancelled, retryAfterCancellation,
                   effectCommits, attemptEffect, reconciledOutcome, attemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

\* Retry is admitted only below the budget, for a transient cause, and — in the
\* corrected world — only while the request has not been cancelled.
Retry ==
    /\ phase = "Failed"
    /\ failureClass = "Transient"
    /\ RetryEnabled
    /\ attemptNo < MaxAttempts
    /\ (RetryAfterCancellationAllowed \/ ~cancelled)
    /\ phase' = "Running"
    /\ attemptNo' = attemptNo + 1
    /\ attemptIds' = (IF RetryReusesAttemptId THEN attemptIds ELSE attemptIds \cup {attemptNo + 1})
    /\ attemptEffect' = (IF RetryCarriesEffect THEN attemptEffect ELSE 0)
    /\ failureClass' = "None"
    /\ retryCause' = "Transient"
    /\ retryAfterCancellation' = (retryAfterCancellation \/ cancelled)
    /\ UNCHANGED <<cancelled, effectCommits, commandOutcome, reconciledOutcome,
                   auditAttemptIds, payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

\* Defect-world control: a deterministic failure is retried only when the
\* configuration explicitly permits it. RetryEligibility must reject that world.
DeterministicRetry ==
    /\ phase = "Terminal"
    /\ failureClass = "Deterministic"
    /\ AllowDeterministicRetry
    /\ attemptNo < MaxAttempts
    /\ (RetryAfterCancellationAllowed \/ ~cancelled)
    /\ phase' = "Running"
    /\ attemptNo' = attemptNo + 1
    /\ attemptIds' = (IF RetryReusesAttemptId THEN attemptIds ELSE attemptIds \cup {attemptNo + 1})
    /\ attemptEffect' = (IF RetryCarriesEffect THEN attemptEffect ELSE 0)
    /\ failureClass' = "None"
    /\ retryCause' = "Deterministic"
    /\ retryAfterCancellation' = (retryAfterCancellation \/ cancelled)
    /\ UNCHANGED <<cancelled, effectCommits, commandOutcome, reconciledOutcome,
                   auditAttemptIds, payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

(* @link {"bind":[{"id":"ConduitRetry::CommitIssued","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.CommitOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await transaction.CommitAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitRetry::CommitIssued","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition"}]} *)
CommitIssued ==
    /\ phase = "Running"
    /\ phase' = "Committing"
    /\ UNCHANGED <<attemptNo, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   commandOutcome, reconciledOutcome, attemptIds, auditAttemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

(* @link {"bind":[{"id":"ConduitRetry::CommitConfirmed","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.CommitOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await transaction.CommitAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitRetry::CommitConfirmed","actor":"\"pipeline\"","operation":"\"transaction\"","point":"commit","classification":"transition"}]} *)
CommitConfirmed ==
    /\ phase = "Committing"
    /\ phase' = "Committed"
    /\ effectCommits' = effectCommits + 1
    /\ attemptEffect' = attemptEffect + 1
    /\ commandOutcome' = "Committed"
    /\ auditAttemptIds' = auditAttemptIds \cup {attemptNo}
    /\ UNCHANGED <<attemptNo, failureClass, retryCause, cancelled,
                   retryAfterCancellation, reconciledOutcome, attemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

\* The provider applied the effect but the acknowledgement was lost. The
\* durable effect and the caller's uncertain outcome are both represented.
CommitAckLost ==
    /\ phase = "Committing"
    /\ phase' = "Ambiguous"
    /\ effectCommits' = effectCommits + 1
    /\ attemptEffect' = attemptEffect + 1
    /\ commandOutcome' = "Ambiguous"
    /\ auditAttemptIds' = auditAttemptIds \cup {attemptNo}
    /\ UNCHANGED <<attemptNo, failureClass, retryCause, cancelled,
                   retryAfterCancellation, reconciledOutcome, attemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

\* A commit may fail before the provider applies the effect while the caller
\* still cannot distinguish the outcome from a lost acknowledgement. Independent
\* reconciliation can therefore observe either durable outcome.
CommitFaultBeforeEffect ==
    /\ phase = "Committing"
    /\ phase' = "Ambiguous"
    /\ commandOutcome' = "Ambiguous"
    /\ auditAttemptIds' = auditAttemptIds \cup {attemptNo}
    /\ UNCHANGED <<attemptNo, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   reconciledOutcome, attemptIds, payloadMismatch, crossTenantEffect,
                   logicalCommands, durableJournal, admittedRequests>>

\* A blind replay is a defect-world action. It is disabled in the corrected
\* configuration and is the negative control for non-idempotent duplicate effects.
BlindReplay ==
    /\ phase = "Ambiguous"
    /\ BlindReplayAllowed
    /\ attemptNo < MaxAttempts
    /\ phase' = "Running"
    /\ attemptNo' = attemptNo + 1
    /\ attemptIds' = (IF RetryReusesAttemptId THEN attemptIds ELSE attemptIds \cup {attemptNo + 1})
    /\ attemptEffect' = (IF RetryCarriesEffect THEN attemptEffect ELSE 0)
    /\ failureClass' = "None"
    /\ retryCause' = "Ambiguous"
    /\ UNCHANGED <<cancelled, retryAfterCancellation, effectCommits,
                   commandOutcome, reconciledOutcome, auditAttemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

ReconcileCommitted ==
    /\ phase = "Ambiguous"
    /\ ReconcileAvailable
    /\ (AllowFalseSuccessReconcile \/ effectCommits > 0)
    /\ phase' = "Reconciled"
    /\ commandOutcome' = "Committed"
    /\ reconciledOutcome' = "Committed"
    /\ UNCHANGED <<attemptNo, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   attemptIds, auditAttemptIds, payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

ReconcileRolledBack ==
    /\ phase = "Ambiguous"
    /\ ReconcileAvailable
    /\ (AllowFalseFailureReconcile \/ AllowBlindReconcile \/ effectCommits = 0)
    /\ phase' = "Reconciled"
    /\ commandOutcome' = "RolledBack"
    /\ reconciledOutcome' = "RolledBack"
    /\ UNCHANGED <<attemptNo, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   attemptIds, auditAttemptIds, payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

\* A completed logical command can be replayed without repeating its business
\* effect when the command journal/unique constraint supplies the guarantee.
(* @link {"bind":[{"id":"ConduitRetry::ReplayCompleted","source":{"symbol":"M:Server.SharedKernel.MediatR.TransactionBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogInformation(\"Command application result {ResultStatus} for {RequestName}\", response.Status, typeof(TRequest).Name);"}}],"capture":[{"binding":"ConduitRetry::ReplayCompleted","actor":"\"pipeline\"","operation":"\"transaction\"","point":"complete","classification":"transition"}]} *)
ReplayCompleted ==
    /\ phase \in {"Committed", "Reconciled"}
    /\ UniqueEffect
    /\ phase' = "Terminal"
    /\ UNCHANGED <<attemptNo, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   commandOutcome, reconciledOutcome, attemptIds, auditAttemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

UnsafeReplay ==
    /\ phase \in {"Committed", "Reconciled"}
    /\ ~UniqueEffect
    /\ phase' = "Terminal"
    /\ effectCommits' = effectCommits + 1
    /\ UNCHANGED <<attemptNo, failureClass, retryCause, cancelled,
                   retryAfterCancellation, attemptEffect, commandOutcome,
                   reconciledOutcome, attemptIds, auditAttemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

PayloadMismatch ==
    /\ phase = "Idle"
    /\ AllowPayloadMismatch
    /\ payloadMismatch' = TRUE
    /\ UNCHANGED <<attemptNo, phase, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   commandOutcome, reconciledOutcome, attemptIds, auditAttemptIds,
                   crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

CrossTenantReplay ==
    /\ phase \in {"Committed", "Reconciled"}
    /\ AllowCrossTenantReplay
    /\ crossTenantEffect' = crossTenantEffect + 1
    /\ UNCHANGED <<attemptNo, phase, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   commandOutcome, reconciledOutcome, attemptIds, auditAttemptIds,
                   payloadMismatch, logicalCommands, durableJournal, admittedRequests>>

\* Defect-world control for the per-attempt audit trail. The corrected
\* configuration disables this action; the audit control enables it and must
\* violate AuditAttemptCompleteness rather than merely the subset invariant.
AuditOmission ==
    /\ phase \in {"Failed", "Terminal", "Committed", "Ambiguous", "Reconciled"}
    /\ AllowAuditOmission
    /\ auditAttemptIds' = {}
    /\ UNCHANGED <<attemptNo, phase, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   commandOutcome, reconciledOutcome, attemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

\* Defect-world control: a settled outcome is re-reported without
\* changing the durable effect count — the outcome, not the effect,
\* is what the invariants must catch.
OutcomeDrift ==
    /\ phase = "Committed"
    /\ AllowOutcomeDrift
    /\ commandOutcome' = "RolledBack"
    /\ UNCHANGED <<attemptNo, phase, failureClass, retryCause, cancelled,
                   retryAfterCancellation, effectCommits, attemptEffect,
                   reconciledOutcome, attemptIds, auditAttemptIds,
                   payloadMismatch, crossTenantEffect, logicalCommands, durableJournal, admittedRequests>>

Next == \E commandId \in LogicalIds, tenantId \in Tenants, principalId \in Principals, payload \in Payloads :
          Admit(commandId, tenantId, principalId, payload) \/ Reserve(commandId, tenantId, principalId, payload) \/ ReplayReserved(commandId, tenantId, principalId)
        \/ Begin \/ TransientFailure \/ DeterministicFailure \/ Cancel \/ SettleCancelled \/ Retry \/ DeterministicRetry
        \/ CommitIssued \/ CommitConfirmed \/ CommitAckLost \/ CommitFaultBeforeEffect \/ BlindReplay
        \/ ReconcileCommitted \/ ReconcileRolledBack \/ ReplayCompleted \/ UnsafeReplay
        \/ PayloadMismatch \/ CrossTenantReplay \/ AuditOmission \/ OutcomeDrift

WitnessStateBound ==
    /\ Cardinality(admittedRequests) <= 1
    /\ Cardinality(logicalCommands) <= 1
    /\ Cardinality(durableJournal) <= 1

Spec == Init /\ [][Next]_vars
Liveness == Spec /\ SF_vars(Next)

TypeOK ==
    /\ attemptNo \in 0..MaxAttempts
    /\ phase \in Phases
    /\ failureClass \in FailureClasses
    /\ retryCause \in FailureClasses
    /\ cancelled \in BOOLEAN
    /\ retryAfterCancellation \in BOOLEAN
    /\ effectCommits >= 0
    /\ attemptEffect >= 0
    /\ commandOutcome \in CommandOutcomes
    /\ reconciledOutcome \in ReconciledOutcomes
    /\ attemptIds \subseteq 1..MaxAttempts
    /\ auditAttemptIds \subseteq attemptIds
    /\ Cardinality(attemptIds) = attemptNo
    /\ payloadMismatch \in BOOLEAN
    /\ crossTenantEffect >= 0
    /\ \A request \in admittedRequests :
          /\ request.commandId \in LogicalIds
          /\ request.tenantId \in Tenants
          /\ request.principalId \in Principals
          /\ request.payload \in Payloads
          /\ request.state \in {"Reserved", "Committed", "RolledBack", "Uncertain"}
    /\ \A record \in durableJournal :
          /\ record.commandId \in LogicalIds
          /\ record.tenantId \in Tenants
          /\ record.principalId \in Principals
          /\ record.payload \in Payloads
          /\ record.state \in {"Reserved", "Committed", "RolledBack", "Uncertain"}
    /\ \A record \in logicalCommands :
          /\ record.commandId \in LogicalIds
          /\ record.tenantId \in Tenants
          /\ record.principalId \in Principals
          /\ record.payload \in Payloads
          /\ record.state \in {"Reserved", "Committed", "RolledBack", "Uncertain"}

RetryBudgetSafety == attemptNo <= MaxAttempts /\ Cardinality(attemptIds) = attemptNo

\* Every ordinary retry has a transient cause; blind replay is labelled separately
\* so it cannot masquerade as proof of retry eligibility.
RetryEligibility == (phase = "Running" /\ attemptNo > 1 /\ retryCause # "Ambiguous") => retryCause = "Transient"

RetryIsolation == (phase = "Running" /\ attemptNo > 1) => attemptEffect = 0
CancellationStopsRetry == ~retryAfterCancellation
NonIdempotentEffectSafety == effectCommits <= 1

AmbiguousCommitSafety ==
    /\ ((phase = "Reconciled" /\ reconciledOutcome = "RolledBack") => effectCommits = 0)
    /\ ((phase = "Reconciled" /\ reconciledOutcome = "Committed") => effectCommits = 1)

\* Every ended attempt has an audit identity. Unlike the subset relation in
\* TypeOK, this property fails when the audit updates are removed.
AuditAttemptCompleteness == (phase \in {"Failed", "Terminal", "Committed", "Ambiguous", "Reconciled"}) =>
      auditAttemptIds = attemptIds

AtMostOnceLogicalCommit == effectCommits <= 1

\* The durable effect and the caller-visible outcome cannot disagree about
\* whether a logical command succeeded. Ambiguous is explicitly not success.
AtomicCommandOutcome ==
    /\ (effectCommits > 0) => commandOutcome \in {"Committed", "Ambiguous"}
    /\ (phase = "Committed") => commandOutcome = "Committed"
    /\ (phase = "Reconciled" /\ reconciledOutcome = "Committed") => commandOutcome = "Committed"

NoFalseSuccess == commandOutcome = "Committed" => effectCommits > 0
NoFalseFailure == commandOutcome = "RolledBack" => effectCommits = 0
ResultReplayConsistency == (phase = "Terminal" /\ commandOutcome = "Committed") => effectCommits = 1
AttemptIdentityUniqueness == Cardinality(attemptIds) = attemptNo

CommandIdentityIntegrity == ~payloadMismatch
TenantIsolation == crossTenantEffect = 0

NoRetriedWitness == ~(attemptNo >= 2)
WitnessRetried == <>(attemptNo >= 2)
NoRolledBackWitness == ~(phase = "Reconciled" /\ reconciledOutcome = "RolledBack")
WitnessRolledBackWitness == <>(phase = "Reconciled" /\ reconciledOutcome = "RolledBack")
ConditionalProgress == (RetryEnabled /\ MaxAttempts > 1) => WitnessRetried
ConditionalRolledBackProgress == (ReconcileAvailable /\ UniqueEffect /\ RetryEnabled /\ ~AllowDeterministicRetry) =>
      WitnessRolledBackWitness

=============================================================================
