----------------------------- MODULE RequestPipeline -----------------------------
(***
 Conduit MediatR request pipeline — formal model of the pipeline COMPOSITION:
 Server.Web/Configurations/MediatrConfigs.cs (registration order), the four
 pipeline behaviors (Server.SharedKernel/MediatR/) and the response path
 (Server.Infrastructure/ResultExtensions.cs, Server.Web/
 Infrastructure/GlobalExceptionHandler.cs).

 The registered order (first-registered = outermost; MediatR reverses the
 DI registration order, so the runtime nesting is):

   TracingBehavior -> LoggingBehavior -> TransactionBehavior
     -> ExceptionHandlingBehavior -> RequestHandler

 for every concrete request type (closed-generic registrations). Commands
 enter the transaction protocol (TransactionProtocol.tla owns the
 transaction's internal lifecycle — this module reuses its settled-outcome
 vocabulary, not its internals); queries bypass TransactionBehavior's
 transaction creation.

 Contract under test:

   * The four behaviors wrap every request in the intended order; none may
     be silently bypassed.
   * Handler exceptions are converted to Results by ExceptionHandlingBehavior
     (inside TransactionBehavior): duplicate-key/concurrency -> Conflict,
     Timeout -> Unavailable, OperationCanceledException -> Canceled (D-H:
     an environmental, expected end, not an internal failure), everything
     else (transient database exceptions included) -> CriticalError. The
     execution strategy therefore observes normal completion for handler
     exceptions.
   * Exceptions from transaction infrastructure (begin/commit/rollback/
     disposal) occur OUTSIDE ExceptionHandlingBehavior's reach: they escape
     the pipeline and GlobalExceptionHandler answers 500.
   * The Result propagates through the behaviors unchanged; the HTTP
     response corresponds to the final application outcome; a successful
     command response never precedes confirmed transaction success. A
     committed command does not necessarily imply the client received the
     response.

 Refinement notes:
   * TransactionBehavior's command-vs-query decision is the runtime check
     `request is not ICommand<T>`; queries pass straight through.
   * Tracing/Logging observe and propagate; they carry no decision. Their
     modelled content is their presence in the chain (the ordering and
     bypass properties).
   * The ResultStatus -> HTTP mapping is deterministic; only the
     success/error class split is modelled here (the interaction with the
     protocol), the full mapping belongs to parameterised tests.
   * Retries are TransactionProtocol's subject; the pipeline sees
     ExecuteInTransactionAsync's settled outcome.

 Mutation knobs (constants) — each defect setting is a regression fixture:
   ReorderEntryOrder        TRUE = ExceptionHandling registered before
                            Transaction (the entry order differs;
                            PipelineOrdering must catch it).
   SkipLogging              TRUE = Logging not entered (presence violation —
                            RequiredBehaviorsCannotBeBypassed and
                            PipelineOrdering both violated in the mutant's
                            state space; the pinned control names the FIRST
                            reported diagnostic, PipelineOrdering — see the
                            property inventory's control notes).
   QueryOpensTransaction    TRUE = queries open a command transaction
                            (QueryDoesNotOpenOwnedTransaction must catch it).
   QueryHandlerWrites       TRUE = query handlers write durable effects —
                            the framework does NOT make queries read-only
                            (QueryDoesNotWrite must catch it; this is the
                            assumption-audit knob: the guarantee only holds
                            while query handlers stay read-only by
                            convention).
   MapExceptionToSuccess    TRUE = a handler exception maps to a successful
                            Result (ExceptionMappingCorrectness must catch it).
   ResultDrift              TRUE = a Critical result propagates as
                            Unavailable — the result's meaning changes on
                            the way out (ResultPropagation must catch it).
   PrematureResponse        TRUE = a successful command response is sent
                            before commit confirmation (NoPrematureSuccess-
                            Response must catch it).
   ExceptionHandlingOutermost TRUE = transaction-infrastructure exceptions
                            are caught and converted instead of escaping
                            (InfraExceptionsEscape must catch it — the
                            routing contract of the current registration).

 Assumptions (liveness spec only):
   A1 WF_vars(PipelineProgress) — the pipeline does not stall between
      behaviors: entry, handler outcomes, exits, the transaction decision
      and the response always eventually act.
   Environment failures (infrastructure exceptions, response transmission
   loss) carry no fairness — they may be postponed forever (the happy path).

 Property inventory (stable ids; formal/verification/requirements.json):
   SAFETY   TypeOK
            RequiredBehaviorsCannotBeBypassed  all four behaviors entered
            PipelineOrdering                   the intended entry order
            QueryDoesNotOpenOwnedTransaction   queries open no command transaction
            QueryDoesNotWrite                  queries produce no durable mutation
                                               (under the read-only assumption)
            ExceptionMappingCorrectness        handler exceptions map to the
                                               defined unsuccessful statuses
            HandlerExceptionsConverted         handler exceptions are always
                                               converted (order-robust)
            InfraExceptionsEscape              infrastructure exceptions escape
                                               the pipeline (current routing)
            ResultPropagation                  the result's meaning cannot change
                                               in propagation
            ResponseConsistency                the response corresponds to the
                                               final outcome
            NoPrematureSuccessResponse         a successful command response
                                               follows confirmed commit
   PROGRESS SettlesPipeline
   WITNESS  WitnessQueryCompleted, WitnessCommittedSuccessResponse,
            WitnessCommittedWithoutResponse, WitnessEscapedError
   CONTROLS (each expected-rejected, diagnostic pinned in
             formal/verification/requirements.json)
            PipelineControlOrder.cfg           ReorderEntryOrder TRUE
                                               -> PipelineOrdering
            PipelineControlSkip.cfg            SkipLogging TRUE
                                               -> PipelineOrdering — the
                                               FIRST reported diagnostic
                                               (shortest counterexample:
                                               entered ⟨Tracing, Transaction,
                                               …⟩ violates PipelineOrdering
                                               before Handler is entered, so
                                               RBCB's antecedent is still
                                               false there). RBCB is violated
                                               in the deeper state space
                                               (Handler entered, Logging
                                               bypassed) but is never
                                               reported — TLC reports the
                                               shortest counterexample, not
                                               the list order — so the pin
                                               names the diagnostic actually
                                               reported (the audit-controls
                                               pattern).
            PipelineControlQueryTx.cfg         QueryOpensTransaction TRUE
                                               -> QueryDoesNotOpenOwnedTransaction
            PipelineControlQueryWrite.cfg      QueryHandlerWrites TRUE
                                               -> QueryDoesNotWrite
            PipelineControlMapToSuccess.cfg    MapExceptionToSuccess TRUE
                                               -> ExceptionMappingCorrectness
            PipelineControlDrift.cfg           ResultDrift TRUE
                                               -> ResultPropagation
            PipelineControlPremature.cfg       PrematureResponse TRUE
                                               -> NoPrematureSuccessResponse
            PipelineControlRouting.cfg         ExceptionHandlingOutermost TRUE
                                               -> InfraExceptionsEscape
 ***)

EXTENDS Integers, FiniteSets, TLC, ResultVocab, Sequences

CONSTANTS
    ReorderEntryOrder,          \* TRUE: ExceptionHandling entered before Transaction.
    SkipLogging,                \* TRUE: Logging is not entered.
    QueryOpensTransaction,      \* TRUE: queries open a command transaction.
    QueryHandlerWrites,         \* TRUE: query handlers write durable effects.
    MapExceptionToSuccess,      \* TRUE: handler exceptions map to success.
    ResultDrift,                \* TRUE: a Critical result propagates as Unavailable.
    PrematureResponse,          \* TRUE: success response before commit confirmation.
    ExceptionHandlingOutermost,  \* TRUE: infra exceptions converted, not escaping.
    WitnessActionsEnabled,       \* TRUE: request entry enabled; FALSE disables all request witnesses.
    UnconvertedHandlerException,  \* TRUE: a handler exception escapes unconverted (defect world).
    ResponseDrift                \* TRUE: the propagated result is re-stated as Success (defect world).

VARIABLES
    reqKind,            \* "None"|"Command"|"Query"
    pos,                \* "Idle"|"Tracing"|"Logging"|"Transaction"|"ExceptionHandling"|"Handler"|"PipelineDone"|"Escaped"|"Responded"
    entered,            \* the entry sequence (behaviors, in entry order)
    resultRecorded,     \* the Result recorded at the handler/exception point
    resultPropagated,   \* the Result as it propagates out of the pipeline
    converted,          \* an exception was converted to a Result (ExceptionHandlingBehavior)
    escaped,            \* an exception escaped the pipeline (infrastructure)
    infraFailed,        \* transaction infrastructure raised an exception
    handlerException,   \* the handler raised an exception (mapped or unmapped)
    txOpened,           \* a command transaction was opened for this request
    txOutcome,          \* "None"|"Pending"|"Committed"|"RolledBack"|"Escaped"
    responseSent,       \* "None"|"Success"|"Error"
    queryWrites         \* durable effects produced during a query

vars == <<reqKind, pos, entered, resultRecorded, resultPropagated, converted,
         escaped, infraFailed, handlerException, txOpened, txOutcome,
         responseSent, queryWrites>>

Behaviors == {"Tracing", "Logging", "Transaction", "ExceptionHandling", "Handler"}
(* The entry chain is one-way; the return path unwinds through distinct
   Ret positions, so a behavior can never be re-entered. *)
Positions == {"Idle", "Tracing", "Logging", "Transaction", "ExceptionHandling",
              "Handler", "RetExceptionHandling", "RetTransaction", "RetLogging",
              "RetTracing", "PipelineDone", "Escaped", "Responded"}
RequestKinds == {"None", "Command", "Query"}
TxOutcomes == {"None", "Pending", "Committed", "RolledBack", "Escaped"}

(* The set of behaviors entered so far (sequence membership is not a
   set-membership check in TLA+ — project the entries). *)
EnteredElements == {entered[i] : i \in DOMAIN entered}

(* The intended entry order, position by position (1-based, TLA+ Seq). *)
RequiredBehavior(i) ==
    CASE i = 1 -> "Tracing"
      [] i = 2 -> "Logging"
      [] i = 3 -> "Transaction"
      [] i = 4 -> "ExceptionHandling"
      [] i = 5 -> "Handler"

Init ==
    /\ reqKind = "None"
    /\ pos = "Idle"
    /\ entered = <<>>
    /\ resultRecorded = "Pending"
    /\ resultPropagated = "Pending"
    /\ converted = FALSE
    /\ escaped = FALSE
    /\ infraFailed = FALSE
    /\ handlerException = FALSE
    /\ txOpened = FALSE
    /\ txOutcome = "None"
    /\ responseSent = "None"
    /\ queryWrites = {}

(* -----------------------------------------------------------------------
   Request entry. The kind is the environment's choice; both kinds enter
   the same behavior chain (all four are registered for commands AND
   queries — MediatrConfigs reflects over ICommand<> and IQuery<> alike).
   ----------------------------------------------------------------------- *)
SendRequest(kind) ==
    /\ WitnessActionsEnabled
    /\ reqKind = "None"
    /\ reqKind' = kind
    /\ pos' = "Tracing"
    /\ entered' = << "Tracing" >>
    /\ UNCHANGED <<resultRecorded, resultPropagated, converted, escaped,
                   infraFailed, handlerException, txOpened, txOutcome,
                   responseSent, queryWrites>>

(* @link {"bind":[{"id":"ConduitPipeline::SendCommandRequest","source":{"symbol":"M:Program.Main(System.String[])","syntax":"LocalDeclarationStatement","tokens":"var result = await mediator.Send(new TestCommand());"}}],"capture":[{"binding":"ConduitPipeline::SendCommandRequest","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"invoke","classification":"transition"}]} *)
SendCommandRequest == SendRequest("Command")
(* @link {"bind":[{"id":"ConduitPipeline::SendQueryRequest","source":{"symbol":"M:Program.Main(System.String[])","syntax":"LocalDeclarationStatement","tokens":"var queryResult = await mediator.Send(new TestQuery());"}}],"capture":[{"binding":"ConduitPipeline::SendQueryRequest","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"invoke","classification":"transition","reason":"The query request's entry into the pipeline — the real query Send, the query path's request-completion counterpart of SendCommandRequest."}]} *)
SendQueryRequest == SendRequest("Query")

(* Behavior entry. The entry order is fixed by the guards; SkipLogging is
   the bypass mutant, ReorderEntryOrder the registration-swap mutant. *)
(* @link {"bind":[{"id":"ConduitPipeline::EnterLogging","source":{"symbol":"M:Server.SharedKernel.MediatR.LoggingBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"LocalDeclarationStatement","tokens":"var sw = Stopwatch.StartNew();"}}],"capture":[{"binding":"ConduitPipeline::EnterLogging","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"invoke","classification":"transition"}]} *)
EnterLogging ==
    /\ ~SkipLogging
    /\ pos = "Tracing"
    /\ pos' = "Logging"
    /\ entered' = Append(entered, "Logging")
    /\ UNCHANGED <<reqKind, resultRecorded, resultPropagated, converted,
                   escaped, infraFailed, handlerException, txOpened,
                   txOutcome, responseSent, queryWrites>>

(* The transaction boundary. Commands: the transaction opens (txOutcome
   Pending). Queries: pass-through — unless the QueryOpensTransaction
   mutant. With SkipLogging the chain arrives here straight from Tracing. *)
(* @link {"bind":[{"id":"ConduitPipeline::EnterTransaction","source":{"symbol":"M:Server.SharedKernel.MediatR.TransactionBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogInformation(\"Starting journaled command execution for {RequestName}\", typeof(TRequest).Name);"}}],"capture":[{"binding":"ConduitPipeline::EnterTransaction","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"invoke","classification":"transition","reason":"The command-branch entry log \u2014 the same C# moment the transaction target binds as BeginAttempt1."}]} *)
EnterTransaction ==
    /\ pos = "Logging" \/ (SkipLogging /\ pos = "Tracing")
       \/ (ReorderEntryOrder /\ pos = "ExceptionHandling")
    /\ pos' = "Transaction"
    /\ entered' = Append(entered, "Transaction")
    /\ txOpened' = (IF reqKind = "Query" THEN QueryOpensTransaction ELSE TRUE)
    /\ txOutcome' = (IF reqKind = "Command" THEN "Pending" ELSE "None")
    /\ UNCHANGED <<reqKind, resultRecorded, resultPropagated, converted,
                   escaped, infraFailed, handlerException, responseSent,
                   queryWrites>>

(* The query's transaction-behavior entry — the pass-through. The
   TransactionBehavior IS registered for queries (the behavior executes),
   but its body passes through: `request is not ICommand<T>` returns the
   delegate without opening a transaction. The pass-through return
   statement is invoke-only, so this is the observed bypass moment: the
   chain advances through the Transaction position while txOpened stays
   unset — the query opens no owned command transaction. (The QueryOpens
   Transaction mutant makes the query branch open one; QueryDoesNotWrite
   catches a query's durable writes.) *)
(* @link {"bind":[{"id":"ConduitPipeline::QueryTransactionEntry","source":{"symbol":"M:Server.SharedKernel.MediatR.TransactionBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ReturnStatement","tokens":"return await next(cancellationToken);"}}],"capture":[{"binding":"ConduitPipeline::QueryTransactionEntry","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"invoke","classification":"transition","reason":"The query pass-through: the transaction behavior's delegate return without a transaction — the observed bypass moment (invoke-only)."}]} *)
QueryTransactionEntry ==
    /\ reqKind = "Query"
    /\ pos = "Logging"
    /\ pos' = "Transaction"
    /\ entered' = Append(entered, "Transaction")
    /\ txOpened' = QueryOpensTransaction
    /\ txOutcome' = "None"
    /\ UNCHANGED <<reqKind, resultRecorded, resultPropagated, converted,
                   escaped, infraFailed, handlerException, responseSent,
                   queryWrites>>

(* The nested execution-attempt pipeline is a fresh MediatR pipeline. Its
   TransactionBehavior observes CommandExecutionAttemptContext and bypasses
   another owned transaction through a separate return statement. At the outer
   pipeline's abstraction boundary this is a stutter: the outer transaction is
   already pending, and the inner ExceptionHandlingBehavior follows before the
   handler. The distinct capture site keeps this attempt bypass from being
   misclassified as the query pass-through above. *)
(* @link {"bind":[{"id":"ConduitPipeline::AttemptTransactionEntry","source":{"symbol":"M:Server.SharedKernel.MediatR.TransactionBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ReturnStatement","tokens":"return await next(cancellationToken).ConfigureAwait(false);"}}],"capture":[{"binding":"ConduitPipeline::AttemptTransactionEntry","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"invoke","classification":"stutter","reason":"The nested command attempt's transaction-behavior bypass; it preserves the outer pipeline state and opens no second owned transaction."}]} *)
AttemptTransactionEntry ==
    /\ reqKind = "Command"
    /\ pos = "Transaction"
    /\ txOutcome = "Pending"
    /\ UNCHANGED <<reqKind, pos, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException, txOpened,
                   txOutcome, responseSent, queryWrites>>

EnterExceptionHandling ==
    /\ (ReorderEntryOrder /\ pos = "Logging") \/ (~ReorderEntryOrder /\ pos = "Transaction")
    /\ pos' = "ExceptionHandling"
    /\ entered' = Append(entered, "ExceptionHandling")
    /\ UNCHANGED <<reqKind, resultRecorded, resultPropagated, converted,
                   escaped, infraFailed, handlerException, txOpened,
                   txOutcome, responseSent, queryWrites>>

(* @link {"bind":[{"id":"ConduitPipeline::InvokeHandler","source":{"symbol":"M:Server.SharedKernel.MediatR.ExceptionHandlingBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ReturnStatement","tokens":"return await next(cancellationToken);"}}],"capture":[{"binding":"ConduitPipeline::InvokeHandler","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"invoke","classification":"transition","reason":"Return statements support the invoke point only; the delegate invocation is the handler's entry."}]} *)
InvokeHandler ==
    /\ pos = "ExceptionHandling"
    /\ pos' = "Handler"
    /\ entered' = Append(entered, "Handler")
    /\ UNCHANGED <<reqKind, resultRecorded, resultPropagated, converted,
                   escaped, infraFailed, handlerException, txOpened,
                   txOutcome, responseSent, queryWrites>>

(* -----------------------------------------------------------------------
   Handler outcomes (inside ExceptionHandlingBehavior's reach).
   ----------------------------------------------------------------------- *)
HandlerReturnsResult(res) ==
    /\ pos = "Handler"
    /\ resultRecorded = "Pending"
    /\ resultRecorded' = res
    /\ UNCHANGED <<reqKind, pos, entered, resultPropagated, converted,
                   escaped, infraFailed, handlerException, txOpened,
                   txOutcome, responseSent, queryWrites>>

(* The pipeline's outcome vocabulary maps a captured Result status to the
   model's recorded-outcome names — implementation-faithful: Result.IsSuccess
   holds for Ok, Created and NoContent; ExceptionHandlingBehavior's targets
   keep their names; everything else is a plain unsuccessful Result. *)
PipelineObservedStatuses == {"Ok", "Created", "NoContent", "Error", "NotFound",
                             "Invalid", "Unauthorized", "Forbidden", "Conflict",
                             "CriticalError", "Unavailable", "Canceled"}
PipelineOutcomeOf(status) ==
    CASE status = "Ok" -> "Success"
    [] status = "Created" -> "Success"
    [] status = "NoContent" -> "Success"
    [] status = "Conflict" -> "Conflict"
    [] status = "Unavailable" -> "Unavailable"
    [] status = "CriticalError" -> "Critical"
    [] status = "Canceled" -> "Canceled"
    [] OTHER -> "Failure"

(* The query handler's result capture — the handler's result status,
   recorded at the handler's result local (the query has no unit of work,
   so the handler's own result moment is the capture point; the command's
   analog is the operation declaration's completion). The captured status
   maps through the pipeline's outcome vocabulary into resultRecorded,
   which the unwind then propagates. *)
(* @link {"bind":[{"id":"ConduitPipeline::QueryHandlerResultCaptured","source":{"symbol":"M:TestQueryHandler.Handle(TestQuery,System.Threading.CancellationToken)","syntax":"LocalDeclarationStatement","tokens":"string observedQueryResultStatus = result.Status.ToString();"}}],"capture":[{"binding":"ConduitPipeline::QueryHandlerResultCaptured","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"complete","classification":"transition","arguments":["observedQueryResultStatus"],"reason":"The query handler's result status, recorded at the handler's result local — the query's result-capture moment (no unit of work in the query path)."}]} *)
QueryHandlerResultCaptured(status) ==
    /\ pos = "Handler"
    /\ resultRecorded = "Pending"
    /\ resultRecorded' = PipelineOutcomeOf(status)
    /\ UNCHANGED <<reqKind, pos, entered, resultPropagated, converted,
                   escaped, infraFailed, handlerException, txOpened,
                   txOutcome, responseSent, queryWrites>>

(* @link {"bind":[{"id":"ConduitPipeline::HandlerCompleted","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.ExecuteInTransactionAsync``1(System.Func{System.Threading.CancellationToken,System.Threading.Tasks.Task{Server.SharedKernel.Result.Result{``0}}},System.Threading.CancellationToken)","syntax":"LocalDeclarationStatement","tokens":"var result = await operation(cancellationToken);"}}],"capture":[{"binding":"ConduitPipeline::HandlerCompleted","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"complete","classification":"transition","reason":"The operation declaration's completion \u2014 shared by every outcome; the hidden result branch and the unwind path discriminate the result (same split as the transaction target's HandlerCompleted)."}]} *)
(* The operation declaration completes — on EVERY outcome. The bound token
   is shared between outcomes, so it is evidence of completion, not of
   success; the result branch below is hidden (scope.json) and the
   recorded unwind path discriminates the result — DecideTransaction's
   commit/rollback choice consumes the recorded result. The same split as
   the transaction target's HandlerCompleted. *)
HandlerCompleted ==
    /\ pos = "Handler"
    /\ UNCHANGED <<reqKind, pos, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, responseSent, queryWrites>>

(* The result branch — hidden: HandlerSucceeds / HandlerFails /
   HandlerThrows* record the handler's Result. No single C# observation
   discriminates them at the shared completion token. *)
HandlerSucceeds == HandlerReturnsResult("Success")
HandlerFails == HandlerReturnsResult("Failure")

(* Handler exception -> ExceptionHandlingBehavior's classification. All
   mapped outcomes are UNSUCCESSFUL Results — with the MapExceptionToSuccess
   mutant they are not, and ExceptionMappingCorrectness must catch it.
   Since D-H, OperationCanceledException classifies as Canceled (an
   environmental, expected end); transient database exceptions still land
   in the generic catch (Critical). *)
HandlerThrows(mapped) ==
    /\ pos = "Handler"
    /\ resultRecorded = "Pending"
    /\ handlerException' = TRUE
    /\ converted' = (IF UnconvertedHandlerException THEN FALSE ELSE TRUE)
    /\ resultRecorded' = (IF MapExceptionToSuccess THEN "Success" ELSE mapped)
    /\ UNCHANGED <<reqKind, pos, entered, resultPropagated, escaped,
                   infraFailed, txOpened, txOutcome, responseSent, queryWrites>>

HandlerThrowsConflict == HandlerThrows("Conflict")
HandlerThrowsUnavailable == HandlerThrows("Unavailable")
HandlerThrowsCritical == HandlerThrows("Critical")
HandlerThrowsCanceled == HandlerThrows("Canceled")

(* The assumption-audit knob: query handlers writing durable effects. The
   framework does not prevent it — a query runs without a transaction, so
   the writes auto-commit immediately. QueryDoesNotWrite holds only while
   the read-only convention holds. *)
QueryHandlerWrite ==
    /\ reqKind = "Query"
    /\ pos = "Handler"
    /\ QueryHandlerWrites
    /\ queryWrites' = queryWrites \cup {"w1"}
    /\ UNCHANGED <<reqKind, pos, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, responseSent>>

(* -----------------------------------------------------------------------
   The way out: return path + the transaction decision.
   ----------------------------------------------------------------------- *)
HandlerDone ==
    /\ pos = "Handler"
    /\ resultRecorded # "Pending"
    /\ pos' = (IF ReorderEntryOrder THEN "RetTransaction" ELSE "RetExceptionHandling")
    /\ UNCHANGED <<reqKind, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, responseSent, queryWrites>>

ExitExceptionHandling ==
    /\ pos = "RetExceptionHandling"
    /\ pos' = (IF ReorderEntryOrder THEN "RetLogging"
              ELSE (IF reqKind = "Query" THEN "RetLogging"
              ELSE "RetTransaction"))
       \* The query's unwind goes AROUND the transaction exit: the query
       \* opened no transaction (the pass-through), so there is no
       \* transaction to exit — the transaction behavior's unwind is
       \* vacuous for queries. Commands take the transaction exit
       \* (ExitFromTransaction, bound to the actual return response statement). *)
    /\ UNCHANGED <<reqKind, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, responseSent, queryWrites>>

(* The transaction decision (TransactionBehavior/UnitOfWork's commit-iff-
   IsSuccess rule): a successful Result commits, an unsuccessful one rolls
   back. Queries (and the QueryOpensTransaction mutant's query transaction)
   skip the decision. The confirmed outcome is the commit's; ambiguity and
   infrastructure failure are TransactionProtocol's and the escape routing's
   subject respectively. *)
(* @link {"bind":[{"id":"ConduitPipeline::DecideTransaction","source":{"symbol":"M:Server.Infrastructure.Data.UnitOfWork.CommitOwnedTransactionAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction,System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"await transaction.CommitAsync(cancellationToken);"}}],"capture":[{"binding":"ConduitPipeline::DecideTransaction","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"invoke","classification":"transition","reason":"The if(response.IsSuccess) decision is not capturable (if statements are not capture sites); the commit statement's invoke is the observable decision moment."}]} *)
DecideTransaction ==
    /\ pos = "RetTransaction"
    /\ reqKind = "Command"
    /\ resultRecorded # "Pending"
    /\ txOutcome = "Pending"
    /\ txOutcome' = (IF IsSuccess(resultRecorded) THEN "Committed" ELSE "RolledBack")
    /\ UNCHANGED <<reqKind, pos, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, responseSent, queryWrites>>

(* @link {"bind":[{"id":"ConduitPipeline::ExitFromTransaction","source":{"symbol":"M:Server.SharedKernel.MediatR.TransactionBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ReturnStatement","tokens":"return response;"}}],"capture":[{"binding":"ConduitPipeline::ExitFromTransaction","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"invoke","classification":"transition","reason":"The actual behavior exit; no database-outcome claim is inferred from application-result telemetry."}]} *)
ExitFromTransaction ==
    /\ pos = "RetTransaction"
    /\ (reqKind = "Query" \/ txOutcome # "Pending")
    /\ pos' = (IF SkipLogging THEN "RetTracing"
              ELSE (IF ReorderEntryOrder THEN "RetExceptionHandling"
              ELSE "RetLogging"))
    /\ UNCHANGED <<reqKind, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, responseSent, queryWrites>>

(* @link {"bind":[{"id":"ConduitPipeline::ExitLogging","source":{"symbol":"M:Server.SharedKernel.MediatR.LoggingBehavior`2.Handle(`0,MediatR.RequestHandlerDelegate{Server.SharedKernel.Result.Result{`1}},System.Threading.CancellationToken)","syntax":"ExpressionStatement","tokens":"_logger.LogInformation(\"Handled {RequestName} in {ms} ms status: {@ResultStatus}\", typeof(TRequest).Name, sw.ElapsedMilliseconds, response.Status);"}}],"capture":[{"binding":"ConduitPipeline::ExitLogging","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"invoke","classification":"transition","reason":"The completion log announces the behavior's exit; the Information branch is deterministic under the workload's null logger."}]} *)
ExitLogging ==
    /\ pos = "RetLogging"
    /\ pos' = "RetTracing"
    /\ UNCHANGED <<reqKind, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, responseSent, queryWrites>>

(* The result's propagation: unchanged on the way out — unless the
   ResultDrift mutant re-states a Critical result as Unavailable. *)
ExitTracing ==
    /\ pos = "RetTracing"
    /\ pos' = "PipelineDone"
    /\ resultPropagated' =
        (IF ResponseDrift THEN "Success"
         ELSE IF ResultDrift /\ resultRecorded = "Critical" THEN "Unavailable"
         ELSE resultRecorded)
    /\ UNCHANGED <<reqKind, entered, resultRecorded, converted, escaped,
                   infraFailed, handlerException, txOpened, txOutcome,
                   responseSent, queryWrites>>

(* The request's TERMINAL observation: the returned Result's status,
   captured by the workload after Send completed — the actual request
   completion, observed independently of the model's hidden unwind. The
   returned outcome must equal the pipeline's propagated result: whatever
   the hidden result branches and the unwind recorded, the request completes
   with the result the handler actually produced. This closes the prefix
   gap — the trace ends at the completed request, not at a behavior exit —
   and the cross-check constrains the recorded outcome for the traced
   execution. *)
(* @link {"bind":[{"id":"ConduitPipeline::RequestCompleted","source":{"symbol":"M:Program.Main(System.String[])","syntax":"LocalDeclarationStatement","tokens":"string observedResultStatus = result.Status.ToString();"}}],"capture":[{"binding":"ConduitPipeline::RequestCompleted","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"complete","classification":"transition","arguments":["observedResultStatus"],"reason":"The returned Result's status captured after Send completed — the actual request completion; must equal the pipeline's propagated result."}]} *)
RequestCompleted(status) ==
    /\ pos = "PipelineDone"
    /\ PipelineOutcomeOf(status) = resultPropagated
    /\ UNCHANGED <<reqKind, pos, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, responseSent, queryWrites>>

(* The query request's terminal observation: the returned Result's status,
   captured after the query's Send completed — the actual request
   completion for the query path. Same cross-check as RequestCompleted:
   the returned outcome must equal the pipeline's propagated result. *)
(* @link {"bind":[{"id":"ConduitPipeline::QueryRequestCompleted","source":{"symbol":"M:Program.Main(System.String[])","syntax":"LocalDeclarationStatement","tokens":"string observedQueryStatus = queryResult.Status.ToString();"}}],"capture":[{"binding":"ConduitPipeline::QueryRequestCompleted","actor":"\"pipeline\"","operation":"\"pipeline\"","point":"complete","classification":"transition","arguments":["observedQueryStatus"],"reason":"The query request's returned Result status captured after Send completed — the query path's actual request completion."}]} *)
QueryRequestCompleted(status) ==
    /\ pos = "PipelineDone"
    /\ PipelineOutcomeOf(status) = resultPropagated
    /\ UNCHANGED <<reqKind, pos, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, responseSent, queryWrites>>

(* -----------------------------------------------------------------------
   Transaction-infrastructure exceptions (begin/commit/rollback/disposal):
   OUTSIDE ExceptionHandlingBehavior's reach in the current registration —
   they escape the pipeline (GlobalExceptionHandler -> 500). With the
   ExceptionHandlingOutermost mutant they are caught and converted instead.
   ----------------------------------------------------------------------- *)
InfraExceptionAt(kind) ==
    /\ infraFailed = FALSE
    /\ (kind = "begin" /\ pos = "Transaction" /\ resultRecorded = "Pending")
       \/ (kind = "commit" /\ pos = "RetTransaction" /\ resultRecorded # "Pending"
           /\ IsSuccess(resultRecorded))
       \/ (kind = "rollback" /\ pos = "RetTransaction" /\ resultRecorded # "Pending"
           /\ ~IsSuccess(resultRecorded))
    /\ infraFailed' = TRUE
    /\ (IF ExceptionHandlingOutermost
       THEN /\ converted' = TRUE
            /\ resultRecorded' = "Critical"
            /\ UNCHANGED <<escaped, pos, txOutcome>>
       ELSE /\ escaped' = TRUE
            /\ pos' = "Escaped"
            /\ txOutcome' = "Escaped"
            /\ UNCHANGED <<converted, resultRecorded>>)
    /\ UNCHANGED <<reqKind, entered, resultPropagated, handlerException,
                   txOpened, responseSent, queryWrites>>

BeginInfraFails == InfraExceptionAt("begin")
CommitInfraFails == InfraExceptionAt("commit")
RollbackInfraFails == InfraExceptionAt("rollback")

(* -----------------------------------------------------------------------
   The response path.
   ----------------------------------------------------------------------- *)
SendResponse ==
    /\ pos = "PipelineDone"
    /\ responseSent' = ResponseClassOf(resultPropagated)
    /\ pos' = "Responded"
    /\ UNCHANGED <<reqKind, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, queryWrites>>

(* The transmission-loss environment action: the request completed and the
   durable outcome is settled, but the client never received the response.
   A committed command does not necessarily imply a delivered response. *)
ResponseTransmissionFails ==
    /\ pos = "PipelineDone"
    /\ IsSuccess(resultPropagated)
    /\ pos' = "Responded"
    /\ UNCHANGED <<reqKind, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, responseSent, queryWrites>>

(* The premature-success mutant: a successful command response leaves
   before the commit decision. *)
PrematureSuccessResponse ==
    /\ PrematureResponse
    /\ pos = "RetTransaction"
    /\ reqKind = "Command"
    /\ IsSuccess(resultRecorded)
    /\ txOutcome = "Pending"
    /\ responseSent' = "Success"
    /\ resultPropagated' = resultRecorded
    /\ pos' = "Responded"
    /\ UNCHANGED <<reqKind, entered, resultRecorded, converted, escaped,
                   infraFailed, handlerException, txOpened, txOutcome,
                   queryWrites>>

(* The escape response: GlobalExceptionHandler answers 500. *)
SendEscapeResponse ==
    /\ pos = "Escaped"
    /\ responseSent' = "Error"
    /\ pos' = "Responded"
    /\ UNCHANGED <<reqKind, entered, resultRecorded, resultPropagated,
                   converted, escaped, infraFailed, handlerException,
                   txOpened, txOutcome, queryWrites>>

Next ==
    SendCommandRequest \/ SendQueryRequest
    \/ EnterLogging \/ EnterTransaction \/ EnterExceptionHandling \/ InvokeHandler
    \/ HandlerCompleted
    \/ HandlerSucceeds \/ HandlerFails
    \/ HandlerThrowsConflict \/ HandlerThrowsUnavailable \/ HandlerThrowsCritical \/ HandlerThrowsCanceled
    \/ QueryHandlerWrite
    \/ HandlerDone \/ ExitExceptionHandling \/ DecideTransaction
    \/ ExitFromTransaction \/ ExitLogging \/ ExitTracing
    \/ \E s \in PipelineObservedStatuses : RequestCompleted(s)
    \/ QueryTransactionEntry
    \/ \E st \in PipelineObservedStatuses : QueryHandlerResultCaptured(st)
    \/ \E sq \in PipelineObservedStatuses : QueryRequestCompleted(sq)
    \/ BeginInfraFails \/ CommitInfraFails \/ RollbackInfraFails
    \/ SendResponse \/ ResponseTransmissionFails \/ PrematureSuccessResponse
    \/ SendEscapeResponse

Spec == Init /\ [][Next]_vars

(* -----------------------------------------------------------------------
   Fairness/assumption set (A1, module header). Environment failures carry
   no fairness: they may be postponed forever (the happy path).
   ----------------------------------------------------------------------- *)
PipelineProgress ==
    SendCommandRequest \/ SendQueryRequest
    \/ EnterLogging \/ EnterTransaction \/ EnterExceptionHandling \/ InvokeHandler
    \/ HandlerSucceeds \/ HandlerFails
    \/ HandlerThrowsConflict \/ HandlerThrowsUnavailable \/ HandlerThrowsCritical \/ HandlerThrowsCanceled
    \/ \E st \in PipelineObservedStatuses : QueryHandlerResultCaptured(st)
    \/ HandlerDone \/ ExitExceptionHandling \/ DecideTransaction
    \/ ExitFromTransaction \/ ExitLogging \/ ExitTracing
    \/ QueryTransactionEntry
    \/ SendResponse \/ SendEscapeResponse

Liveness ==
    Spec
    /\ WF_vars(PipelineProgress)   \* A1

(* -----------------------------------------------------------------------
   SAFETY.
   ----------------------------------------------------------------------- *)
TypeOK ==
    /\ reqKind \in RequestKinds
    /\ pos \in Positions
    /\ entered \in Seq(Behaviors)
    /\ Len(entered) <= 5
    /\ resultRecorded \in Results
    /\ resultPropagated \in Results
    /\ converted \in BOOLEAN
    /\ escaped \in BOOLEAN
    /\ infraFailed \in BOOLEAN
    /\ handlerException \in BOOLEAN
    /\ txOpened \in BOOLEAN
    /\ txOutcome \in TxOutcomes
    /\ responseSent \in ResponseClasses
    /\ queryWrites \subseteq {"w1"}

(* All four required behaviors were entered once the handler ran. *)
RequiredBehaviorsCannotBeBypassed ==
    "Handler" \in EnteredElements
        => {"Tracing", "Logging", "Transaction", "ExceptionHandling"} \subseteq EnteredElements

(* The intended entry order, position by position. *)
PipelineOrdering ==
    \A i \in 1..Len(entered) : entered[i] = RequiredBehavior(i)

(* Queries open no command transaction through the framework. *)
QueryDoesNotOpenOwnedTransaction ==
    reqKind = "Query" => ~txOpened

(* Queries produce no durable mutation — under the read-only convention
   (the assumption-audit knob QueryHandlerWrites breaks it: the framework
   offers no enforcement). *)
QueryDoesNotWrite ==
    reqKind = "Query" => queryWrites = {}

(* Handler exceptions map to the defined unsuccessful statuses. *)
ExceptionMappingCorrectness ==
    converted => resultRecorded \in MappedExceptionResults

(* Handler exceptions are always converted — robust across the two
   registration orders (ExceptionHandling wraps the handler region in both). *)
HandlerExceptionsConverted ==
    handlerException => converted

(* Transaction-infrastructure exceptions escape the pipeline (the routing
   contract of the current registration — ExceptionHandlingBehavior sits
   inside TransactionBehavior). *)
InfraExceptionsEscape ==
    infraFailed => escaped

(* The Result's meaning cannot change in propagation. *)
ResultPropagation ==
    responseSent # "None" /\ ~escaped => resultPropagated = resultRecorded

(* The response corresponds to the final application outcome. *)
ResponseConsistency ==
    /\ (responseSent = "Success" => IsSuccess(resultRecorded))
    /\ (responseSent = "Error" => ~IsSuccess(resultRecorded) \/ escaped)

(* A successful command response follows confirmed transaction success. *)
NoPrematureSuccessResponse ==
    responseSent = "Success" => reqKind = "Query" \/ txOutcome = "Committed"

(* -----------------------------------------------------------------------
   PROGRESS.
   ----------------------------------------------------------------------- *)
SettlesPipeline ==
    [](pos # "Responded" => <> (pos = "Responded"))

(* -----------------------------------------------------------------------
   WITNESSES (vacuity/reachability), settle-style escapes: each governed
   situation actually arises, or the run eventually settles into a regime
   where it can no longer arise. Responded is terminal, so a settled
   state without the witnessed outcome is absorbing.
   ----------------------------------------------------------------------- *)
(* Negated state invariants for dedicated reachability configurations. TLC
   must produce the intended counterexample; the escape-shaped properties
   above remain starvation/liveness properties, not existential proof. *)
NoQueryCompletedWitness ==
    ~(reqKind = "Query" /\ pos = "Responded")
NoCommittedSuccessResponseWitness ==
    ~(txOutcome = "Committed" /\ responseSent = "Success")
NoCommittedWithoutResponseWitness ==
    ~(txOutcome = "Committed" /\ pos = "Responded" /\ responseSent = "None")
NoEscapedErrorWitness ==
    ~(pos = "Responded" /\ responseSent = "Error" /\ escaped)

WitnessQueryCompleted ==
    <>(reqKind = "Query" /\ pos = "Responded") \/ <>[](reqKind # "Query")

WitnessCommittedSuccessResponse ==
    <>(txOutcome = "Committed" /\ responseSent = "Success")
    \/ <>[](pos = "Responded"
        /\ ~(txOutcome = "Committed" /\ responseSent = "Success"))

WitnessCommittedWithoutResponse ==
    <>(txOutcome = "Committed" /\ pos = "Responded" /\ responseSent = "None")
    \/ <>[](pos = "Responded"
        /\ ~(txOutcome = "Committed" /\ responseSent = "None"))

WitnessEscapedError ==
    <>(pos = "Responded" /\ responseSent = "Error" /\ escaped)
    \/ <>[](pos = "Responded"
        /\ ~(responseSent = "Error" /\ escaped))

=============================================================================
