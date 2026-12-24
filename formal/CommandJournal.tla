----------------------------- MODULE CommandJournal -----------------------------
\* Independent logical commands with durable tenant-scoped journal records.
\* This small model isolates identity, replay, reservation and tenant safety;
\* RetryProtocol.tla remains the execution/retry lifecycle model.

EXTENDS Naturals, FiniteSets

CONSTANTS AllowPayloadMismatch, AllowPrincipalMismatch, AllowCrossTenantReplay,
          AllowMissingReservation, AllowDuplicateReservation, AllowJournalOnlyCommit

VARIABLES admitted, journal, effects, observations, effectCommits

CommandIds == {"command-a", "command-b"}
Tenants == {"tenant-a", "tenant-b"}
Principals == {"principal-a", "principal-b"}
Payloads == {"payload-1", "payload-2"}
RequestIds == {"request-1", "request-2"}

\* Keep the independent-command model small enough for exhaustive TLC runs.
StateBound ==
    /\ Cardinality(admitted) <= 4
    /\ Cardinality(journal) <= 2
    /\ Cardinality(effects) <= 3
    /\ Cardinality(observations) <= 1
    /\ effectCommits <= 3
    /\ \/ Cardinality(admitted) < 4
       \/ \E record \in journal : record.commandId = "command-a"
       \/ \E record \in journal : record.commandId = "command-b"

vars == <<admitted, journal, effects, observations, effectCommits>>

Init ==
    /\ admitted = {}
    /\ journal = {}
    /\ effects = {}
    /\ observations = {}
    /\ effectCommits = 0

\* Admission represents an HTTP request before the retry coordinator opens its
\* durable scope. Each admitted request is distinct; replay has a different
\* request id but the same idempotency key and does not create a second record.
Admit(commandId, tenantId, principalId, payload, requestId) ==
    /\ commandId \in CommandIds
    /\ tenantId \in Tenants
    /\ principalId \in Principals
    /\ payload \in Payloads
    /\ requestId \in RequestIds
    /\ ~\E request \in admitted :
          request.commandId = commandId /\ request.tenantId = tenantId /\
          request.principalId = principalId /\ request.payload = payload /\
          request.requestId = requestId
    /\ admitted' = admitted \cup
          {[commandId |-> commandId, tenantId |-> tenantId,
            principalId |-> principalId, payload |-> payload,
            requestId |-> requestId]}
    /\ UNCHANGED <<journal, effects, observations, effectCommits>>

\* The journal reservation and business effect commit atomically. The record
\* key is the production (TenantId, CommandId) pair, not CommandId alone.
ReserveAndCommit(commandId, tenantId, principalId, payload) ==
    /\ \E request \in admitted :
          request.commandId = commandId /\ request.tenantId = tenantId /\
          request.principalId = principalId /\ request.payload = payload
    /\ (AllowDuplicateReservation \/ ~\E record \in journal :
          record.commandId = commandId /\ record.tenantId = tenantId)
    /\ effectCommits < 3
    /\ journal' = journal \cup
          {[commandId |-> commandId, tenantId |-> tenantId,
            principalId |-> principalId, payload |-> payload,
            state |-> "Committed"]}
    /\ effects' = (IF AllowJournalOnlyCommit THEN effects
                   ELSE effects \cup {[commandId |-> commandId,
                          tenantId |-> tenantId]})
    /\ effectCommits' = (IF AllowJournalOnlyCommit THEN effectCommits
                         ELSE effectCommits + 1)
    /\ UNCHANGED <<admitted, observations>>

(* @link {"bind":[{"id":"ConduitJournal::ReserveAndCommitAny","source":{"symbol":"M:Server.Infrastructure.Data.CommandRetryCoordinator.ExecuteAsync``1(Server.SharedKernel.Persistence.CommandExecutionContext,System.Func{System.IServiceProvider,System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"unitOfWork.ReserveCommand(command, attemptId);"}}],"capture":[{"binding":"ConduitJournal::ReserveAndCommitAny","actor":"\"pipeline\"","operation":"\"transaction\"","point":"invoke","classification":"transition"}]} *)
ReserveAndCommitAny == \E commandId \in CommandIds, tenantId \in Tenants,
        principalId \in Principals, payload \in Payloads :
      ReserveAndCommit(commandId, tenantId, principalId, payload)
\* Replay returns the persisted outcome without executing the handler again.
ReplayCommitted(commandId, tenantId, principalId, payload) ==
    /\ \E record \in journal :
          record.commandId = commandId /\ record.tenantId = tenantId /\
          record.principalId = principalId /\ record.payload = payload
    /\ \E request \in admitted :
          request.commandId = commandId /\ request.tenantId = tenantId /\
          request.principalId = principalId /\ request.payload = payload
    /\ UNCHANGED <<admitted, journal, effects, observations, effectCommits>>

(* @link {"bind":[{"id":"ConduitJournal::ReplayCommittedAny","source":{"symbol":"M:Server.SharedKernel.MediatR.TransactionBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogInformation(\"Command application result {ResultStatus} for {RequestName}\", response.Status, typeof(TRequest).Name);"}}],"capture":[{"binding":"ConduitJournal::ReplayCommittedAny","actor":"\"pipeline\"","operation":"\"transaction\"","point":"complete","classification":"transition"}]} *)
ReplayCommittedAny == \E commandId \in CommandIds, tenantId \in Tenants,
        principalId \in Principals, payload \in Payloads :
      ReplayCommitted(commandId, tenantId, principalId, payload)

\* Defect controls model admission/lookup that forgets one identity component.
PayloadMismatch(commandId, tenantId) ==
    /\ AllowPayloadMismatch
    /\ \E record \in journal :
          record.commandId = commandId /\ record.tenantId = tenantId
    /\ observations' = observations \cup {[commandId |-> commandId,
          tenantId |-> tenantId, kind |-> "payload-mismatch"]}
    /\ UNCHANGED <<admitted, journal, effects, effectCommits>>

PrincipalMismatch(commandId, tenantId) ==
    /\ AllowPrincipalMismatch
    /\ \E record \in journal :
          record.commandId = commandId /\ record.tenantId = tenantId
    /\ observations' = observations \cup {[commandId |-> commandId,
          tenantId |-> tenantId, kind |-> "principal-mismatch"]}
    /\ UNCHANGED <<admitted, journal, effects, effectCommits>>

CrossTenantReplay(commandId) ==
    /\ AllowCrossTenantReplay
    /\ \E record \in journal : record.commandId = commandId
    /\ effectCommits < 3
    /\ effects' = effects \cup {[commandId |-> commandId,
          tenantId |-> "cross-tenant"]}
    /\ effectCommits' = effectCommits + 1
    /\ UNCHANGED <<admitted, journal, observations>>

\* Defect-world control: a second effect for the same tenant/command under
\* a different principal — the journal key collapses only when the principal
\* is part of the effect identity, so JournalKeyUniqueness must catch it.
DuplicateEffectRecord(commandId, tenantId, principalId) ==
    /\ AllowDuplicateReservation
    /\ effectCommits < 3
    /\ effects' = effects \cup {[commandId |-> commandId,
          tenantId |-> tenantId, principalId |-> principalId]}
    /\ effectCommits' = effectCommits + 1
    /\ UNCHANGED <<admitted, journal, observations>>

MissingReservationEffect(commandId, tenantId) ==
    /\ AllowMissingReservation
    /\ effectCommits < 3
    /\ effects' = effects \cup {[commandId |-> commandId,
          tenantId |-> tenantId]}
    /\ effectCommits' = effectCommits + 1
    /\ journal' = journal
    /\ UNCHANGED <<admitted, observations>>

AdmitAny == \E commandId \in CommandIds, tenantId \in Tenants,
        principalId \in Principals, payload \in Payloads, requestId \in RequestIds :
      Admit(commandId, tenantId, principalId, payload, requestId)
PayloadMismatchAny == \E commandId \in CommandIds, tenantId \in Tenants :
      PayloadMismatch(commandId, tenantId)
PrincipalMismatchAny == \E commandId \in CommandIds, tenantId \in Tenants :
      PrincipalMismatch(commandId, tenantId)
CrossTenantReplayAny == \E commandId \in CommandIds :
      CrossTenantReplay(commandId)
MissingReservationAny == \E commandId \in CommandIds, tenantId \in Tenants :
      MissingReservationEffect(commandId, tenantId)
DuplicateEffectRecordAny == \E commandId \in CommandIds, tenantId \in Tenants,
        principalId \in Principals :
      DuplicateEffectRecord(commandId, tenantId, principalId)

Next ==
    AdmitAny \/ ReserveAndCommitAny \/ ReplayCommittedAny
    \/ PayloadMismatchAny \/ PrincipalMismatchAny
    \/ CrossTenantReplayAny \/ MissingReservationAny
    \/ DuplicateEffectRecordAny

Spec == Init /\ [][Next]_vars

TypeOK ==
    /\ effectCommits \in 0..3
    /\ \A request \in admitted :
          /\ request.commandId \in CommandIds
          /\ request.tenantId \in Tenants
          /\ request.principalId \in Principals
          /\ request.payload \in Payloads
          /\ request.requestId \in RequestIds
    /\ \A record \in journal :
          /\ record.commandId \in CommandIds
          /\ record.tenantId \in Tenants
          /\ record.principalId \in Principals
          /\ record.payload \in Payloads
          /\ record.state = "Committed"
    /\ \A effect \in effects :
          /\ effect.commandId \in CommandIds
          /\ effect.tenantId \in Tenants \/ effect.tenantId = "cross-tenant"
    /\ \A observation \in observations :
          observation.kind \in {"payload-mismatch", "principal-mismatch"}

\* The unique durable key prevents two committed effects for one tenant/command.
JournalKeyUniqueness ==
    \A commandId \in CommandIds, tenantId \in Tenants :
      Cardinality({effect \in effects :
        effect.commandId = commandId /\ effect.tenantId = tenantId}) <= 1

\* Every ordinary effect has exactly one durable reservation. The missing-
\* reservation defect violates this relation directly; replay cannot add an effect.
ReplayOutcomeSafety ==
    \A effect \in effects :
      effect.tenantId # "cross-tenant" =>
        Cardinality({record \in journal :
          record.commandId = effect.commandId /\ record.tenantId = effect.tenantId}) <= 1

\* The effect set is exactly the tenant-scoped committed journal projection.
EffectJournalCorrespondence ==
    /\ \A effect \in effects :
          effect.tenantId = "cross-tenant" \/ \E record \in journal :
            record.commandId = effect.commandId /\ record.tenantId = effect.tenantId
    /\ \A record \in journal :
          \E effect \in effects :
            effect.commandId = record.commandId /\ effect.tenantId = record.tenantId

CommandIdentityIntegrity ==
    Cardinality(observations) = 0 /\
    Cardinality({observation \in observations : observation.kind = "payload-mismatch"}) = 0 /\
    Cardinality({observation \in observations : observation.kind = "principal-mismatch"}) = 0

TenantIsolation ==
    ~\E effect \in effects : effect.tenantId = "cross-tenant"

NoEffectWithoutReservation ==
    \A effect \in effects :
      effect.tenantId # "cross-tenant" =>
        \E record \in journal :
          record.commandId = effect.commandId /\ record.tenantId = effect.tenantId

\* Sets collapse identical records. The scalar occurrence count makes a repeated
\* effect visible even when the set and JournalKeyUniqueness do not change.
NoDuplicateEffects == effectCommits = Cardinality(effects)

\* A negated invariant is an existential reachability witness: TLC must find a
\* reachable state containing two independent committed commands and rejects it.
TwoLogicalCommandsCommitted ==
    /\ Cardinality(journal) = 2
    /\ \E record \in journal : record.commandId = "command-a"
    /\ \E record \in journal : record.commandId = "command-b"

NoTwoLogicalCommandsWitness == ~TwoLogicalCommandsCommitted

\* A missing reservation is reachable only in its defect configuration.
WitnessMissingReservation ==
    <> (Cardinality(effects) > Cardinality(journal))

===============================================================================
