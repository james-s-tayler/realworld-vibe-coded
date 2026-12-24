# Round 9 — Transactional Boundary Integrity, Retry Protocol Composition and Production Correspondence

## 1. Context

Repository:

https://github.com/james-s-tayler/realworld-vibe-coded

Branch: `tla-plus-integration`

Pull request:

https://github.com/james-s-tayler/realworld-vibe-coded/pull/706

Round 8 changeset:

https://github.com/james-s-tayler/realworld-vibe-coded/compare/567886be...eb8783e9

Independently reviewed revision:

`eb8783e9d9449e77092b657a82ed607568815b9e`

The framework has undergone eight rounds of formal specification development, production implementation correction, implementation correspondence, adversarial engineering and verification infrastructure development.

Round 8 introduced substantial architectural improvements:

- A durable SQL Server command execution journal.
- A dedicated logical command retry coordinator.
- A composite tenant-scoped command identity constraint.
- Journal reservation before handler execution.
- Atomic persistence of the successful command outcome with the journaled transaction.
- Fresh dependency scopes and deserialized command snapshots per execution attempt.
- Coordinator-owned bounded retry admission.
- Suppression of provider-level retries within journaled command attempts.
- Durable outcome reconciliation.
- Per-attempt audit identities.
- A real SQL Server workload demonstrating recovery of a non-idempotent command following controlled acknowledgement loss.
- A separate `CommandJournal.tla` specification.
- Improved durable-state modelling.
- Corrected disposal success/failure correspondence.
- Git index content-identity verification.

The reported mechanical verification results include:

- 465 passing server tests: 267 unit, 7 integration and 191 functional.
- 86 formal verification requirements exercised: 26 passing or conforming results and 60 intentional rejections.
- 50 passing NUKE tests.
- Pending human correspondence acceptance.

These are historical reported results and must be reconciled against the actual current repository state.

Round 8 is a substantial improvement over Round 7. The journal-based architecture should be preserved unless concrete evidence establishes that a different mechanism is necessary.

However, the independent review identified remaining production defects, incomplete formal semantics and missing implementation correspondence.

The most important remaining problem is that the framework applies a transactional retry architecture more generally than its established guarantees justify.

## 2. Operator authorization and Round 9 objective

The operator authorizes the architectural, implementation, specification and verification changes necessary to establish correct production retry behavior.

Production retries are intentional and must remain supported through a safe, qualified mechanism.

The primary objective is to complete four specific milestones:

1. Establish and enforce the actual transactional boundary of retriable commands.
2. Complete the composed formal semantics of retry, reservation, journal persistence, reconciliation and logical command execution.
3. Establish direct semantic correspondence between those formal semantics and the production implementation.
4. Improve the general code review and adversarial engineering skills using the failure modes discovered during previous rounds, and evaluate their effectiveness.

Do not undertake unrelated application redesign.

Do not permanently disable production retries as a substitute for engineering a correct implementation.

Do not leave essential mechanisms as architectural proposals.

Human correspondence acceptance remains an operator responsibility and is outside the agent's completion authority. Pending human acceptance must not be conflated with missing mechanical correspondence.

The intended framework contract remains:

> Effectively-once transactional command execution, durable outcome recovery, bounded retry admission, isolated execution attempts, correct audit attribution and explicit uncertainty under environmental failure.

This contract must be qualified by the actual supported execution boundaries. It does not imply unrestricted distributed exactly-once execution.

## 3. Independent review — findings requiring changes

The following findings are reproduced verbatim from the independent review of Round 8, with presentation-only conversion of graphical elements to Markdown.

Treat these findings as adversarial hypotheses. Independently investigate the source, reproduce the defects where feasible, establish their root causes and implement appropriate corrections.

Do not mechanically implement a suggested correction without establishing that it satisfies the intended contract.

### P1 — The registration command violates the journal's transaction atomicity assumption

[RegisterHandler.cs, lines 58–91](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.UseCases/Identity/Register/RegisterHandler.cs#L58-L91) · [InfrastructureServiceExtensions.cs, lines 49–79](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.Infrastructure/InfrastructureServiceExtensions.cs#L49-L79)

This is the most significant production finding in Round 8.

The command journal and `UnitOfWork` operate inside a transaction owned by `AppDbContext`.

However, `RegisterHandler` performs mutations through several independently resolved dependencies:

```csharp
await _tenantRepository.AddAsync(tenantInfo, cancellationToken);
await _tenantRepository.SaveChangesAsync(cancellationToken);
```

The tenant repository uses `TenantStoreDbContext`, not the journal's `AppDbContext`.

Furthermore, the handler explicitly resets the HTTP request's dependency scope:

```csharp
_httpContextAccessor.HttpContext!.SetTenantInfo(
    tenantInfo,
    resetServiceProviderScope: true);
```

It subsequently resolves a new `UserManager`, `RoleManager` and author repository through `HttpContext.RequestServices`.

These are not guaranteed to participate in the transaction owned by the command coordinator.

| Coordinator transaction | Independent contexts |
|---|---|
| Command reservation | Tenant creation |
| Journal outcome | User creation |
| Rollback | Role assignment |
| | Author creation |
| | Effects may survive |

The command journal can roll back without rolling back all the command's business effects.

Consider this counterexample:

1. Registration reserves its logical command identity.
2. The handler creates a tenant and user through independent contexts.
3. A transient failure occurs during a subsequent registration operation.
4. The coordinator's transaction rolls back, including its journal reservation.
5. Reconciliation finds no committed journal record.
6. The coordinator admits another attempt, despite earlier registration effects surviving.

The second attempt may encounter the already-created user and return a duplicate-email error. Alternatively, it may produce additional partial registration state.

The journal's uniqueness guarantee does not prevent this.

Although registration's multi-context atomicity problem predates Round 8, the new architecture admits it into a retry protocol whose safety argument assumes transactional business effects.

**Required correction:** Establish an explicit execution contract for commands involving multiple transactional resources. Registration must either participate in a correctly modelled atomic transaction or implement an appropriate recoverable provisioning protocol.

At minimum, mechanically prevent commands that violate the journal's transactional boundary from being admitted to unrestricted command replay.

---

### P1 — Fresh attempt scopes do not isolate mutable ambient HTTP state

[TransactionBehavior.cs, lines 77–100](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.SharedKernel/MediatR/TransactionBehavior.cs#L77-L100) · [RegisterHandler.cs, lines 65–89](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.UseCases/Identity/Register/RegisterHandler.cs#L65-L89)

Round 8 correctly creates a new DI scope and deserializes a fresh command instance for each attempt.

However, it does not create a fresh HTTP execution environment.

`IHttpContextAccessor.HttpContext` remains shared across attempts. In particular, the registration command mutates the ambient tenant context and replaces the HTTP request service provider.

The coordinator retains the original `CommandExecutionContext`, but subsequent dependencies may resolve against a changed ambient tenant environment.

This introduces a potential inconsistency between:

- The tenant identity used by the journal.
- The tenant identity captured when a new DbContext is constructed.
- The tenant context observed by the handler.
- The original incoming request's tenant environment.

The new isolation mechanism therefore establishes fresh scoped objects, but not necessarily a fresh, consistent execution environment.

**Required correction:** Explicitly propagate an immutable execution context into each attempt. Identify and mechanically restrict mutations of ambient state that can survive failed attempts.

Add a workload in which the first attempt changes ambient state and fails, and verify that the second attempt cannot execute under an inconsistent identity.

---

### P1 — The command journal introduces an inexpensive password-verification hash

[CommandExecutionContextFactory.cs, lines 26–35](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.Infrastructure/Services/CommandExecutionContextFactory.cs#L26-L35) · [RegisterCommand.cs, lines 7–12](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.UseCases/Identity/Register/RegisterCommand.cs#L7-L12)

The command execution context factory computes a deterministic SHA-256 fingerprint of the serialized command payload:

```csharp
var payload = CommandRequestSnapshot.Serialize(request);
var fingerprint =
    Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
```

That fingerprint is persisted in the command journal.

However, `RegisterCommand` contains both the user's email address and plaintext password.

```csharp
public required string Email { get; init; }

[NotLogged]
public required string Password { get; init; }
```

`[NotLogged]` is a logging-specific attribute. It does not exclude the password from `System.Text.Json` serialization.

Consequently, a successful registration can persist a fast, unsalted hash of a predictable payload containing the user's password.

This creates an additional offline password-guessing surface for anyone obtaining the journal and knowing the associated email address. It potentially undermines the protection otherwise provided by a computationally expensive password hash.

**Required correction:** Establish a secret-aware command identity and fingerprinting contract.

Investigate keyed fingerprints using appropriately managed secrets, canonical command-specific representations, credential-bearing command exclusions and secure retention policies.

The generic command serialization mechanism must not silently create new credential-verification surfaces.

---

### P1 — The uncertain-commit cleanup path can mask the original failure

[UnitOfWork.cs, lines 360–391](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs#L360-L391)

Inside the exception handler, Round 8 introduces:

```csharp
if (_command is not null &&
    _dbContext.Database.CurrentTransaction is not null)
{
    // ...
    record.State = CommandExecutionState.Uncertain;
    record.ResultJson = string.Empty;
    record.CommittedAtUtc = null;

    await _dbContext.SaveChangesAsync(CancellationToken.None);
}
```

This is problematic for two reasons.

First, it attempts another database write through the same context whose transaction outcome is uncertain. The existence of `CurrentTransaction` is not proof that the underlying transaction remains usable.

Second, this operation can throw before the original exception is rethrown.

The new failure can consequently replace the original exception, changing its provenance and potentially its retry eligibility.

This regresses an important guarantee established during earlier rounds: secondary cleanup failures must not replace the primary outcome.

There is also a conceptual concern. The durable committed journal record is intended to represent database reality. Application uncertainty should not require clearing the original durable success payload.

**Required correction:** Separate durable command evidence from observations of uncertainty. Do not attempt unprotected journal mutations through a potentially compromised transaction.

Introduce a workload in which the commit operation faults, rollback fails, and the subsequent journal operation also fails. Establish that the original failure provenance survives.

---

### P1 — The journal's identity contract is not established for unsuccessful commands

[UnitOfWork.cs, lines 262–317](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs#L262-L317) · [CommandRetryCoordinator.cs, lines 41–68](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.Infrastructure/Data/CommandRetryCoordinator.cs#L41-L68)

The journal reservation is committed only when the handler returns a successful Result.

An unsuccessful Result causes the transaction to roll back, including the command identity reservation.

Consider two submissions:

| Submission | Command identity | Payload | Outcome |
|---|---|---|---|
| First | K | Payload A | Validation failure; journal rolls back |
| Second | K | Payload B | No existing journal identity; admitted |

The implementation does not establish that an admitted command identity remains bound to its original payload across unsuccessful executions.

This is not inherently an invalid idempotency policy. Some systems intentionally persist only successful outcomes.

However, it is weaker than the stated `CommandIdentityIntegrity` contract that a logical command identity cannot authorize an incompatible payload.

**Required correction:** Precisely define whether identity binding begins at admission or successful commit.

Model and test the selected semantics, including unsuccessful execution, cancellation, retry exhaustion and subsequent submission.

Do not claim persistent identity integrity across states in which the implementation retains no identity evidence.

---

### P1 — RetryProtocol and CommandJournal still do not establish the required composed semantics

[RetryProtocol.tla, lines 338–434](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/formal/RetryProtocol.tla#L338-L434) · [CommandJournal.tla, lines 58–119](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/formal/CommandJournal.tla#L58-L119)

The new `CommandJournal.tla` is a useful addition. It introduces multiple commands, tenants, principals and request identities.

However, many of the Round 7 model weaknesses remain.

For example, journal reservation and commit are represented by a single action:

```tla
ReserveAndCommit(commandId, tenantId, principalId, payload)
```

That action directly updates both the journal and business effects.

It does not represent the production lifecycle of:

- Reserving an identity within an uncommitted transaction.
- Executing a handler.
- Holding an in-flight reservation.
- Competing for that reservation.
- Committing or rolling back.
- Losing acknowledgement.
- Recovering an existing outcome.

The model assumes atomicity through the structure of the action. That can be a useful abstraction, but the production mechanism providing that atomicity must independently be established.

The replay action is also problematic:

```tla
ReplayCommitted(commandId, tenantId, principalId, payload) ==
    ...
    /\ UNCHANGED <<admitted, journal, effects,
                   observations, effectCommits>>
```

It does not record an actual returned Result, a completed replay request or a client observation. It is a stuttering action.

Consequently, it cannot meaningfully establish that a replay returns the correct original payload.

Several properties in `RetryProtocol.tla` also remain essentially unchanged from Round 7:

| Property | Remaining weakness |
|---|---|
| `ResultReplayConsistency` | Still checks effect count rather than returned Result content |
| `RetryIsolation` | Still checks an abstract variable reset to zero |
| `AttemptIdentityUniqueness` | Still derives uniqueness from counter cardinality |
| `CommandIdentityIntegrity` | Still checks `~payloadMismatch` |
| `TenantIsolation` | Still checks `crossTenantEffect = 0` |
| `ConditionalProgress` | Still equates progress with retry reachability rather than terminal settlement |

The independent journal model mitigates some of these weaknesses, but does not establish a refinement or composition relationship with the retry model.

Furthermore, the positive [Retry.cfg](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/formal/Retry.cfg) now applies `WitnessStateBound`, which limits admitted requests, logical commands and durable journal records to one each.

**Required correction:** Establish a coherent model of interacting requests, attempts, reservations, actual durable effects, independently represented outcomes and reconciliation.

The central concurrency and retry mechanisms need to be represented together wherever their interaction is necessary to establish safety.

---

### P1 — The new retry and journal specifications have no direct implementation correspondence

[component-transaction.json, lines 142–287](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/formal/component-transaction.json#L142-L287)

This is a particularly important distinction given your original objective.

I inspected the declared TlaLink stage inventory.

Every transaction trace stage still targets `TransactionProtocol.tla`.

| Formal specification | Native model checking | Dedicated implementation traces |
|---|---|---|
| `TransactionProtocol.tla` | Yes | Yes |
| `RequestPipeline.tla` | Yes | Yes |
| `TransactionAudit.tla` | Yes | Yes |
| `RetryProtocol.tla` | Yes | No |
| `CommandJournal.tla` | Yes | No |

The new coordinator is included in transaction instrumentation, and the functional tests exercise journal behavior. Both are useful.

However, they do not establish direct implementation correspondence with the formal specifications responsible for the new logical-command guarantees.

For example, there is no dedicated trace validating that a concurrent competing request follows the journal model's identity, reservation and recovery contract.

**Required correction:** Bind the production retry coordinator and journal operations to the relevant retry and journal specifications.

Alternatively, establish a mechanically justified refinement mapping into a composed specification that carries those guarantees.

The current assurance chain remains incomplete:

- Retry and journal models: bounded model-checking evidence.
- Production retry implementation: coordinator, journal and functional tests.
- Direct semantic correspondence between them: not established for the new specifications.

This is not merely a question of pending human acceptance. It is a missing mechanical verification layer.

---

### P1 — Transaction creation and handler execution bindings have moved to premature observations

[TransactionProtocol.tla, lines 408–441](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/formal/TransactionProtocol.tla#L408-L441) · [CommandRetryCoordinator.cs, lines 66–73](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.Infrastructure/Data/CommandRetryCoordinator.cs#L66-L73)

The `TransactionCreated` binding now observes invocation of:

```csharp
unitOfWork.ReserveCommand(command, attemptId);
```

But `ReserveCommand` merely assigns command metadata to fields in the UnitOfWork. It does not create a database transaction.

Similarly, `HandlerRunning` is bound to:

```csharp
_logger.LogDebug(
    "Logical command transaction started for {CommandId} on attempt {Attempt}",
    command.CommandId,
    attempt);
```

This executes before calling `ExecuteInTransactionAsync`.

At this point:

- No transaction has necessarily been created.
- The durable journal reservation has not been flushed.
- The handler has not started.
- Transaction creation could still fail.

The model is therefore receiving observations of events before those events actually occur.

This is exactly the category of correspondence problem that earlier rounds attempted to eliminate.

**Required correction:** Bind transaction creation to an actual successfully acquired transaction, and handler execution to the actual handler execution boundary.

Do not move semantic observations to convenient coordinator statements merely because those statements are easier for TlaLink to instrument.

---

### P1 — Domain events and irreversible external effects remain an unenforced assumption

[AppDbContext.cs, lines 43–60](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.Infrastructure/Data/AppDbContext.cs#L43-L60)

The existing behavior remains:

```csharp
await _dispatcher.DispatchAndClearEvents(entitiesWithEvents);
```

This executes during `SaveChangesAsync`, inside the still-uncommitted transaction.

The durable journal protects effects participating in the database transaction. It does not protect arbitrary external effects emitted before commit.

Round 8 does not implement an outbox or a mechanical restriction establishing that all retriable commands are free of irreversible external effects.

The agent's report acknowledges this limitation.

**Required correction:** Establish the supported effect boundary mechanically.

An outbox is one possible solution. A deliberately restricted transactional command contract, with appropriately enforced restrictions, may also be sufficient.

Registration already demonstrates why leaving this as an assumption is inadequate.

---

### P2 — Direct UnitOfWork consumers still retain the old retry mechanism

[UnitOfWork.cs, lines 139–167](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs#L139-L167)

The new execution strategy is selected conditionally:

```csharp
IExecutionStrategy strategy = _command is null
    ? _dbContext.Database.CreateExecutionStrategy()
    : new CommandAttemptExecutionStrategy(_dbContext);
```

For journaled commands, the coordinator correctly owns retry admission.

For unjournaled direct callers, the original provider execution strategy remains active.

The production DbContext registrations still use `UseResilientSqlServer`.

Consequently, a direct UnitOfWork caller can retain the original whole-delegate replay hazard that motivated Round 8.

This is an exposed architectural path, even if no current production caller exercises it unsafely.

**Required correction:** Inventory direct consumers and explicitly qualify their retry contract.

An unjournaled execution path must not inherit unsafe logical-operation replay merely because its database provider supports retries.

---

### P2 — The new analyzer does not enforce its advertised verification-integrity contract

[ProductionServiceContainerAnalyzer.cs, lines 37–68](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/analyzers/Server.Analyzers/MediatR/ProductionServiceContainerAnalyzer.cs#L37-L68)

The new analyzer declares that verification workloads must use production service composition rather than independently constructed containers.

However, the analyzer explicitly excludes files in:

```text
/tests/
/Test/
/formal/
```

Those are precisely the locations containing verification workloads.

It also excludes DevOnly namespaces.

Additionally, it detects `new ServiceCollection()` syntax rather than establishing the presence of the required production coordinator registrations.

The report describes the analyzer as evidence that production registration is checked. Its actual implementation does not establish that claim.

**Required correction:** Align the analyzer's actual enforcement scope with its stated contract. Establish analyzer regression cases demonstrating that a relevant verification workload using an unsafe alternate composition is rejected.

Do not classify the existence of an analyzer as mechanical enforcement of behavior that the analyzer does not inspect.

---

### P2 — Payload snapshot and outcome serialization are not yet general framework contracts

[CommandRequestSnapshot.cs, lines 7–19](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.SharedKernel/Persistence/CommandRequestSnapshot.cs#L7-L19) · [CommandResultSerializer.cs, lines 8–19](https://github.com/james-s-tayler/realworld-vibe-coded/blob/eb8783e9/App/Server/src/Server.Infrastructure/Data/CommandResultSerializer.cs#L8-L19)

The new architecture serializes and deserializes every admitted command, and serializes successful Results for durable recovery.

Both serializers use:

```csharp
ReferenceHandler = ReferenceHandler.IgnoreCycles
```

Ignoring cycles can change the represented object graph. Generic serialization also does not inherently preserve every supported command or Result's semantics across process restarts and application upgrades.

The agent acknowledges incomplete generic serialization coverage.

Nevertheless, the new behavior applies to the general `ICommand<T>` contract.

**Required correction:** Establish a mechanically enforceable supported command and outcome representation.

Qualify all existing production command types, including credential-bearing commands and Results with complex payloads.

Establish explicit behavior for unsupported types, serialization failure, schema evolution and durable outcome recovery across application versions.

## 4. Execution structure and independent engineering responsibilities

The previous rounds demonstrate that the same agent can produce a plausible implementation, a plausible formal specification and a plausible verification report while overlooking inconsistencies between them.

Round 9 must address this methodological problem.

Use the established software factory and adversarial engineering capabilities to separate the following responsibilities wherever supported by the available harness:

| Responsibility | Primary objective |
|---|---|
| Contract and architecture engineering | Establish the intended semantics and required production mechanisms |
| Formal specification engineering | Construct sound, independently falsifiable specifications |
| Production implementation engineering | Implement the accepted contracts |
| Correspondence engineering | Bind real implementation observations to formal transitions |
| Independent adversarial review | Challenge the contracts, specifications, implementation and evidence |
| Review skill engineering | Improve reusable review methodology |
| Independent evaluation | Measure whether the skill changes improve defect detection |

Use independent reviewer agents with fresh contexts.

The reviewer must inspect actual source, specifications, traces and executable evidence rather than relying on the implementation agent's summary.

Where multiple model families or harnesses are available, use them where appropriate to reduce correlated blind spots.

Do not allow the implementation agent's self-review to be the sole acceptance mechanism.

Before substantial implementation, obtain independent review of the proposed contract and model.

Before treating correspondence as established, obtain independent review of the actual observation boundaries.

Record substantive findings, corrective actions and closure evidence.

## 5. Establish the actual baseline

Read the existing Round 8 report, obligations ledger, correspondence material, production implementation and formal stage inventory.

Reconcile:

- The actual current HEAD.
- The actual production retry configuration.
- The reported server test inventory.
- The reported formal verification stage inventory.
- The current implementation correspondence coverage.
- The independent trace audit findings.
- The current development and strict acceptance states.
- Outstanding architectural and implementation obligations.
- Previous assumptions invalidated by production retry activation.

The Round 8 report contains an appended independent trace audit describing unresolved TL511 failures, while other sections describe subsequent passing aggregate verification.

Establish which evidence belongs to which revision and configuration.

Do not assume that contradictory-looking reports are equivalent, and do not assume that an earlier failure remains unresolved merely because it appears later in a document.

Where required, rerun focused verification against the current revision and preserve a coherent evidence set containing the exact source and configuration identities.

## 6. Milestone A — Establish the transactional boundary

### 6.1 Inventory actual production command effects

Inspect every existing production command handler admitted to the retry coordinator.

For each significant mutation, establish:

- Which concrete dependency performs it.
- Which DbContext or external resource owns it.
- Which physical database connection is used.
- Which transaction owns the mutation.
- Whether it participates in the coordinator's transaction.
- Whether rollback can undo it.
- Whether it can survive a failed attempt.
- Whether repeating it is semantically safe.
- Whether the journal records sufficient evidence to recover its outcome.

Follow actual dependency resolution and execution paths, including indirect mutations through repositories, Identity services, domain event handlers, nested MediatR requests and ambient service providers.

Do not infer transaction participation merely from a method being called inside a UnitOfWork delegate.

Produce an execution-boundary inventory similar to:

| Command | Resource | Actual transaction owner | Journal atomicity | Replay safety | Enforcement |
|---|---|---|---|---|---|

The inventory must be derived from actual production code.

### 6.2 Establish explicit execution contracts

The framework must distinguish commands whose effects are guaranteed to participate in one journaled transaction from operations requiring a different execution protocol.

Evaluate appropriate mechanisms for expressing and enforcing these contracts.

Possible categories include:

- Single-resource transactional commands.
- Multi-resource provisioning workflows.
- Commands producing transactional outbox records.
- Commands involving non-transactional external effects.
- Explicit single-attempt operations.
- Independently recoverable workflow steps.

These are semantic categories, not a mandatory class hierarchy.

Prefer an architecture that fails closed when the framework cannot establish the required retry-safety prerequisites.

A marker interface or annotation is not sufficient by itself unless the associated behavioral restrictions are mechanically enforced.

A newly introduced command must not receive an unsafe replay policy simply because it implements `ICommand<T>`.

### 6.3 Correct registration

Investigate the complete registration lifecycle, including:

- Tenant existence and creation.
- Tenant-store persistence.
- Tenant context establishment.
- HTTP request scope replacement.
- ASP.NET Identity user creation.
- Role creation.
- Role assignment.
- Tenant claim persistence.
- Author creation.
- Successful registration settlement.
- Failure and cancellation at every significant boundary.

The current registration operation spans independently resolved contexts and mutates ambient request state.

Establish the desired registration contract.

If all required mutations can genuinely participate in a supported atomic transaction, implement and verify that architecture.

If the supported deployment permits separate databases or independent transactional resources, do not manufacture a single-transaction guarantee.

Instead, implement an appropriate recoverable provisioning protocol or another justified mechanism that preserves the intended business invariants.

Investigate such mechanisms as durable workflow state, idempotent provisioning steps, compensation and explicit incomplete-provisioning states.

Do not assume compensation always succeeds.

Do not classify partial provisioning as successful registration.

The operator authorizes the changes necessary to make registration correct.

Do not simply exclude registration from retries and declare its transactional correctness established. Exclusion can prevent unsafe replay, but partial registration semantics must still be understood and represented honestly.

### 6.4 Mandatory registration counterexamples

Construct executable fault-injection workloads against actual production registration.

Inject failures after significant durable steps, including:

1. Tenant creation.
2. User creation.
3. Partial role provisioning.
4. Role assignment.
5. Tenant claim persistence.
6. Author creation.
7. Final outcome persistence.

Include cancellation, deterministic failure and transient failure where relevant.

Independently inspect the affected SQL Server resources.

Establish whether:

- Partial registration state survives.
- Recovery resumes safely.
- Another attempt duplicates resources.
- A previously successful step is incorrectly repeated.
- Registration is incorrectly reported as failed or successful.
- The logical command identity remains consistent.
- Tenant ownership remains correct.

Retain meaningful counterexamples as permanent regression workloads.

### 6.5 External effects and domain events

Complete the outstanding Round 8 work on external-effect restrictions.

Inspect domain event dispatch and every relevant irreversible-effect mechanism used by retriable commands.

Where effects must occur outside the database transaction, implement an appropriately modelled mechanism such as a transactional outbox.

Where those effects are prohibited inside the supported retry contract, enforce the prohibition.

The enforcement mechanism must be capable of detecting a newly introduced command that violates the supported boundary.

Do not claim that generic static analysis proves the absence of arbitrary external effects if it only checks a known subset of APIs.

Explicitly define the capability boundary being enforced.

Preserve the distinction between durable outbox persistence, publication, redelivery and consumer-side effect execution.

## 7. Milestone B — Correct the new production defects

### 7.1 Immutable attempt environment

Establish a clear distinction between fresh dependency scope and fresh execution environment.

Investigate all ambient state relevant to command execution, including:

- `HttpContext`.
- `HttpContext.RequestServices`.
- Tenant context.
- Authenticated principal.
- Request culture.
- Request metadata.
- AsyncLocal state.
- Correlation identity.
- Feature flag context.
- Singleton and static state.
- Mutable shared dependencies.

Create an explicit attempt execution context whose relevant identity and authorization inputs are immutable or otherwise appropriately controlled.

Ensure that the tenant identity used for journal lookup is consistent with the tenant identity used for business persistence and authorization.

Prevent failed attempts from leaving mutations that silently change the execution environment of subsequent attempts.

Introduce a negative control in which a failed attempt modifies ambient tenant or request state.

The corrected mechanism must either reject the prohibited mutation or establish that the next attempt executes under the intended original context.

Investigate nested command behavior as well. A nested MediatR send must not accidentally open an independent journaled transaction or reuse an outer command identity in violation of the intended contract.

### 7.2 Secret-aware identity and persistence

Investigate all existing command payloads and Result payloads for credentials, tokens, personally identifying information and other sensitive material.

Treat serialization, hashing, fingerprinting, audit persistence and logging as separate data flows.

Do not assume that a logging-specific attribute controls other serialization mechanisms.

Eliminate the fast password-derived fingerprint identified in the review.

Establish an appropriate strategy for:

- Credential-bearing commands.
- Secret-aware canonical identity representations.
- Keyed fingerprints where justified.
- Fingerprint key management and rotation.
- Persisted outcome confidentiality.
- Authorization of outcome recovery.
- Journal retention and deletion.
- Existing persisted vulnerable records, if any.

Do not simply omit credentials from identity checking if doing so permits semantically incompatible requests to be treated as the same command.

Where a supported command cannot safely participate in the generic journal representation, give it an appropriately enforced alternative contract.

Use synthetic credentials in verification workloads. Do not log or persist real credentials as part of testing.

### 7.3 Preserve primary failure provenance

Remove or correct the unsafe journal mutation performed through the uncertain transaction in `UnitOfWork`.

Establish separate representations for:

- Actual durable journal state.
- The application's knowledge of commit outcome.
- Audit observations of uncertainty.
- Subsequent reconciliation evidence.

A successful durable journal record must not be overwritten merely because acknowledgement was lost.

A secondary failure in cleanup, audit persistence or reconciliation must not silently replace the original failure or alter retry eligibility.

Introduce meaningful compound-failure workloads involving commit failure, rollback failure, disposal failure and journal-operation failure.

Verify the primary outcome, exception provenance, retry behavior, audit classification and independently observed durable database state.

Ensure that cleanup and reconciliation have explicit bounds and do not accidentally inherit inappropriate cancellation behavior.

### 7.4 Identity lifetime

Define exactly when logical command identity becomes bound to its operation and payload.

Investigate the competing semantics:

- Binding at initial admission.
- Binding at durable reservation.
- Binding only upon successful completion.
- A separate identity reservation lifecycle.

Choose the semantics that satisfy the intended framework contract.

Model and test:

- Successful completion.
- Deterministic application rejection.
- Validation failure.
- Cancellation before and after admission.
- Failed attempts.
- Retry-budget exhaustion.
- Process interruption.
- Unresolved commit.
- Later resubmission.
- Incompatible payload reuse.
- Concurrent competing submissions.

If identity persists independently of business completion, represent its persistence and recovery lifecycle explicitly.

If identity is intentionally reusable after certain failures, specify that limitation and ensure the formal contract does not claim otherwise.

Investigate identity retention and the consequences of removing old journal records.

### 7.5 Unjournaled execution

Inventory all direct UnitOfWork consumers and every relevant execution strategy configuration.

Establish what may be retried at each boundary.

Remove the possibility that an unjournaled logical operation blindly inherits whole-delegate replay from the provider strategy.

Preserve useful provider-level transient recovery where it is independently safe.

Distinguish retry of an individual read-only operation from replay of an entire business mutation.

Introduce a regression workload exercising the direct UnitOfWork path with a commit acknowledgement fault.

### 7.6 Serialization contract

Establish an explicit supported representation for command snapshots and durable Results.

Qualify every current production command type and relevant Result payload.

Investigate:

- Reference cycles.
- Mutable object graphs.
- Polymorphism.
- Custom converters.
- Collection semantics.
- Date and numeric representations.
- Canonical fingerprint construction.
- Unsupported types.
- Serialization failure before commit.
- Recovery failure after commit.
- Application version changes.
- Durable format compatibility.

Do not silently transform command semantics through `ReferenceHandler.IgnoreCycles`.

Prefer fail-closed behavior for unsupported representations.

The original admitted command, its fingerprinted representation and its attempt snapshot must describe the same intended operation.

The recovered Result must satisfy the declared durable outcome contract.

## 8. Milestone C — Complete the formal semantics

The current independent `RetryProtocol.tla` and `CommandJournal.tla` models are not sufficient to establish the interaction guarantees required by the production implementation.

Correct the underlying semantic weaknesses rather than adding more isolated models with overlapping but unconnected claims.

### 8.1 Establish an authoritative logical command model

Represent, at a minimum:

- Multiple logical commands.
- Multiple independent requests.
- Multiple execution attempts.
- Multiple tenants and principals.
- Command identity and payload.
- Per-request execution state.
- Per-attempt execution state.
- In-flight transactions.
- Uncommitted journal reservations.
- Competing reservations.
- Durable journal records.
- Actual committed business effects.
- Independently represented durable Results.
- Application observations.
- Client observations.
- Retry and reconciliation budgets.
- Cancellation.
- Relevant failure and recovery actions.

The state representation must be capable of expressing the counterexamples the model is intended to reject.

Do not encode the absence of a defect as a substitute for representing the system.

### 8.2 Represent actual reservation concurrency

The production implementation flushes a journal reservation before invoking the handler, while the reservation remains part of an uncommitted transaction.

Represent the relevant semantics of that mechanism.

At minimum, distinguish:

1. A request whose identity is not yet reserved.
2. An attempt holding an uncommitted reservation.
3. A competing request.
4. A committed reservation with a durable outcome.
5. A rolled-back reservation.
6. An uncertain outcome.
7. A request recovering an already committed Result.

Model the relevant SQL Server uniqueness and transaction visibility guarantees.

The model must be able to represent the dangerous interleaving in which an independent read does not yet observe a committed record while an earlier transaction may still commit.

Establish why the next reservation attempt cannot produce a duplicate logical effect.

Do not use a one-request state constraint as evidence of concurrent deduplication.

### 8.3 Separate durable outcome from replay observation

Replace stuttering replay actions with actual request-settlement semantics.

A replay action should establish which request completed, what outcome it observed and which durable record justified that outcome.

Independently represent Result values.

A property named `ResultReplayConsistency` must compare the returned Result with the relevant durable original outcome, not merely check the number of committed effects.

Include a meaningful defect world returning a different Result without changing the durable business-effect count.

### 8.4 Meaningful identity and tenant properties

Represent actual identity relationships rather than defect flags.

For example, a command identity integrity property should relate the identity binding, admitted request and executed payload.

A tenant isolation property should relate the acting tenant, accessed journal record, mutated business state and returned outcome.

The model must contain actual competing tenants, requests and payloads.

A mutation that removes tenant or payload checking should permit an incorrect relationship to arise through otherwise plausible system actions.

Do not establish the property merely by disabling an action named `CrossTenantReplay` or `PayloadMismatch`.

### 8.5 Genuine progress

Correct the existing `ConditionalProgress` property.

Logical command progress is not equivalent to eventual retry.

A command can succeed without retrying, fail deterministically, be cancelled, recover a previous outcome or legitimately terminate with unresolved uncertainty.

Specify conditional progress over the actual terminal states of each relevant request or logical operation.

Identify precise fairness and availability assumptions.

Investigate whether state constraints used to reduce TLC exploration invalidate the intended temporal claim.

Do not silently prune behaviors required to establish progress or concurrency properties.

### 8.6 Formal composition

Establish the relationship between:

- `TransactionProtocol.tla`
- `RetryProtocol.tla`
- `CommandJournal.tla`
- `RequestPipeline.tla`
- `TransactionAudit.tla`
- Any new multi-resource provisioning or external-effect specification.

A coherent solution may use a composed model, shared modules, refinement mappings or explicitly discharged assume-guarantee contracts.

The choice should be based on the required semantics, model-checking tractability and actual verification capabilities.

Do not merely add documentation stating that independently checked models correspond to one another.

Where an abstraction treats several production steps as one atomic action, establish the refinement obligations that justify that abstraction.

Preserve independent state variables wherever collapsing them would conceal a relevant failure mode.

### 8.7 Revisit the significant property inventory

Re-establish meaningful predicates for:

- `AtMostOnceLogicalCommit`
- `AtomicCommandOutcome`
- `ResultReplayConsistency`
- `RetryIsolation`
- `AttemptIdentityUniqueness`
- `CommandIdentityIntegrity`
- `TenantIsolation`
- `ConcurrentDeduplication`
- `AmbiguousCommitSafety`
- `NoFalseSuccess`
- `NoFalseFailure`
- `RetryEligibility`
- `RetryBudgetSafety`
- `CancellationStopsRetry`
- `AuditAttemptIsolation`
- `PrimaryOutcomePreservation`
- `ExternalEffectSafety`
- `ConditionalProgress`

Add transactional participation and ambient-context integrity properties where necessary.

For each property, identify the independent behavior it constrains and the actual mechanism establishing it in production.

Structural guarantees are acceptable where appropriate, but their construction and implementation correspondence must be justified.

Do not misrepresent a property that is true by construction as an independently established semantic guarantee.

## 9. Milestone D — Establish direct production correspondence

This milestone is mandatory.

The Round 8 implementation added real retry and journal mechanisms, but the formal stage inventory did not add direct correspondence for the specifications responsible for their guarantees.

Do not repeat this failure.

### 9.1 Correspondence architecture

Establish actual TlaLink correspondence for the production retry and journal semantics.

Use either:

- Direct correspondence stages targeting the relevant retry and journal specifications; or
- Correspondence to a composed specification with mechanically justified mappings to the relevant guarantees.

The formal guarantees must be connected to real execution behavior.

Simply including `CommandRetryCoordinator.cs` and `CommandExecutionJournal.cs` in a compilation or fingerprint inventory does not establish semantic correspondence.

### 9.2 Correct premature observations

Restore sound observation boundaries for transaction creation and handler execution.

The following are not evidence that a transaction was successfully acquired:

- Calling `ReserveCommand`.
- Assigning command metadata.
- Logging that a transaction is about to start.
- Entering an orchestration method.

Likewise, logging a handler execution intention does not establish that the handler started.

Bind observations to actual semantic events.

Introduce workloads in which transaction acquisition or journal reservation fails before the handler starts.

The traces must not claim that the handler executed.

Review every relevant existing binding for similar premature or overstrong interpretations.

### 9.3 Required correspondence workloads

At minimum, establish direct semantic correspondence for the following scenarios where supported by the final contract:

| Workload | Required semantic evidence |
|---|---|
| First-attempt successful command | Reservation, handler execution, atomic durable completion |
| Transient pre-commit failure | Attempt failure, rollback and safe subsequent admission |
| Successful retry | Fresh attempt identity and isolated execution state |
| Retry exhaustion | Bounded terminal request outcome |
| Deterministic failure | No prohibited subsequent attempt |
| Commit acknowledgement lost | Actual durable commit with initially uncertain application knowledge |
| Recovery of committed outcome | Correct durable Result returned without handler replay |
| Commit did not land | Safe recovery or retry under the selected contract |
| Reconciliation unavailable | Honest uncertainty without unsafe replay |
| Concurrent duplicate requests | Competing reservation semantics and one committed logical effect |
| Incompatible payload reuse | Rejection consistent with identity lifetime |
| Principal or tenant mismatch | No unauthorized outcome recovery or mutation |
| Ambient context mutation | No execution under inconsistent identity |
| Disposal failure | No false successful-resource-release observation |
| Multi-resource registration | Correspondence to the selected provisioning or atomicity contract |
| External-effect boundary | Correspondence to the selected restriction or durable delivery protocol |

Use actual production service registration and execution mechanisms.

Allow test-specific fault injection and environmental controls, but do not replace the behavior being qualified with a safer test-only implementation.

### 9.4 Observation provenance

For every significant correspondence binding, record:

- The actual production event.
- The exact capture point.
- The model transition.
- What the observation establishes.
- What the observation does not establish.
- Which hidden transitions remain admissible.
- Which independent observations constrain those transitions.
- What mutation would expose an unsound binding.

Review the actual TlaLink trace matching semantics.

Do not treat prefix conformance as proof of complete execution correspondence.

Establish appropriate terminal observations for all required complete-execution claims.

### 9.5 Tooling limitations

If TlaLink cannot currently express an essential correspondence boundary, establish the precise technical limitation.

Investigate, in order:

1. A sound existing observation mechanism.
2. A production refactoring that naturally exposes the required semantic event.
3. A justified improvement to TlaLink or its integration.
4. A complementary verification mechanism that establishes the otherwise missing claim.

Do not repeatedly move capture points or weaken model guards merely to eliminate TL511.

When a trace mismatch occurs, isolate the first inconsistent transition, preserve the actual trace and model identities, and inspect the generated trace-checking specification.

Use focused experiments before rerunning the entire aggregate.

A passing correspondence result obtained by changing the model to permit an execution that violates its intended semantics is not a successful repair.

## 10. Adversarial controls and anti-vacuity

Retain all meaningful existing positive and negative controls.

Extend them to the Round 9 semantics.

### 10.1 Formal defect worlds

Introduce meaningful defect mechanisms covering:

| Defect | Intended detection |
|---|---|
| Execute business mutation outside the journal transaction | Transactional participation violation |
| Persist journal success independently of business completion | Atomicity violation |
| Remove in-flight reservation protection | Concurrent duplicate execution |
| Interpret missing journal record as definitive prior rollback | Unsafe reconciliation |
| Replay a Result different from the durable original | Result replay inconsistency |
| Reuse incompatible payload after identity binding | Command identity violation |
| Resolve a business context for a different tenant | Tenant integrity violation |
| Reuse mutable ambient attempt state | Attempt isolation violation |
| Allow an irreversible external effect before rollback | External-effect safety violation |
| Replace primary failure with a recovery-operation failure | Outcome preservation violation |
| Report transaction creation before acquisition | Correspondence violation |
| Report handler execution before invocation | Correspondence violation |
| Disable settlement while leaving retry reachable | Progress violation |

Do not implement these controls solely by assigning a boolean that directly negates the intended invariant.

Represent the defective mechanism and allow the incorrect behavior to emerge from it.

### 10.2 Existential witnesses

Establish independently checked reachability of the significant corrected paths.

In particular:

- Competing requests for the same command identity.
- Simultaneously relevant independent tenants.
- An in-flight reservation.
- A prior commit that is not initially acknowledged.
- Recovery of an existing Result by a distinct request.
- Safe admission after a previous attempt did not commit.
- Rejection of incompatible identity reuse.
- Terminal settlement without retry.
- Terminal settlement after retry.
- Unresolved but honestly classified outcomes.
- Relevant multi-resource provisioning recovery.

Provide targeted anti-vacuity controls that disable the relevant mechanism rather than disabling the entire protocol indiscriminately.

### 10.3 Implementation mutations

Create plausible, compiling production mutations that violate the intended semantics.

Prioritize removal or weakening of actual safeguards.

Establish that the appropriate verification mechanism detects each mutation.

Distinguish:

- Compiler rejection.
- Analyzer rejection.
- Structural binding rejection.
- Ordinary test failure.
- SQL Server integration assertion.
- Formal counterexample.
- Semantic trace rejection.
- Verification gate rejection.
- Review invalidation.

Do not claim semantic correspondence coverage when a mutation was rejected only because its binding token changed.

## 11. Verification composition and enforcement integrity

Correct the analyzer finding and inspect the actual enforcement architecture.

The verification workload composition must faithfully represent the production mechanisms relevant to the claimed properties.

Investigate the new `ProductionServiceContainerAnalyzer` and its exclusions.

Establish its intended contract and enforce that contract in the relevant compilation and verification environments.

A workload that silently replaces the journal coordinator or retry strategy with a safer test implementation must be detectable.

Use actual analyzer regression cases, including files situated in the verification workload locations.

Do not prohibit all test-specific composition where legitimate isolation or fault injection is necessary. The relevant objective is to prevent substitution of the production mechanism being qualified.

Also revisit production retry activation prerequisites.

Dependency registration alone does not establish:

- Transactional participation.
- Safe serialization.
- Secret-aware identity.
- Attempt isolation.
- Correct reconciliation.
- External-effect restrictions.
- Formal correspondence.

Establish an appropriate enforcement mechanism linking the supported production capability to the actual implemented prerequisites and required verification evidence.

Keep development verification and strict human acceptance distinct.

Preserve the Git index content-identity correction and existing verification-surface protections.

## 12. Complete the review skill engineering work

Round 8 did not complete the requested shared code review skill improvements or their comparative evaluation.

This is an explicit remaining deliverable.

Inspect the actual code review skills and adversarial engineering guidance available to the local harnesses.

Update the relevant shared skill files, not merely repository documentation or the Round 9 report.

Do not create unnecessary parallel skill systems.

Extract the generalizable review techniques discovered across Rounds 7 and 8.

### 12.1 Required methodological improvements

The revised review methodology should address at least the following defect families.

#### Transaction participation analysis

Follow actual mutation execution through dependency resolution, connections and resource ownership.

Review whether every effect participates in the transaction assumed by the safety argument.

Generalize beyond EF Core to database transactions, distributed workflows, resource leases, file operations and message publication.

#### Ambient-state isolation analysis

Distinguish fresh local objects from a fresh execution environment.

Inspect shared mutable state, ambient context, static state, singleton dependencies and mutable references crossing isolation boundaries.

#### Secret-derived persistence analysis

Trace sensitive data through every representation.

Hashing, encoding, fingerprinting, serialization, caching and telemetry can introduce new security surfaces even when plaintext persistence is prohibited.

Inspect the actual data flows rather than assuming an annotation applies universally.

#### Failure-path mutation analysis

Inspect recovery and cleanup operations as independently fallible behavior.

Identify whether secondary failure can replace the original failure, corrupt durable evidence or alter subsequent policy decisions.

#### Identity lifetime analysis

Establish the complete lifecycle of identities used for deduplication, authorization, attribution and recovery.

Inspect admission, persistence, failure, cancellation, reuse, expiry and concurrent access.

#### Observation boundary analysis

Identify the exact event that establishes each claimed fact.

Distinguish intention, invocation, completion, acknowledgement and independently verified durable reality.

Detect semantic observations placed before the underlying operation actually occurs.

#### Formal composition analysis

Inspect the relationship between independently verified abstractions.

Identify shared assumptions, missing refinement obligations and unsafe interactions invisible to isolated models.

#### Analyzer and enforcement scope analysis

Inspect actual analyzer predicates, configuration, exclusions and execution environments.

Do not infer that a declared safeguard is enforced merely because an analyzer, configuration flag or policy document exists.

#### Capability activation analysis

Preserve the Round 7 lesson that enabling a capability can invalidate assumptions and activate previously dormant hazards.

#### Dangerous interaction analysis

Preserve the Round 7 lesson that independently passing features can fail when combined.

#### Anti-vacuity and property semantics analysis

Inspect whether significant behaviors are reachable, whether properties express their intended claims and whether a defect world represents meaningful incorrect behavior.

#### Verification fidelity analysis

Inspect whether qualification workloads execute the actual production mechanisms under the relevant environmental conditions.

### 12.2 Generalize rather than memorize

The revised skills should discover analogous defects in unfamiliar systems.

Do not simply add references to:

- `RegisterHandler`.
- `CommandRetryCoordinator`.
- `CommandJournal.tla`.
- Specific EF Core APIs.
- The exact variable names used by the current models.
- The historical review findings.

Extract practical review procedures, adversarial questions and evidence requirements that transfer across languages, frameworks and domains.

Investigate why the existing skills failed to expose these defects during the original review process.

Determine whether the problem was insufficient skill guidance, incorrect skill selection, insufficient context, reviewer execution, shallow evidence requirements or correlated reviewer blind spots.

Address the actual cause.

## 13. Comparative skill evaluation

Evaluate the revised review methodology using the established evaluation infrastructure.

Repository-specific tests are not a substitute for measuring code review capability.

### 13.1 Baseline

Preserve the pre-change skill version.

Evaluate its detection performance on a fixed set of review cases.

Use actual reviewer outputs.

Do not infer historical baseline performance merely from the fact that a defect survived an earlier engineering round.

### 13.2 Historical regression cases

Include representative defect classes from Rounds 7 and 8.

Where feasible, present the reviewers with actual code or model excerpts without revealing the expected finding.

Measure whether they identify the substantive failure mechanism.

### 13.3 Independent transfer cases

Establish novel cases that instantiate the same underlying defect classes in different systems.

Examples include:

- A payment workflow whose durable deduplication record does not cover an independently executed resource mutation.
- A background worker with fresh dependency scopes but stale ambient tenant state.
- An authentication system that persists a fast fingerprint derived from a credential-bearing payload.
- A cleanup operation that catches its own failure while a verification layer assumes successful completion.
- A distributed task identity that becomes reusable after a partial failure.
- An independently model-checked cache and authorization system whose composition permits unauthorized recovery.
- A deployment analyzer that excludes the directories containing the actual deployment workloads.

Freeze the holdout cases before exposing them to the skill-development agent where the available evaluation infrastructure supports this.

Evaluate genuine transfer rather than memorization.

### 13.4 Experimental controls

Where practical, hold constant:

- Reviewer model.
- Context budget.
- Tool access.
- Review instructions other than the skill under evaluation.
- Case inventory.
- Evaluation rubric.

Use repeated evaluations where stochastic variation is material.

Where the operator's two local harnesses support equivalent evaluations, exercise both.

Report differences rather than implying they are equivalent without evidence.

### 13.5 Metrics

Report:

- True findings detected.
- Significant findings missed.
- False positives.
- Severity classification quality.
- Evidence quality.
- Counterexample quality.
- Correctness of proposed remediation.
- Transfer performance.
- Review token consumption or latency where material.

A skill that produces substantially more findings by generating speculative false positives is not necessarily an improvement.

A longer skill is not necessarily an improvement.

Report actual comparative evidence.

If a particular evaluation cannot be completed, identify the blocker and leave that obligation open.

Do not substitute examples or newly added repository controls for the missing evaluation.

## 14. Independent adversarial review before closure

Perform independent review at the following checkpoints.

### Checkpoint A — Execution contract

Review transactional participation, registration semantics, ambient execution identity, secret handling and external-effect restrictions.

Challenge whether the proposed architecture admits unsupported operations.

### Checkpoint B — Formal specification

Review actual predicates, transitions, state representation, concurrency, identity lifetime, fairness and environmental assumptions.

Require meaningful counterexamples and reachability evidence.

### Checkpoint C — Production implementation

Trace actual execution and resource ownership.

Investigate all twelve findings from the independent review, including possible equivalent defects introduced by the corrections.

### Checkpoint D — Correspondence and verification soundness

Inspect whether the actual production implementation is connected to the formal properties being claimed.

Challenge observation boundaries, hidden transitions, stage inventories, negative controls, evidence identities and acceptance mechanisms.

Attempt to construct a plausible incorrect implementation that could still obtain green verification.

### Checkpoint E — Skill improvement

Independently inspect the revised shared review skills and their evaluation methodology.

Establish whether the measured improvement is credible and whether holdout leakage or overfitting invalidates the result.

Do not allow the author of a change to provide its sole independent acceptance judgment.

## 15. Preserve established guarantees

Preserve the meaningful improvements from earlier rounds, including:

- The durable journal-based retry architecture.
- Reservation before handler execution.
- Atomic durable completion for correctly participating transactional resources.
- Fresh attempt dependency scopes.
- Explicit coordinator-owned retry budgets.
- Non-idempotent acknowledgement-loss recovery evidence.
- Attempt audit identities.
- Cancellation provenance.
- Pre-cancelled command admission protection.
- Independent cleanup cancellation.
- Primary outcome preservation.
- Honest ambiguous-commit classification.
- Independent durable-state observations.
- Actual disposal success/failure observations.
- Result construction guarantees.
- Restrictive destructive database reset safeguards.
- SQL identifier safety.
- Genuine existential reachability witnesses.
- Fail-closed verification-surface discovery.
- Git index content-identity verification.
- Aggregate scenario inventory validation.
- Concurrent subprocess output draining.
- Acceptance evidence validation.
- Human correspondence authority.

The existing local-only formal verification decision remains in force.

Do not introduce formal verification into CI as an incidental consequence of Round 9.

## 16. Evidence integrity and focused verification workflow

Avoid repeating the prolonged patch-and-rerun loops documented in the Round 8 trace audit.

When a formal or correspondence stage fails:

1. Preserve the exact source revision and configuration.
2. Preserve the actual trace and generated verification specification.
3. Identify the precise failing property or first inconsistent transition.
4. Establish a causal hypothesis.
5. Run the smallest relevant experiment.
6. Confirm or reject the hypothesis.
7. Apply a justified correction.
8. Run focused verification.
9. Re-run the aggregate after the affected mechanisms are stable.

Do not repeatedly change unrelated model guards, instrumentation or runner configuration without isolating the cause.

Evidence must distinguish:

- Historical failure.
- Current failure.
- Corrected source without executed verification.
- Focused passing verification.
- Aggregate passing verification.
- Mechanical correspondence.
- Pending human acceptance.

Associate significant results with their actual source, configuration and evidence identities.

Do not represent stale artifacts as current evidence.

## 17. Obligations ledger and documentation

Update the existing machine-readable obligations ledger and formal verification documentation.

Revisit every obligation affected by the independent findings.

For each significant guarantee, record:

- The intended contract.
- Its supported execution boundary.
- The actual production mechanism.
- Applicable formal properties.
- Model assumptions.
- Reachability evidence.
- Implementation correspondence.
- Independent runtime observations.
- Negative controls.
- Enforcement mechanisms.
- Remaining limitations.
- Final disposition.

Distinguish architectural targets, bounded model results, implementation tests, structural guarantees, semantic correspondence and human acceptance.

In particular:

- Do not describe the absence of a dedicated correspondence stage as merely pending human review.
- Do not classify external-effect safety as established while it remains an unenforced assumption.
- Do not classify generic command retry safety as established based only on single-resource workloads.
- Do not describe skill improvements as completed if shared skill files and comparative evaluation remain unchanged.

Regenerate correspondence review material against the final source.

Invalidate stale review evidence.

Do not impersonate the operator or fabricate human acceptance.

## 18. Final verification sweep

Execute the applicable existing full verification inventory after the substantive corrections are complete.

Include:

- Server unit tests.
- Server integration tests.
- Server functional tests.
- Client tests.
- Postman tests.
- End-to-end tests.
- Database migration verification.
- NUKE tests.
- Formal positive configurations.
- Formal negative controls.
- Existential reachability witnesses.
- Retry and journal correspondence workloads.
- Transactional participation and registration workloads.
- Implementation mutations.
- Analyzer regression tests.
- Verification integrity controls.
- Comparative review skill evaluations.

Record actual counts and dispositions.

Reconcile the reported baseline of 465 server tests against the current implementation rather than treating that number as a fixed acceptance threshold.

Do not silently omit failing or expensive stages.

An unexecuted stage is not passing evidence.

Human acceptance may remain pending, but all mechanical correspondence required by this round must be established.

## 19. Required final report

*Written retrospectively from the session trace (session `a76492e4-631b-4ffd-93d9-a82375d2d678`, 2026-12-24 13:05–22:39 JST), its subagent review (`8b5519b2-596a-463f-a0e3-39d4d5f09c03`), commits `bcf3d881` and `25c4fc54`, and the generated acceptance files under `evidence/tlaplus-dev/`. The executing agent claimed completion in chat at 19:09:27 but never wrote this section; it is filled in here so the report exists on disk.*

*Scope honesty: the goal actually executed was narrower than §§6–13 of this prompt — "all the `.tla` files pass model checking, and all of them pass trace conformance, and each invariant in the model has been tested with negative controls to prove it is useful", with a fail-closed pre-commit coverage gate and no `--no-verify`. The production-boundary, registration and shared-skill work of §§6–13 was not separately closed by this round and is reported as such below, not smoothed over.*

### 19.1 Independent findings disposition

| Finding | Severity | Reproduced | Root cause | Correction | Formal evidence | Implementation evidence | Adversarial control | Final disposition |
|---|---|---|---|---|---|---|---|---|
| Unparenthesized `IF`/`=>` assignments swallow following `/\` conjuncts | High | Yes — `x' = IF TRUE THEN 1 ELSE 2 /\ x' = 3` reaches `x = 1`; `DurableCommitObserved` effectively disabled, TL511 in `transaction-trace-commit-failure` and `transaction-trace-commit-ack-lost` | In TLA+, `IF…THEN…ELSE` and `=>` bind looser than `/\` | Parenthesized every such RHS across all six model modules | Positive TLC passes after fix; focused TL511 stages pass | — | Per-invariant negative controls re-run | Corrected; class fixed uniformly, not just at the two failing sites |
| `EffectJournalCorrespondence` never first-violated | High | Yes — every cfg ordered another invariant first; second direction unreachable alone (`ReserveAndCommit` adds journal and effect atomically) | No journal-only action; invariant's first direction duplicated `NoEffectWithoutReservation` | Single-invariant control `CommandJournalControlEffectCorrespondence.cfg` | Rejected as expected in `requirements.json` | — | Dedicated single-invariant control | Corrected |
| `RetryProtocol.RetryIsolation` name-covered only by TransactionProtocol | Medium | Yes — all Running-entry actions reset `attemptEffect' = 0`, so no Retry cfg made it first | Forced by action structure, not mutant-killed | `RetryControlRetryIsolation.cfg` with a genuine mechanism knob | Rejected as expected | — | Dedicated control | Corrected |
| `TypeOK` never first in any rejected requirement | Medium | Yes — always first in cfg order; controls preserved it | Controls preserved `TypeOK` by construction | Dedicated `TypeOK` controls per module (`RetryControlTypeOK`, `SmokeControlTypeOK`, `TransactionControlTypeOK`) | Rejected as expected | — | Dedicated controls | Corrected |
| `RetryProtocol` and `CommandJournal` had no trace-conformance stages | High | Yes — only TransactionProtocol (9 stages) had trace stages; Smoke was model-only | Trace stages existed only for one model | New `ConduitRetry`, `ConduitJournal`, `ConduitSmoke` trace targets (`RetryTrace.cfg`, `CommandJournalTrace.cfg`, `formal/TransactionTrace.cs`) | 13 trace-conformance stages, all matching declared expectations | `ValidateModelCoverage()` gate in `Task/Runner/Nuke/TlaPlusVerification.cs` | Fail-closed pre-commit hook: any source `.tla` lacking both a `tlc` stage and a `trace` stage fails the hook | Corrected |
| Remaining unparenthesized IFs after first pass | Medium | Yes — subagent found 7 sites (TransactionProtocol, RequestPipeline, TransactionAudit, Smoke) | First fix pass was not uniform | Parenthesized all remaining sites | Positive TLC passes | — | Subagent re-verification | Corrected |

### 19.2 Transactional boundary inventory

Not separately established by this round. The round's work was formal-semantics and trace-conformance work on the existing journal/transaction architecture (§§6–7 of the prompt — registration counterexamples, attempt environment, secret-aware identity, failure provenance — were not re-derived here). What the round did establish: every source `.tla` model (six models plus shared `ResultVocab`) is both model-checked and trace-conformance-checked, and the pre-commit hook now fails closed if any model lacks either. Multi-resource and external-effect assumptions remain as recorded in Round 8's §27.4/27.5; they are not re-claimed here.

### 19.3 Registration correctness

Not separately re-established by this round. No registration-specific fault-injection workloads were added in `bcf3d881`/`25c4fc54`; the Round 8 registration evidence stands as-is, with the Round 9 caveat that its formal counterparts now pass trace conformance.

### 19.4 Formal semantics and composition

- **Precedence fix:** parenthesized `IF`/`=>` RHS throughout `TransactionProtocol.tla`, `RequestPipeline.tla`, `RetryProtocol.tla`, `TransactionAudit.tla`, `CommandJournal.tla`, `Smoke.tla`. This was the root cause of the repeated TL511 cycles: `DurableCommitObserved`'s following conjunctions were swallowed, so the action never fired as written.
- **Negative controls:** 24 new `.cfg` files, including 22 single-invariant controls with genuine mechanism knobs (not boolean negations). Every invariant appearing in any cfg's `INVARIANTS` list is now the *first* violated invariant in some rejected requirement, pinned by `diagnostic` + `diagnostic_text` in `formal/verification/requirements.json`.
- **Composition:** retry, journal, transaction, pipeline and audit semantics are each individually model-checked and trace-conformance-checked, but this round did not add a composed cross-model check beyond the per-model trace stages. Properties remain bounded-model results, not exhaustive production interleavings.

### 19.5 Direct correspondence inventory

| Formal guarantee | Specification | Actual production boundary | Correspondence stage | Independent observation | Negative control | Mechanical result |
|---|---|---|---|---|---|---|
| Transaction trace conformance | `TransactionProtocol.tla` | `TransactionTrace.cs` (`ConduitTransaction`) | 9 transaction trace stages | `evidence/tlaplus-dev/transaction/run/*/validation/` | Single-invariant controls | Executed; acceptance `not-accepted` — human review pending (WF015) |
| Retry trace conformance | `RetryProtocol.tla` | `TransactionTrace.cs` (`ConduitRetry`) | `RetryTrace.cfg` | `evidence/tlaplus-dev/transaction/` | `RetryControl*` (13 controls) | Executed; acceptance `not-accepted` — human review pending |
| Journal trace conformance | `CommandJournal.tla` | `TransactionTrace.cs` (`ConduitJournal`) | `CommandJournalTrace.cfg` | `evidence/tlaplus-dev/transaction/` | `CommandJournalControl*` | Executed; acceptance `not-accepted` — human review pending |
| Smoke trace conformance | `Smoke.tla` | `TransactionTrace.cs` (`ConduitSmoke`) | New smoke trace target | `evidence/tlaplus-dev/smoke/acceptance.json` | `SmokeControlRollback`, `SmokeControlTypeOK` | **Accepted** (8/8 satisfied) |
| Pipeline trace conformance | `RequestPipeline.tla` | Pipeline correspondence stages | 2 trace stages | `evidence/tlaplus-dev/pipeline/acceptance.json` | `PipelineControl*` | Executed; acceptance `not-accepted` — human review pending |
| Audit trace conformance | `TransactionAudit.tla` | Audit correspondence stages | 2 trace stages | `evidence/tlaplus-dev/audit/acceptance.json` | Audit controls | Executed; acceptance `not-accepted` — human review pending |

### 19.6 Production retry assessment

The 15 questions of §19.6 were not individually answered by the executing agent. Honest status: the formal side of the retry guarantees (model checking, trace conformance, per-invariant negative controls) is now established for all six models; the production-side questions (which commands are admitted, transaction participation of their effects, registration recovery, tenant-identity mutation, credential-bearing commands, primary-failure provenance, replay consistency) inherit Round 8's §27.2/27.5 answers and remain subject to the pending human correspondence acceptance (WF015). No new production retry guarantee is claimed as directly conformance-checked beyond the trace stages in §19.5.

### 19.7 Shared review skill improvements

Not done by this round. No shared skill files were modified in `bcf3d881`/`25c4fc54`, and no comparative baseline/revised-skill evaluation was run. The one subagent review (fresh context, radiance / muse-glimmer) caught the `EffectJournalCorrespondence`, `RetryIsolation`, `TypeOK` and remaining-IF gaps, but a single review is not a comparative evaluation, and repository controls are not proof of shared-skill improvement.

### 19.8 Remaining limitations

- Human correspondence acceptance (WF015) remains pending for transaction, pipeline and audit. The six unsatisfied acceptance requirements are all of the form "missing current accepted review <scenario>-correspondence" — mechanical execution is complete; acceptance is not conflated with it. No human acceptance is fabricated here.
- `evidence/` is gitignored, so the acceptance files are on disk only; the committed, pushed record is `formal/verification/requirements.json` plus the `.tla`/`.cfg` sources.
- §§6–7, 12–13 of the prompt (transactional boundary inventory, registration correctness, shared review skill engineering and comparative evaluation) remain open obligations, not closed by this round.
- The executing agent's chat claim of "112 stages, 0 mismatches" is consistent with `formal/verification/requirements.json` (112 requirements: 29 `passed`, 83 `rejected`, all as declared) and with the four `acceptance.json` files (8 + 66 + 20 + 18 = 112), but acceptance is `not-accepted` for three of the four scenarios for the WF015 reason above.

## 20. Round 9 closure criteria

Round 9 is complete when:

- All twelve independent review findings have been investigated and accurately dispositioned.
- Reproduced production defects have been corrected.
- The supported transactional command boundary is explicitly defined and mechanically enforced.
- Registration follows a correct, recoverable execution contract.
- Ambient execution identity remains consistent across attempts.
- Credential-bearing commands do not introduce the identified password-derived fingerprinting hazard.
- Secondary recovery failures cannot mask the primary outcome.
- Command identity lifetime is precisely specified, implemented and verified.
- Unjournaled execution cannot blindly inherit unsafe logical replay.
- Command and Result serialization semantics are appropriately qualified.
- Domain-event and irreversible-effect boundaries are enforced.
- Retry and journal semantics meaningfully represent in-flight reservations, competing requests, durable Results, identity relationships and reconciliation.
- Conditional progress expresses actual terminal settlement.
- Significant retry and journal properties have direct production correspondence or a mechanically justified equivalent.
- Transaction creation and handler execution observations reflect actual semantic events.
- The analyzer enforces its actual intended verification-integrity contract.
- Meaningful formal and implementation mutations are rejected.
- Previous verification and framework guarantees remain intact.
- Shared code review skills have been updated.
- Comparative review skill evaluation has been completed where supported by the available infrastructure.
- Independent adversarial reviews have challenged the final contracts, models, production implementation and verification machinery.
- The applicable full verification inventory has been executed and reconciled.
- Documentation and obligations accurately represent the actual assurance state.

Pending human correspondence acceptance does not prevent completion of the mechanical engineering work.

If a substantive engineering, environmental or tooling blocker remains, report Round 9 as incomplete with the precise outstanding obligation.

Do not redefine the closure criteria merely to obtain closure.

## 21. Execution principles

Work against the existing `tla-plus-integration` branch.

Use the established software factory, formal verification and adversarial engineering methodology.

Preserve unrelated work.

Focus on establishing sound contracts and closing the missing assurance boundaries.

Do not:

- Permanently disable production retries as a substitute for implementing safe retries.
- Assume transaction participation from lexical execution inside a delegate.
- Treat fresh DI scopes as proof of complete execution isolation.
- Introduce unsafe persistence of secret-derived values.
- Modify durable success evidence merely because acknowledgement was lost.
- Mask primary failures with secondary recovery failures.
- Claim identity guarantees beyond their actual lifetime.
- Represent a stuttering action as meaningful Result replay.
- Claim concurrent safety from a one-request model.
- Treat independently passing models as proof of their composition.
- Move observation boundaries to semantically incorrect locations for instrumentation convenience.
- Substitute ordinary integration tests for required semantic correspondence.
- Claim analyzer enforcement without inspecting its actual scope.
- Treat passing model checks as sufficient evidence of production correctness.
- Substitute repository-specific regression tests for shared skill evaluation.
- Fabricate evidence or human acceptance.
- Expand into unrelated application domains.

Commit coherent changes according to the established repository workflow.

The deliverable is a production retry architecture with accurately established transactional boundaries, sound composed formal semantics, direct implementation correspondence and an improved adversarial engineering methodology.

The central measure of success is whether the framework and its verification machinery can distinguish an actually correct retry implementation from a plausible but incorrect one.
