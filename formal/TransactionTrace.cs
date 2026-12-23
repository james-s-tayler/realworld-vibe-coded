// TransactionTrace — the TlaLink trace workload for TransactionProtocol.tla.
//
// Drives ONE real Conduit command execution through the real MediatR
// pipeline (Tracing, Logging, Transaction, ExceptionHandling behaviors over
// TransactionBehavior -> UnitOfWork.ExecuteInTransactionAsync -> EF Core
// transaction on the Docker SQL Server 2022 AppDbContext) so the @link-instrumented
// tokens in TransactionBehavior.cs and UnitOfWork.cs emit the model trace:
//
//   BeginAttempt1, TransactionCreated, HandlerRunning, HandlerSucceeds,
//   CommitIssued, CommitConfirmed
//
// Modes:
//   healthy  — send TestCommand through IMediator; the full pipeline runs and
//              all six capture points fire. Expected: trace conforms.
//   corrupt  — negative control: drive IUnitOfWork.ExecuteInTransactionAsync
//              DIRECTLY (bypassing TransactionBehavior), so BeginAttempt1 is
//              never emitted. The trace starts at TransactionCreated, whose
//              model action requires txState "Opening" — the model's Init is
//              "Idle" — so the trace has no witness and is rejected (TL511).
//   commit-failure — failure-path conformance: the handler closes the
//              database connection, so the commit issued on the success
//              branch throws — the CommitAsync statement's FAULT capture
//              fires (CommitFaultObserved) instead of its complete
//              capture (CommitConfirmed). The unit of work's catch branch
//              rethrows, the exception escapes the pipeline (the
//              InfraExceptionsEscape routing), and the workload expects the
//              escape. Expected: trace conforms — a valid failure execution.
//   commit-ack-lost — lost-acknowledgement conformance (round-6 §2): the
//              commit statement APPLIES (the real commit lands via the
//              AckLostTransactionProxy) and then faults — the
//              acknowledgement is lost. The fault capture
//              (CommitFaultObserved) fires at the SAME bound statement
//              (the capture observes the statement's fault, not whether the
//              effects landed); the unit of work's catch preserves the
//              uncertainty — the record carries no TransactionStatus, the
//              CommitIssued fact and the Exception field. The workload
//              independently observes the database fact: the committed
//              effect SURVIVES the lost acknowledgement (the model's
//              Ambiguous world: effects landed, nothing confirmed).
//              Expected: trace conforms.
//   sql-retry — SQL Server transient retry conformance: the first attempt
//              flushes and throws TransientRetryException; the real SQL Server
//              execution strategy retries with fresh state and commits once.
//              Expected: two audit attempts (RolledBack then Committed), one
//              durable mutation, and a conforming terminal trace.
//   result-failure — unsuccessful-Result conformance: the handler performs
//              its mutation and flush, then returns an unsuccessful Result.
//              The unit of work's failure branch rolls back and records the
//              outcome; the branch's post-rollback log fires — the
//              RollbackConfirmed binding — and the failure Result propagates
//              through the pipeline unchanged. The handler completed but did
//              NOT succeed: the trace records HandlerCompleted (shared by
//              every outcome) followed by the rollback path, never
//              CommitIssued — a failing handler cannot produce a successful-
//              path observation. Expected: trace conforms.
//   result-failure-contradiction — negative control: the rolled-back execution
//              is followed by an independent committed observation. The model
//              has no witness for that incompatible hidden execution.
//              Expected: trace rejected (TL511).
//   audit-failure — audit-persistence-failure conformance (round-2 phase
//              5.1): the command mutates, the commit succeeds, and the
//              audit provider's persistence insert fails (a throwing
//              OnInsert hook — the container runs as root, so a read-only
//              directory would not fail the file provider's write). The
//              failure escapes at scope disposal; the workload independently
//              inspects the database (the committed effect persists) and
//              records both facts. Expected: trace conforms.
//   pre-cancelled — admission-boundary conformance (round-5 §2): the command
//              is sent through the real pipeline with an ALREADY-CANCELLED
//              request token. The transaction behavior's entry guard must
//              settle the request as Canceled without an attempt — no
//              transaction acquired, no handler executed, no record; the
//              terminal observation is CommandSettled NoRecord. Expected:
//              trace conforms (CancelBeforeEntry + CommandSettled).
//
// Single-threaded, sequential, deterministic. args[0] is the trace file
// (TraceRuntime.Complete); args[1] (optional) is the mode.
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Audit.Core;
using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Server.Core.AuthorAggregate;
using Server.Infrastructure.Services;
using Server.UseCases.Interfaces;
using Server.SharedKernel.DomainEvents;
using Server.SharedKernel.Persistence;
using Server.Infrastructure.Data;
using Server.SharedKernel.MediatR;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;
using Server.Web.Configurations;
using TlaLink.Runtime;

/// <summary>The traced command: a minimal ICommand&lt;string&gt; request.</summary>
public record TestCommand : ICommand<string>;

/// <summary>
/// The traced handler: performs one repository mutation inside the open
/// transaction (PV014 — the audit model's flush gate requires at least one
/// entity event before the handler's result), then succeeds, so the commit
/// path (result-recording -> commit) is exercised. In commit-failure mode
/// it closes the database connection first, so the commit throws and the
/// fault capture fires. In commit-ack-lost mode the handler is UNCHANGED
/// (the mutation flushes and succeeds); the injected fault rides the unit
/// of work's commit seam (the AckLostTransactionProxy + TraceUnitOfWork).
/// </summary>
public sealed class TestCommandHandler : ICommandHandler<TestCommand, string>
{
  private readonly AppDbContext _dbContext;

  public TestCommandHandler(AppDbContext dbContext) => _dbContext = dbContext;

  public async Task<Result<string>> Handle(TestCommand request, CancellationToken cancellationToken)
  {
    // PV014: a repository mutation auto-saves inside the open transaction —
    // the mutation plus its save is the audit model's FlushEntityEvents
    // (one mutation, one entity-event flush). SQL Server generates the
    // rowversion concurrency token store-side through the real AppDbContext.
    var author = new Author(Guid.NewGuid(), "trace-author", "traced", null);
    _dbContext.Authors.Add(author);
    await _dbContext.SaveChangesAsync(cancellationToken);

    if (Program.ResultFailureMode)
    {
      // The mutation above flushed inside the open transaction; the
      // unsuccessful Result authorizes the rollback, which discards it.
      return Result<string>.Invalid(new ErrorDetail("trace-failure", "The traced command failed deliberately."));
    }

    if (Program.RetryMode == "sql-retry" &&
        Interlocked.Increment(ref Program.RetryAttempts) == 1)
    {
      // ExceptionHandlingBehavior deliberately rethrows this transient
      // exception; the SQL Server execution strategy must replay the whole
      // attempt with fresh change-tracker state.
      throw new TransientRetryException("SQL Server trace transient failure");
    }

    return Result<string>.Success("trace");
  }
}

/// <summary>The traced query: a minimal IQuery&lt;string&gt; request.</summary>
public record TestQuery : IQuery<string>;

/// <summary>
/// The traced query's handler: produces the result WITHOUT a durable
/// mutation (the query transaction bypass — TransactionBehavior does not
/// wrap IQuery requests in a command transaction) and without an owned
/// transaction. The result status local feeds the model's query-result
/// capture (ConduitPipeline::QueryHandlerResultCaptured) — the query's
/// result moment, since the query path has no unit of work.
/// </summary>
public sealed class TestQueryHandler : IQueryHandler<TestQuery, string>
{
  public Task<Result<string>> Handle(TestQuery request, CancellationToken cancellationToken)
  {
    var result = Result<string>.Success("query-result");
    string observedQueryResultStatus = result.Status.ToString();
    return Task.FromResult(result);
  }
}

/// <summary>Fixed tenant context accessor — the repo's test pattern
/// (Server.IntegrationTests' TestMultiTenantContextAccessor); the Finbuckle
/// async-local accessor's context is read-only.</summary>
internal sealed class FixedMultiTenantContextAccessor : IMultiTenantContextAccessor
{
  public FixedMultiTenantContextAccessor(IMultiTenantContext context) => MultiTenantContext = context;

  public IMultiTenantContext MultiTenantContext { get; }
}

/// <summary>
/// Commit-boundary transaction proxy. In acknowledgement-loss mode the real
/// commit applies and then the acknowledgement is lost; in commit-failure
/// mode the commit itself faults without applying a durable commit.
/// </summary>
internal sealed class AckLostTransactionProxy : IDbContextTransaction
{
  private readonly IDbContextTransaction _inner;
  private readonly bool _loseAcknowledgement;

  public AckLostTransactionProxy(IDbContextTransaction inner, bool loseAcknowledgement)
  {
    _inner = inner;
    _loseAcknowledgement = loseAcknowledgement;
  }

  public Guid TransactionId => _inner.TransactionId;

  public bool SupportsSavepoints => _inner.SupportsSavepoints;

  public void Commit() => _inner.Commit();

  public async Task CommitAsync(CancellationToken cancellationToken)
  {
    if (_loseAcknowledgement)
    {
      await _inner.CommitAsync(cancellationToken);
      throw new IOException("commit acknowledgement lost (injected)");
    }

    await _inner.RollbackAsync(cancellationToken);
    throw new IOException("commit failed before durable acknowledgement (injected)");
  }

  public void Rollback() => _inner.Rollback();

  public Task RollbackAsync(CancellationToken cancellationToken) =>
      _inner.RollbackAsync(cancellationToken);

  public void CreateSavepoint(string name) => _inner.CreateSavepoint(name);

  public Task CreateSavepointAsync(string name, CancellationToken cancellationToken) =>
      _inner.CreateSavepointAsync(name, cancellationToken);

  public void RollbackToSavepoint(string name) => _inner.RollbackToSavepoint(name);

  public Task RollbackToSavepointAsync(string name, CancellationToken cancellationToken) =>
      _inner.RollbackToSavepointAsync(name, cancellationToken);

  public void ReleaseSavepoint(string name) => _inner.ReleaseSavepoint(name);

  public Task ReleaseSavepointAsync(string name, CancellationToken cancellationToken) =>
      _inner.ReleaseSavepointAsync(name, cancellationToken);

  public void Dispose() => _inner.Dispose();

  public ValueTask DisposeAsync() => _inner.DisposeAsync();
}

/// <summary>
/// The ack-lost unit of work (round-6 §2): the commit seam wraps the
/// attempt's transaction in the proxy, so the fault happens INSIDE the
/// bound statement — the capture points stay on the committing statement,
/// which is why the seam exists. The base implementation's statement is
/// what the captures observe; the override only substitutes the
/// transaction the statement addresses.
/// </summary>
internal sealed class TraceUnitOfWork : UnitOfWork
{
  public TraceUnitOfWork(AppDbContext dbContext, ILogger<UnitOfWork> logger)
    : base(dbContext, logger)
  {
  }

  protected override async Task CommitOwnedTransactionAsync(
      IDbContextTransaction transaction, CancellationToken cancellationToken)
  {
    await base.CommitOwnedTransactionAsync(
        new AckLostTransactionProxy(transaction, Program.CommitAcknowledgementLost), cancellationToken);
  }
}

internal static class Program
{
  /// <summary>Set from the workload mode before the pipeline runs.</summary>
  internal static bool CommitFailureMode;

  /// <summary>Distinguishes a lost acknowledgement from a failed commit.</summary>
  internal static bool CommitAcknowledgementLost;

  /// <summary>Set from the workload mode before the pipeline runs.</summary>
  internal static bool ResultFailureMode;

  /// <summary>Actual unsuccessful Result retained for terminal observation.</summary>
  internal static Result<string>? PropagatedFailureResult;

  /// <summary>SQL Server retry mode and its observed attempt count.</summary>
  internal static string RetryMode = "";
  internal static int RetryAttempts;

  static async Task Main(string[] args)
  {
    string mode = args.Length > 1 ? args[1] : "healthy";
    if (mode is not ("healthy" or "corrupt" or "missing-disposal" or "commit-failure" or "commit-ack-lost"
                     or "result-failure" or "result-failure-contradiction" or "audit-failure"
                     or "query" or "pre-cancelled" or "sql-retry"))
    {
      throw new ArgumentException(
          "Expected healthy, corrupt, missing-disposal, commit-failure, commit-ack-lost, result-failure, result-failure-contradiction, audit-failure, query, pre-cancelled or sql-retry workload mode.");
    }

    CommitFailureMode = mode == "commit-failure";
    CommitAcknowledgementLost = mode == "commit-ack-lost";
    ResultFailureMode = mode is "result-failure" or "result-failure-contradiction";
    PropagatedFailureResult = null;
    RetryMode = mode == "sql-retry" ? mode : "";
    RetryAttempts = 0;

    // TlaLink's generated capture project references the Windows reference
    // assembly. Select the Unix runtime implementation before the first SQL
    // connection, just as the server's own runtime asset selection does.
    const string SqlClientRuntime =
        "/workspace/App/Server/src/Server.Web/bin/Debug/net10.0/runtimes/unix/lib/net9.0/Microsoft.Data.SqlClient.dll";
    if (!File.Exists(SqlClientRuntime))
    {
      throw new FileNotFoundException("Unix Microsoft.Data.SqlClient runtime is missing", SqlClientRuntime);
    }
    File.Copy(SqlClientRuntime, Path.Combine(AppContext.BaseDirectory, "Microsoft.Data.SqlClient.dll"), overwrite: true);

    // Audit.NET: minimal file-log provider so UnitOfWork's
    // AuditScope.CreateAsync (EventType "DatabaseTransactionEvent") works.
    // Mirrors Server.Infrastructure/Data/AuditConfiguration.cs: file provider
    // + InsertOnEnd creation policy (the event is written at scope disposal —
    // the commit/rollback path sets its custom fields before then).
    string auditDirectory = Path.Combine(Path.GetTempPath(), "conduit-transaction-trace");
    Directory.CreateDirectory(auditDirectory);

    // Start clean: stages share the container's temp directory, and the
    // verification below asserts on the records THIS execution wrote.
    foreach (var stale in Directory.GetFiles(auditDirectory, "audit_*.json"))
    {
      File.Delete(stale);
    }
    if (mode == "audit-failure")
    {
      // Fault injection (round-2 phase 5.1): the provider's persistence
      // insert fails — the ACTUAL persistence operation throws, not an
      // omitted trace event. The container runs as root, so a read-only
      // directory would not block the file provider's write; the throwing
      // insert hook is the root-proof seam (the same Audit.NET mechanism
      // the unit tests use to observe inserts). Audit.NET does not catch
      // provider failures (SaveEventAsync propagates). Round-5 §3
      // containment: the disposal runs in the unit of work's finally, where
      // the secondary failure is logged — the committed Result stands and
      // the record is verifiably absent (the mode's containment assertion
      // below is the regression pin).
      Configuration.Setup()
          .Use(config => config.OnInsert(ev =>
          {
              if (AuditEvent.FromJson(ev.ToJson()).EventType == "DatabaseTransactionEvent")
              {
                  throw new IOException("audit persistence failed (injected)");
              }
          }))
          .WithCreationPolicy(EventCreationPolicy.InsertOnEnd);
    }
    else
    {
      Configuration.Setup()
          .UseFileLogProvider(config => config
              .Directory(auditDirectory)
              .FilenameBuilder(auditEvent =>
                  $"audit_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.json"))
          .WithCreationPolicy(EventCreationPolicy.InsertOnEnd);
    }

    // Every protocol trace uses the Docker SQL Server 2022 container. The
    // retry mode invokes the production AppDbContextExtensions helper, so a
    // disabled production retry configuration cannot be hidden by a separate
    // trace-only strategy. Other modes retain single-attempt controls.
    var databaseName = $"ConduitTrace{Guid.NewGuid():N}";
    var connectionString = $"Server=dev-dependencies-sqlserver-1,1433;Database={databaseName};User Id=sa;Password=YourStrong@Passw0rd;TrustServerCertificate=True;MultipleActiveResultSets=true";
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
      Args = [],
      EnvironmentName = Environments.Development,
      ContentRootPath = AppContext.BaseDirectory,
    });
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
      ["ConnectionStrings:DefaultConnection"] = connectionString,
      ["ConnectionStrings:TenantStoreConnection"] = connectionString,
    });
    builder.Services.AddServiceConfigs(NullLogger.Instance, builder);
    var services = builder.Services;
    var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
    if (mode == "sql-retry")
    {
      optionsBuilder.UseResilientSqlServer(connectionString);
    }
    else
    {
      optionsBuilder.UseSqlServer(connectionString);
    }
    var options = optionsBuilder.Options;

    // The handler's repository mutation is a multi-tenant entity change:
    // Finbuckle rejects a change without a tenant context. The Finbuckle
    // accessor's context is read-only, so use the repo's fixed-context
    // test pattern (Server.IntegrationTests TestMultiTenantContextAccessor).
    var tenantId = Guid.NewGuid().ToString();
    var multiTenantContextAccessor = new FixedMultiTenantContextAccessor(
        new MultiTenantContext<TenantInfo>(new TenantInfo(tenantId, "trace", "Trace")));
    var dbContext = new AppDbContext(multiTenantContextAccessor, options, dispatcher: null);
    // EnsureCreated creates the disposable SQL Server database and schema;
    // opening a connection first would fail because the database does not yet exist.
    await dbContext.Database.EnsureCreatedAsync();

    // Add only the workload's handlers to the production MediatR container.
    services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(typeof(TestCommand).Assembly));

    // Replace only declared trace infrastructure; all command-execution,
    // pipeline, identity and HTTP registrations come from production.
    services.RemoveAll<IMultiTenantContextAccessor>();
    services.AddScoped<IMultiTenantContextAccessor>(_ => multiTenantContextAccessor);

    // Reuse the production behavior types in their derived registration order.
    // MediatR 12.5 stores open behaviors in its own registration configuration;
    // closed descriptors alone are therefore not a complete pipeline list.
    var productionBehaviors = DeriveProductionBehaviorOrder(services);
    var knownBehaviorTypes = new[]
        {
          typeof(TracingBehavior<,>), typeof(LoggingBehavior<,>),
          typeof(TransactionBehavior<,>), typeof(ExceptionHandlingBehavior<,>),
        };
    var unresolvedBehaviors = productionBehaviors
        .Where(behavior => !knownBehaviorTypes.Any(candidate => candidate.FullName == behavior.FullName))
        .ToArray();
    if (unresolvedBehaviors.Length > 0)
    {
      throw new InvalidOperationException(
          "Unexpected production pipeline behavior: " +
          string.Join(", ", unresolvedBehaviors.Select(behavior => behavior.FullName)));
    }

    var orderedWorkloadBehaviors = productionBehaviors
        .Select(behavior => Array.Find(
            knownBehaviorTypes,
            candidate => candidate.FullName == behavior.FullName))
        .ToArray();
    if (orderedWorkloadBehaviors.Length != 4 || orderedWorkloadBehaviors.Any(behavior => behavior is null))
    {
      throw new InvalidOperationException(
          "The production behavior order did not resolve all four required behaviors.");
    }

    // The workload's requests (command + query) get the derived production
    // behavior order. Register each closed behavior exactly once.
    foreach (var (requestType, innerType) in new[]
             {
               (typeof(TestCommand), typeof(string)),
               (typeof(TestQuery), typeof(string)),
             })
    {
      var resultType = typeof(Result<>).MakeGenericType(innerType);
      var behaviorInterface = typeof(IPipelineBehavior<,>).MakeGenericType(requestType, resultType);
      foreach (var behaviorGenericType in orderedWorkloadBehaviors)
      {
        services.AddScoped(behaviorInterface, behaviorGenericType!.MakeGenericType(requestType, innerType));
      }
    }

    services.AddLogging(builder => builder.AddProvider(NullLoggerProvider.Instance));

    // Compile the adapter beside the instrumented coordinator so constructor
    // injection and the production interface registration share one type identity.
    // Ack-lost mode replaces the unit-of-work after the common production
    // registrations so its commit proxy remains active.
    services.RemoveAll<CommandRetryCoordinator>();
    services.AddScoped<CommandRetryCoordinator>();
    services.RemoveAll<IUnitOfWork>();
    services.AddScoped<IUnitOfWork, UnitOfWork>();
    services.RemoveAll<ICommandRetryCoordinator>();
    services.AddScoped<ICommandRetryCoordinator, CommandRetryCoordinatorAdapter>();
    if (mode == "commit-failure" || mode == "commit-ack-lost")
    {
      services.RemoveAll<IUnitOfWork>();
      services.AddScoped<IUnitOfWork, TraceUnitOfWork>();
    }

    using var serviceProvider = services.BuildServiceProvider();
    using var scope = serviceProvider.CreateScope();

    var resolvedCoordinator = scope.ServiceProvider.GetRequiredService<ICommandRetryCoordinator>();
    var coordinatorResolutionObserved = resolvedCoordinator.GetType().FullName;
    if (coordinatorResolutionObserved != "Server.Infrastructure.Data.CommandRetryCoordinatorAdapter")
    {
      throw new InvalidOperationException(
          $"Unexpected command coordinator: {resolvedCoordinator.GetType().AssemblyQualifiedName}");
    }

    Console.Error.WriteLine("TRACE-COORDINATOR-ASSEMBLY " + resolvedCoordinator.GetType().Assembly.Location);
    Console.Error.WriteLine("TRACE-COORDINATOR-METHOD " + resolvedCoordinator.GetType().GetMethod("ExecuteAsync")?.DeclaringType?.Assembly.Location);
    Console.Error.WriteLine("TRACE-COORDINATOR-TYPE " + resolvedCoordinator.GetType().AssemblyQualifiedName);
    Console.Error.WriteLine("TRACE-COORDINATOR-INTERFACE " + resolvedCoordinator.GetType().GetInterfaces().Select(type => type.AssemblyQualifiedName).ToArray().Length);
    var concreteCoordinatorType = typeof(CommandRetryCoordinator);
    Console.Error.WriteLine("TRACE-CONCRETE-COORDINATOR " + concreteCoordinatorType.AssemblyQualifiedName + " assembly=" + concreteCoordinatorType.Assembly.Location);
    Console.Error.WriteLine("TRACE-ADAPTER-CONSTRUCTOR " + resolvedCoordinator.GetType().GetConstructors().Single().GetParameters().Single().ParameterType.AssemblyQualifiedName);

    var resolvedTransactionBehaviors = scope.ServiceProvider
        .GetServices<IPipelineBehavior<TestCommand, Result<string>>>()
        .Select(behavior => behavior.GetType().AssemblyQualifiedName)
        .ToArray();
    if (resolvedTransactionBehaviors.Any(name => name is null || !name.Contains("Capture, Version=")))
    {
      throw new InvalidOperationException(
          "Non-instrumented transaction behavior resolved: " + string.Join(" | ", resolvedTransactionBehaviors));
    }

    // Temporary workload diagnostic: prove the Audit.NET provider is active
    // before entering the production pipeline, without replacing its output.
    // The audit-failure mode deliberately makes every insert throw, so the
    // diagnostic scope is skipped: its disposal is not the transaction scope
    // whose containment this workload is intended to test.
    if (mode != "audit-failure")
    {
      using (var diagnosticScope = await AuditScope.CreateAsync(
                 new AuditScopeOptions { EventType = "TraceProviderDiagnostic" }, CancellationToken.None))
      {
        diagnosticScope.SetCustomField("Mode", mode);
      }
    }

    var resolvedHandlers = scope.ServiceProvider.GetServices<IRequestHandler<TestCommand, Result<string>>>()
        .Select(handler => handler.GetType().AssemblyQualifiedName)
        .ToArray();
    Console.Error.WriteLine("TRACE-HANDLERS " + string.Join(" | ", resolvedHandlers));
    Console.Error.WriteLine("TRACE-BEHAVIORS " + string.Join(" | ", resolvedTransactionBehaviors));

    if (mode is "healthy" or "missing-disposal" or "sql-retry")
    {
      // The real pipeline: IMediator -> Tracing -> Logging -> Transaction
      // (TransactionBehavior delegates to the unit of work) ->
      // ExceptionHandling -> handler -> commit on Result.IsSuccess.
      var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
      var result = await mediator.Send(new TestCommand());
      if (!result.IsSuccess || result.Value != "trace")
      {
        throw new InvalidOperationException(
            $"Healthy trace run failed: IsSuccess={result.IsSuccess}, Status={result.Status}, " +
            $"Value={result.Value}, Errors={string.Join("; ", result.ErrorDetails.Select(e => e.ErrorMessage))}.");
      }

      // The request's terminal observation: the returned Result's status,
      // captured after Send completed — the actual request completion.
      // ConduitPipeline::RequestCompleted binds this statement; the recorded
      // terminal value must equal the pipeline's propagated result.
      string observedResultStatus = result.Status.ToString();
    }
    else if (mode == "corrupt")
    {
      // Corrupt control: bypass TransactionBehavior — the unit of work runs
      // directly, so BeginAttempt1 (the TransactionBehavior delegate call)
      // is never emitted and the trace has no model witness from Init.
      var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
      var result = await unitOfWork.ExecuteInTransactionAsync(
          cancellationToken => Task.FromResult(Result<string>.Success("trace")),
          CancellationToken.None);
      if (!result.IsSuccess || result.Value != "trace")
      {
        throw new InvalidOperationException(
            $"Corrupt control run failed: IsSuccess={result.IsSuccess}, Value={result.Value}.");
      }
    }
    else if (mode is "result-failure" or "result-failure-contradiction")
    {
      // Unsuccessful-Result mode: the handler's failure Result propagates
      // through the pipeline; the unit of work's failure branch rolls back
      // and records the outcome (the RollbackConfirmed binding fires at the
      // branch's post-rollback log). The workload asserts the failure
      // result survived the round trip — no commit, no exception escape.
      var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
      // Distinct local name: the pipeline model's SendCommandRequest binding
      // matches the LocalDeclarationStatement token
      // "var result = await mediator.Send(new TestCommand());" in
      // Program.Main, and two statements with the same text would be
      // ambiguous (SP001).
      var failureResult = await mediator.Send(new TestCommand());
      PropagatedFailureResult = failureResult;
      if (failureResult.IsSuccess)
      {
        throw new InvalidOperationException(
            "Result-failure mode: the pipeline reported success — expected the " +
            "handler's unsuccessful Result to propagate unchanged.");
      }
    }
    else if (mode == "query")
    {
      // Query-path conformance (round-2 phase 6.2): a real query through
      // the production MediatR pipeline. The required behaviors execute
      // (the entry observations record the order); the transaction behavior
      // does NOT open an owned command transaction (the observed
      // pass-through); the handler executes; the result propagates; the
      // request reaches its terminal observation. QueryDoesNotWrite remains
      // an explicit model assumption (no enforcement mechanism — the
      // workload's handler writes nothing, but nothing proves a query
      // handler cannot).
      var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
      var queryResult = await mediator.Send(new TestQuery());
      if (!queryResult.IsSuccess || queryResult.Value != "query-result")
      {
        throw new InvalidOperationException(
            $"Query trace run failed: IsSuccess={queryResult.IsSuccess}, Status={queryResult.Status}, " +
            $"Value={queryResult.Value}, Errors={string.Join("; ", queryResult.ErrorDetails.Select(e => e.ErrorMessage))}.");
      }

      // The query request's terminal observation: the returned Result's
      // status, captured after Send completed. ConduitPipeline::QueryRequestCompleted
      // binds this statement; the recorded terminal value must equal the
      // pipeline's propagated result.
      string observedQueryStatus = queryResult.Status.ToString();
    }
    else if (mode == "audit-failure")
    {
      // Audit-persistence-failure mode (round-2 phase 5.1): the command
      // mutates and the commit succeeds, but the audit provider's
      // persistence insert fails (the mode-conditional throwing provider
      // above — the actual operation fails, not an omitted trace event).
      // Audit.NET does not catch provider failures (SaveEventAsync
      // propagates). Round-5 §3 containment: the scope disposal runs in
      // the unit of work's finally, where a secondary failure is logged,
      // never propagated over the attempt's outcome — the caller receives
      // the committed Result and the record is verifiably absent.
      // (Defect world: await-using disposal sat after the try/catch and
      // replaced the outcome — the failure escaped the request.)
      var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
      bool escaped = false;
      try
      {
        await mediator.Send(new TestCommand());
      }
      catch (Exception)
      {
        escaped = true;
      }

      // Round-5 §3 — the containment assertion: the persistence failure is
      // logged at disposal, not propagated over the attempt's outcome.
      // Regression: against the await-using disposal (the defect world) the
      // failure escaped and this assertion fails.
      if (escaped)
      {
        throw new InvalidOperationException(
            "Audit-failure mode: the persistence failure escaped the unit of work — " +
            "round-5 containment requires it logged, not propagated over the committed outcome.");
      }

      // Independent database inspection AFTER the operation: the committed
      // effect persists even though audit persistence failed — a committed
      // transaction is not represented as rolled back merely because
      // auditing failed.
      var authorCount = await dbContext.Authors.CountAsync();
      string dbObservedOutcome = authorCount > 0 ? "Committed" : "Missing";

      // ConduitAudit::AuditPersistenceObserved binds the inspection facts
      // (the independent database outcome + the observed framework
      // behaviour — whether the provider failure escaped).
      if (dbObservedOutcome != "Committed")
      {
        throw new InvalidOperationException(
            "Audit-failure mode: the committed effect did not survive the " +
            "operation — the database outcome must be independently " +
            "observed as committed (the audit failure must not roll it " +
            "back). Author count: " + authorCount + ".");
      }
    }
    else if (mode == "pre-cancelled")
    {
      // Admission-boundary mode (round-5 §2): the request token is ALREADY
      // cancelled when the command is sent — the transaction behavior's entry
      // guard must settle the request as Canceled WITHOUT an attempt: no
      // transaction acquired, no handler executed, no outcome record. The
      // guard's return statement is the captured entry (CancelBeforeEntry);
      // the terminal observation (CommandSettled NoRecord, read back below)
      // is the trace's honest end.
      using var preCancelledCts = new CancellationTokenSource();
      await preCancelledCts.CancelAsync();
      var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
      var preCancelledResult = await mediator.Send(new TestCommand(), preCancelledCts.Token);
      if (preCancelledResult.Status != ResultStatus.Canceled)
      {
        throw new InvalidOperationException(
            $"Pre-cancelled mode: expected Canceled, got {preCancelledResult.Status} — " +
            "the admission guard must settle the already-cancelled request as " +
            "cancellation without an attempt.");
      }
    }
    else if (mode == "commit-ack-lost")
    {
      // Lost-acknowledgement mode: the handler mutates and flushes (the effects land in the open transaction) and succeeds;
      // the commit statement applies the real commit and then loses the
      // acknowledgement. The coordinator reconciles the durable journal and
      // returns the recovered successful Result. The workload must observe
      // that recovery rather than requiring the old exception-escape behavior.
      var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
      Result<string>? recoveredResult = null;
      try
      {
        recoveredResult = await mediator.Send(new TestCommand());
      }
      catch (Exception exception)
      {
        throw new InvalidOperationException(
            "Commit-ack-lost mode: the coordinator did not recover the durable outcome.", exception);
      }

      if (recoveredResult is null || !recoveredResult.IsSuccess)
      {
        throw new InvalidOperationException(
            "Commit-ack-lost mode: the recovered Result was not successful — " +
            $"status={recoveredResult?.Status.ToString() ?? "<null>"}.");
      }

      // The database fact: the real commit applied through the proxy — the
      // committed effect SURVIVES the lost acknowledgement (the model's
      // Ambiguous world: effects landed, nothing confirmed).
      var survivingAuthors = await dbContext.Authors.CountAsync();
      if (survivingAuthors == 0)
      {
        throw new InvalidOperationException(
            "Commit-ack-lost mode: the committed effect did not survive — the " +
            "proxy's real commit must have applied before the acknowledgement " +
            "was lost. Author count: " + survivingAuthors + ".");
      }
    }
    else
    {
      // Commit-failure mode: the handler closed the connection, so the
      // commit issued on the success branch throws. The unit of work's catch
      // branch rethrows — the exception escapes the pipeline (the
      // InfraExceptionsEscape routing). The escape IS the expected outcome:
      // the trace ends at CommitFaultObserved (the CommitAsync fault
      // capture), a valid failure execution.
      var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
      bool escaped = false;
      try
      {
        await mediator.Send(new TestCommand());
      }
      catch (Exception)
      {
        escaped = true;
      }

      if (!escaped)
      {
        throw new InvalidOperationException(
            "Commit-failure mode: the commit failure did not escape the pipeline — " +
            "expected the unit of work's catch branch to rethrow.");
      }
    }

    // Independent durable-state observation for the commit-fault worlds and
    // the incompatible hidden-outcome negative control. A second
    // context/connection reads the file-backed database after the pipeline
    // has returned; the declaration is the DurableCommitObserved trace
    // binding's capture point. The caller's record remains unclassified.
    if (mode is "commit-failure" or "commit-ack-lost" or "result-failure-contradiction")
    {
      await using var independentContext = new AppDbContext(
          new FixedMultiTenantContextAccessor(
              new MultiTenantContext<TenantInfo>(new TenantInfo(tenantId, "trace", "Trace"))),
          options, dispatcher: null);
      if (mode == "result-failure-contradiction")
      {
        // The model has already taken RollbackConfirmed. Commit a separate
        // hidden execution through this independent context, then read the
        // durable state back through the same context: the contradiction is a
        // real database observation, not an assigned trace value.
        var hiddenAuthor = new Author(Guid.NewGuid(), "hidden-trace-author", "hidden", null);
        independentContext.Authors.Add(hiddenAuthor);
        await independentContext.SaveChangesAsync(CancellationToken.None);
      }
      var durableAuthorCount = await independentContext.Authors.CountAsync();
      string durableDatabaseOutcome = durableAuthorCount > 0 ? "Committed" : "RolledBack";
      if (mode == "commit-ack-lost" && durableDatabaseOutcome != "Committed")
      {
        throw new InvalidOperationException(
            "Commit-ack-lost mode: independent observation did not confirm the committed effect.");
      }
      if (mode == "commit-failure" && durableDatabaseOutcome != "RolledBack")
      {
        throw new InvalidOperationException(
            "Commit-failure mode: independent observation did not confirm the rollback.");
      }
    }

    if (mode == "sql-retry")
    {
      // Confirmed commits do not pass through DurableCommitObserved, which
      // refines an Ambiguous pre-state. Read the durable effect independently
      // without assigning that binding to this different observation point.
      await using var independentContext = new AppDbContext(
          new FixedMultiTenantContextAccessor(
              new MultiTenantContext<TenantInfo>(new TenantInfo(tenantId, "trace", "Trace"))),
          options, dispatcher: null);
      var retryAuthorCount = await independentContext.Authors.CountAsync();
      if (retryAuthorCount != 1)
      {
        throw new InvalidOperationException(
            $"SQL Server retry mode: expected exactly one durable mutation after retry, found {retryAuthorCount}.");
      }
    }

    // The outcome record's persistence — verified against the ACTUAL file
    // provider output after the pipeline returned (the AuditScope was
    // disposed at the unit of work's lambda end; InsertOnEnd wrote the
    // record then). This is the ConduitAudit::WriteOutcomeRecord binding's
    // anchor: the recorded event fires only when the persisted record —
    // with the mode's expected TransactionStatus — is verifiably on disk
    // (or verifiably absent on the discard path). The stamp alone (the old
    // binding) was metadata preparation, not persistence.
    var auditRecordVerified = VerifyAuditOutcomeRecord(auditDirectory, ExpectedAuditStatus(mode));

    // The persisted outcome record's ACTUAL TransactionStatus — read back
    // after disposal, the honest terminal classification. Two bindings
    // capture this fact (per target): ConduitTransaction::CommandSettled
    // (the transaction's terminal cross-check against the settled outcome)
    // and ConduitAudit::WriteOutcomeRecord (the audit persistence outcome —
    // the observed evidence, not a mode-supplied expectation; the expected
    // status above belongs to the verification assertion).
    string persistedStatus = ReadPersistedTransactionStatus(auditDirectory);
    string commandResultStatus = ResultFailureMode ? PropagatedFailureResult!.Status.ToString() : persistedStatus;

    TraceRuntime.Complete(args[0]);
    if (mode == "missing-disposal") OmitDisposalEvents(args[0]);
    if (mode == "corrupt") OmitCoordinatorEvents(args[0]);

    // Terminal presence AND position — the correspondence claim's terminal
    // obligation is MECHANICALLY required, not merely matched (§7 gap 1,
    // round 4). TLMatch validates recorded prefixes: a workload that simply
    // omitted its terminal event would still conform. This read-back makes
    // the declared terminal observation part of every conformance stage:
    // the trace must contain the target's terminal event (CommandSettled /
    // RequestCompleted / QueryRequestCompleted / WriteOutcomeRecord) AND
    // END at it — or at the target's declared post-terminal observation —
    // or the workload fails; the terminal map is drift-guarded against the
    // workload's own bindings.json (round-4 review findings). Negative
    // control: omitting the terminal emission rejects with the named
    // diagnostic (round-4 evidence).
    RequireTerminalObservation(args[0], mode);
  }

  private static void OmitCoordinatorEvents(string tracePath)
  {
    var trace = JsonNode.Parse(File.ReadAllText(tracePath))?.AsObject()
        ?? throw new InvalidOperationException("trace is not a JSON object");
    if (trace["events"] is not JsonArray events)
      throw new InvalidOperationException("trace has no events array");

    var retained = events
        .Where(eventNode => eventNode?["step"]?.GetValue<string>() is not string step ||
            !step.StartsWith("ConduitTransaction::", StringComparison.Ordinal) ||
            step is "ConduitTransaction::HandlerCompleted" or
                "ConduitTransaction::HandlerOutcomeObserved" or
                "ConduitTransaction::CommitIssued" or
                "ConduitTransaction::CommitConfirmed" or
                "ConduitTransaction::DisposeTransaction" or
                "ConduitTransaction::CommandSettled")
        .Select(eventNode => eventNode!.AsObject())
        .ToArray();
    long next = 0;
    foreach (var eventObject in retained)
    {
      eventObject["sequence"] = ++next;
      eventObject["predecessors"] = next == 1
          ? new JsonArray()
          : new JsonArray(JsonValue.Create(next - 1));
      eventObject["causes"] = new JsonArray();
    }
    events.Clear();
    foreach (var eventObject in retained) events.Add(eventObject);
    trace["event_count"] = events.Count;
    File.WriteAllText(tracePath, trace.ToJsonString());
  }

  private static void OmitDisposalEvents(string tracePath)
  {
    var trace = JsonNode.Parse(File.ReadAllText(tracePath))?.AsObject()
        ?? throw new InvalidOperationException("trace is not a JSON object");
    if (trace["events"] is not JsonArray events)
      throw new InvalidOperationException("trace has no events array");

    var retained = events
        .Where(eventNode => eventNode?["step"]?.GetValue<string>() != "ConduitTransaction::DisposeTransaction")
        .Select(eventNode => eventNode!.AsObject())
        .ToArray();
    var predecessorsByEvent = new Dictionary<long, long[]>();
    foreach (var eventObject in retained)
    {
      predecessorsByEvent[eventObject["sequence"]!.GetValue<long>()] =
          eventObject["predecessors"]!.AsArray()!
              .Select(predecessor => predecessor!.GetValue<long>())
              .ToArray();
    }

    var operationLast = new Dictionary<string, long>();
    var threadLast = new Dictionary<long, long>();
    long next = 0;
    foreach (var eventObject in retained)
    {
      // Re-number after removing disposal, then recompute the causal graph
      // from TlaLink's operation and managed-thread identities. A linear
      // predecessor chain is not equivalent: removing an event can change
      // which earlier event caused each subsequent capture.
      var oldSequence = eventObject["sequence"]!.GetValue<long>();
      var operationKey = JsonSerializer.Serialize(new object?[]
      {
        eventObject["connection"], eventObject["actor"], eventObject["operation"], eventObject["entity"],
      });
      var thread = eventObject["thread"]!.GetValue<long>();
      var predecessors = new SortedSet<long>();
      if (operationLast.TryGetValue(operationKey, out var previousOperation))
      {
        predecessors.Add(previousOperation);
      }

      if (threadLast.TryGetValue(thread, out var previousThread))
      {
        predecessors.Add(previousThread);
      }

      predecessors.UnionWith(predecessorsByEvent[oldSequence]
          .Where(predecessor => predecessorsByEvent.ContainsKey(predecessor)));
      var newSequence = ++next;
      eventObject["sequence"] = newSequence;
      eventObject["predecessors"] = predecessors.Count == 0
          ? new JsonArray()
          : new JsonArray(predecessors.Select(predecessor => JsonValue.Create(predecessor)).ToArray());
      eventObject["causes"] = new JsonArray();
      operationLast[operationKey] = newSequence;
      threadLast[thread] = newSequence;
    }
    events.Clear();
    foreach (var eventObject in retained) events.Add(eventObject);
    trace["event_count"] = events.Count;
    File.WriteAllText(tracePath, trace.ToJsonString());
  }

  /// <summary>
  /// The required terminal observation per correspondence target — the
  /// terminal member of each target's declared required bindings
  /// (scope.json). The emitted steps are the fully-qualified binding steps
  /// ("Target::Step"), so the target is derived from the trace's own events,
  /// never assumed; the requirement is the target's declared terminal.
  ///
  /// Terminality is enforced in two positions (round-4 review findings):
  /// PRESENCE — the terminal must appear in the trace; and POSITION — the
  /// trace must END at the terminal, or at a binding declared as the
  /// target's post-terminal observation (ConduitAudit's independent database
  /// inspection, which follows the persistence outcome by design). A
  /// terminal mid-sequence does not establish that the correspondence
  /// claim's terminal is the attempt's closing word.
  ///
  /// The terminal map and the closing sets are copies of scope.json's
  /// declared structure; the bindings-consistency guard below verifies every
  /// entry against the workload's own generated bindings.json (written from
  /// the same scope), so a renamed or removed binding cannot drift silently.
  /// </summary>
  private static void RequireTerminalObservation(string tracePath, string mode)
  {
    using var document = JsonDocument.Parse(File.ReadAllText(tracePath));
    var root = document.RootElement;

    var emittedSteps = (root.GetProperty("events").EnumerateArray()
        .Select(e => e.GetProperty("step").GetString() ?? string.Empty)
        .ToList());

    if (emittedSteps.Count == 0)
    {
      throw new InvalidOperationException("Trace carries no events — no terminal to require.");
    }

    var target = emittedSteps[0].Split("::")[0];
    string[] requiredTerminals = target switch
    {
      "ConduitTransaction" => (mode == "commit-failure" || mode == "commit-ack-lost")
          ? ["ConduitTransaction::CommandSettled", "ConduitTransaction::DurableCommitObserved"]
          : ["ConduitTransaction::CommandSettled"],
      "ConduitPipeline" => mode == "query"
          ? ["ConduitPipeline::QueryRequestCompleted"]
          : ["ConduitPipeline::RequestCompleted"],
      "ConduitAudit" => ["ConduitAudit::WriteOutcomeRecord"],
      _ => throw new InvalidOperationException($"Unknown correspondence target '{target}'."),
    };

    // The bindings a trace may END at: the terminal itself, plus — for the
    // audit target — the post-terminal independent observation (the database
    // inspection that follows the persistence outcome by design). Every
    // other target closes at its terminal.
    string[] closingBindings = target switch
    {
      "ConduitTransaction" => ["ConduitTransaction::CommandSettled"],
      "ConduitAudit" => ["ConduitAudit::WriteOutcomeRecord", "ConduitAudit::AuditPersistenceObserved"],
      _ => requiredTerminals,
    };

    // Drift guard: every terminal and closing entry must be a real binding
    // step of the target in the workload's own bindings.json (the trace's
    // sibling generated/ directory — tlalink writes both from the same
    // scope). A renamed or removed binding fails here instead of drifting.
    var bindingsPath = Path.Combine(Path.GetDirectoryName(tracePath) ?? string.Empty, "generated", "bindings.json");
    if (File.Exists(bindingsPath))
    {
      using var bindingsDocument = JsonDocument.Parse(File.ReadAllText(bindingsPath));
      var targetBindings = bindingsDocument.RootElement.GetProperty("events").EnumerateArray()
          .Where(e => e.GetProperty("model").GetString() == target)
          .Select(e => e.GetProperty("step").GetString() ?? string.Empty)
          .ToHashSet();
      var unknown = requiredTerminals.Concat(closingBindings).Distinct()
          .Where(b => !targetBindings.Contains(b)).ToList();
      if (unknown.Count > 0)
      {
        throw new InvalidOperationException(
            $"Terminal/closing binding(s) {string.Join(", ", unknown)} are not bindings of '{target}' " +
            "in bindings.json — the terminal map has drifted from the workload's declared bindings.");
      }
    }

    var emitted = new HashSet<string>(emittedSteps);
    var missing = requiredTerminals.Where(t => !emitted.Contains(t)).ToList();
    if (missing.Count > 0)
    {
      throw new InvalidOperationException(
          $"Terminal observation(s) {string.Join(", ", missing)} absent from the trace — " +
          $"the correspondence claim requires the terminal ({target}); TLMatch validates " +
          "prefixes, so terminality is enforced here, not by the trace matcher.");
    }

    var lastStep = emittedSteps[^1];
    if (!closingBindings.Contains(lastStep))
    {
      throw new InvalidOperationException(
          $"Trace does not end at the terminal ({target}): the last step is '{lastStep}', " +
          $"expected one of {string.Join(", ", closingBindings)}.");
    }
  }

  /// <summary>
  /// The TransactionStatus the mode's DatabaseTransactionEvent must carry:
  /// the success paths record Committed; the failure-Result path records
  /// RolledBack; the commit-failure path's catch branch rolls back with the
  /// bounded cleanup token (D-X), which throws on the closed connection
  /// (verified: Microsoft.Data.Sqlite rollback on a closed connection raises
  /// InvalidOperationException) — the cleanup fails, so the record persists
  /// WITHOUT a TransactionStatus and with the Exception field (D-E's honest
  /// uncertain outcome; the pre-round-4 implementation reached the same
  /// observable state by never reaching Discard) — expected status null
  /// means "present, status absent". Round-6 §2: the commit-ack-lost path
  /// ALSO expects null — the commit issued and did not confirm: the record
  /// claims no classification whatever the cleanup did (the CommitIssued
  /// fact + the Exception field); the verification below pins the
  /// CommitIssued fact for both paths.
  /// </summary>
  internal static string? ExpectedAuditStatus(string mode) => mode switch
  {
    "healthy" or "corrupt" or "missing-disposal" or "sql-retry" => "Committed",
    "result-failure" or "result-failure-contradiction" => "RolledBack",
    "audit-failure" => "Missing",
    "commit-failure" => null,
    "commit-ack-lost" => null,
    // The query path: the transaction behavior passes through (no unit of
    // work), so no DatabaseTransactionEvent is written — the query opens no
    // transaction and records no outcome.
    "query" => "NoRecord",
    // The admission guard (round-5 §2): the already-cancelled request settles
    // without an attempt — no transaction, no handler, no record.
    "pre-cancelled" => "NoRecord",
    _ => throw new ArgumentException($"Unknown workload mode '{mode}'.", nameof(mode)),
  };

  /// <summary>
  /// Verifies the persisted DatabaseTransactionEvent record against the
  /// expected TransactionStatus. Reads every audit_*.json the file provider
  /// wrote (one event per file), finds the DatabaseTransactionEvent record
  /// (case-insensitive key matching — the serializer's naming policy is the
  /// provider's, not ours), and asserts:
  ///   - expected status null: exactly one record exists and carries no
  ///     TransactionStatus (the commit-failure mode's failed-cleanup path);
  ///   - otherwise: exactly one such record exists and its TransactionStatus
  ///     field equals the expected status.
  /// Returns a short summary for the trace evidence. Throws on any mismatch
  /// — the workload fails, and the trace stage with it.
  /// </summary>
  internal static string VerifyAuditOutcomeRecord(string auditDirectory, string? expectedStatus)
  {
    var files = Directory.GetFiles(auditDirectory, "audit_*.json").OrderBy(f => f, StringComparer.Ordinal).ToList();
    List<JsonElement> transactionRecords = [];
    int eventFileCount = 0;
    foreach (var file in files)
    {
      using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
      if (!TryFindAuditEvent(doc.RootElement, out JsonElement auditEvent))
      {
        continue;
      }

      eventFileCount++;
      string? eventType = FindStringProperty(auditEvent, "EventType");
      if (string.Equals(eventType, "DatabaseTransactionEvent", StringComparison.Ordinal))
      {
        transactionRecords.Add(auditEvent.Clone());
      }
    }

    if (expectedStatus == "Missing")
    {
      // The audit-persistence-failure mode: the provider's write failed at
      // scope disposal — no outcome record was persisted at all. Assert
      // exactly that: zero DatabaseTransactionEvent records.
      if (transactionRecords.Count != 0)
      {
        throw new InvalidOperationException(
            $"Expected NO DatabaseTransactionEvent record (the audit provider's " +
            $"persistence write failed), found {transactionRecords.Count} " +
            $"among {eventFileCount} audit events.");
      }

      return "audit persistence verified: no outcome record persisted (the provider's write failed)";
    }

    if (expectedStatus == "NoRecord")
    {
      // The query path: the transaction behavior passes through (no unit of
      // work), so no DatabaseTransactionEvent is written. Assert exactly
      // that: zero DatabaseTransactionEvent records.
      if (transactionRecords.Count != 0)
      {
        throw new InvalidOperationException(
            $"Expected NO DatabaseTransactionEvent record (the query opens no " +
            $"transaction), found {transactionRecords.Count} " +
            $"among {eventFileCount} audit events.");
      }

      return "audit verified: no outcome record (the query opens no transaction)";
    }

    if (expectedStatus is null)
    {
      // The commit-failure / commit-ack-lost modes: the record IS persisted
      // WITHOUT the TransactionStatus stamp — the unit of work's
      // commitIssued branch preserves the uncertainty (round-6 §2: the
      // commit issued and did not confirm; the cleanup's outcome does not
      // establish the commit's outcome), and the record carries the
      // CommitIssued fact + the Exception field. Assert exactly that: one
      // record, no TransactionStatus, CommitIssued='true'. (The
      // commit-failure fixture additionally fails the cleanup first — the
      // closed connection — but the observable record state is the same.)
      if (transactionRecords.Count != 1)
      {
        throw new InvalidOperationException(
            $"Expected one DatabaseTransactionEvent record without TransactionStatus " +
            $"(the uncertain-commit paths), found {transactionRecords.Count} " +
            $"among {eventFileCount} audit events.");
      }

      string? unexpectedStatus = FindCustomField(transactionRecords[0], "TransactionStatus");
      if (unexpectedStatus is not null)
      {
        throw new InvalidOperationException(
            $"Expected the record to carry NO TransactionStatus (the uncertain-commit " +
            $"paths preserve the uncertainty), found '{unexpectedStatus}'.");
      }

      // Round-6 §2 — the commit-issuance fact: both null-status paths
      // (commit-failure, commit-ack-lost) reached the commit phase, so the
      // record must carry the CommitIssued fact (the unit of work's
      // commitIssued branch). A record without it would mean the
      // classification was suppressed by a path the model does not offer.
      string? commitIssued = FindCustomField(transactionRecords[0], "CommitIssued");
      if (commitIssued != "true")
      {
        throw new InvalidOperationException(
            $"Expected the record to carry CommitIssued='true' (the commit phase was reached), " +
            $"found '{commitIssued ?? "<missing>"}'.");
      }

      return "audit record verified: present without TransactionStatus, CommitIssued=true";
    }

    if (Program.RetryMode == "sql-retry")
    {
      if (transactionRecords.Count != 2)
      {
        throw new InvalidOperationException(
            $"SQL Server retry mode expected two attempt records, found {transactionRecords.Count}.");
      }

      var statuses = transactionRecords
          .Select(record => FindCustomField(record, "TransactionStatus"))
          .ToArray();
      if (statuses[0] != "RolledBack" || statuses[1] != "Committed")
      {
        throw new InvalidOperationException(
            $"SQL Server retry mode expected RolledBack then Committed, found {string.Join(",", statuses)}.");
      }

      return "audit records verified: first attempt rolled back, retry committed";
    }

    if (transactionRecords.Count != 1)
    {
      throw new InvalidOperationException(
          $"Expected exactly one DatabaseTransactionEvent record, found {transactionRecords.Count} " +
          $"among {eventFileCount} audit events.");
    }

    JsonElement record = transactionRecords[0];
    string? actualStatus = FindCustomField(record, "TransactionStatus");
    if (!string.Equals(actualStatus, expectedStatus, StringComparison.Ordinal))
    {
      throw new InvalidOperationException(
          $"Persisted DatabaseTransactionEvent carries TransactionStatus='{actualStatus ?? "<missing>"}', " +
          $"expected '{expectedStatus}'.");
    }

    return $"audit record verified: TransactionStatus={expectedStatus} ({eventFileCount} event(s) total)";
  }

  /// <summary>Derives the pipeline-behavior order from the ACTUAL
  /// production registration: runs MediatrConfigs.AddMediatrConfigs against
  /// the given scratch ServiceCollection and reads the registered
  /// IPipelineBehavior&lt;,&gt; descriptors in registration order (DI
  /// preserves order; MediatR invokes first-registered outermost). The
  /// order is derived, not copied — a production registration change flows
  /// into the workload's own registration. The membership check carries
  /// the required-behaviors contract (the four behaviors); the ORDER comes
  /// from production, so reordering production is detected behaviourally
  /// (the trace records the altered order) while an omitted behavior fails
  /// here (registration-level rejection).</summary>
  private static Type[] DeriveProductionBehaviorOrder(IServiceCollection services)
  {
    var behaviorDescriptors = services
        .Where(d => d.ServiceType.IsGenericType &&
                    d.ServiceType.GetGenericTypeDefinition() == typeof(IPipelineBehavior<,>))
        .ToList();
    if (behaviorDescriptors.Count == 0)
    {
      throw new InvalidOperationException(
          "The production registration produced no pipeline behaviors — " +
          "MediatrConfigs.AddMediatrConfigs registered none.");
    }

    // One request type's descriptors, in registration order: take the
    // first request type's group (all request types share the order).
    var firstRequestType = behaviorDescriptors[0].ServiceType.GetGenericArguments()[0];
    var ordered = behaviorDescriptors
        .Where(d => d.ServiceType.GetGenericArguments()[0] == firstRequestType)
        .Select(d => d.ImplementationType!.GetGenericTypeDefinition())
        .ToArray();

    var requiredBehaviors = new[]
    {
      typeof(TracingBehavior<,>),
      typeof(LoggingBehavior<,>),
      typeof(TransactionBehavior<,>),
      typeof(ExceptionHandlingBehavior<,>),
    };
    // Membership by assembly-qualified name: the derived open generics and
    // the workload's typeof() must denote the same behaviors. (Reference
    // equality alone is insufficient here — the scratch registration's
    // closed generics can resolve to type identities that differ by load
    // context while denoting the same behaviors; FullName is the stable
    // identity for this check.)
    var orderedIdentities = ordered.Select(o => o.FullName).ToHashSet(StringComparer.Ordinal);
    var missing = requiredBehaviors.Where(r => !orderedIdentities.Contains(r.FullName)).ToArray();
    if (missing.Length > 0)
    {
      throw new InvalidOperationException(
          "The production registration is missing required behaviors: " +
          string.Join(", ", missing.Select(m => m.Name)) +
          ". Registered: " + string.Join(", ", ordered.Select(o => o.Name)) + ".");
    }

    return ordered;
  }

  /// <summary>Reads the persisted DatabaseTransactionEvent's
  /// TransactionStatus stamp — the honest terminal classification of the
  /// attempt: "Committed" or "RolledBack"; "Absent" when the record exists
  /// without a stamp (the commit-failure path — the catch branch's rollback
  /// threw before stamping); "NoRecord" when no event file carries a
  /// transaction record. Bound as ConduitTransaction::CommandSettled's
  /// captured value.</summary>
  internal static string ReadPersistedTransactionStatus(string auditDirectory)
  {
    // Retry modes write one record per attempt; the terminal observation is
    // the last persisted attempt, not the first attempt's rollback.
    var files = Directory.GetFiles(auditDirectory, "audit_*.json").OrderByDescending(f => f, StringComparer.Ordinal).ToList();
    foreach (var file in files)
    {
      using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
      if (!TryFindAuditEvent(doc.RootElement, out JsonElement auditEvent))
      {
        continue;
      }

      string? eventType = FindStringProperty(auditEvent, "EventType");
      if (string.Equals(eventType, "DatabaseTransactionEvent", StringComparison.Ordinal))
      {
        return FindCustomField(auditEvent, "TransactionStatus") ?? "Absent";
      }
    }

    return "NoRecord";
  }

  /// <summary>Finds the audit event object inside a file's JSON root (the
  /// provider serializes the event, possibly wrapped — walk to the object
  /// carrying an EventType-like property).</summary>
  private static bool TryFindAuditEvent(JsonElement root, out JsonElement auditEvent)
  {
    if (root.ValueKind == JsonValueKind.Object &&
        (FindStringProperty(root, "EventType") is not null || FindStringProperty(root, "eventType") is not null))
    {
      auditEvent = root;
      return true;
    }

    foreach (var property in root.EnumerateObject())
    {
      if (property.Value.ValueKind == JsonValueKind.Object && TryFindAuditEvent(property.Value, out auditEvent))
      {
        return true;
      }

      if (property.Value.ValueKind == JsonValueKind.Array)
      {
        foreach (var item in property.Value.EnumerateArray())
        {
          if (item.ValueKind == JsonValueKind.Object && TryFindAuditEvent(item, out auditEvent))
          {
            return true;
          }
        }
      }
    }

    auditEvent = default;
    return false;
  }

  private static string? FindStringProperty(JsonElement element, string name)
  {
    foreach (var property in element.EnumerateObject())
    {
      if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) &&
          property.Value.ValueKind == JsonValueKind.String)
      {
        return property.Value.GetString();
      }
    }

    return null;
  }

  /// <summary>
  /// Reads a custom field from a serialized audit event. Audit.NET's file
  /// provider (System.Text.Json adapter, verified with a scratch probe on
  /// 31.3.1) FLATTENS the scope's custom fields to the event's top level —
  /// {"EventType":…,"TransactionStatus":"Committed",…} — with no CustomFields
  /// wrapper. The wrapper form is kept as a fallback for other providers and
  /// serializers.
  /// </summary>
  private static string? FindCustomField(JsonElement auditEvent, string field)
  {
    // Top-level form (the file provider's actual output).
    foreach (var property in auditEvent.EnumerateObject())
    {
      if (string.Equals(property.Name, field, StringComparison.OrdinalIgnoreCase))
      {
        return property.Value.ValueKind == JsonValueKind.String
            ? property.Value.GetString()
            : property.Value.ToString();
      }
    }

    // Wrapped form (CustomFields dictionary), if a serializer keeps it.
    foreach (var property in auditEvent.EnumerateObject())
    {
      if (!string.Equals(property.Name, "CustomFields", StringComparison.OrdinalIgnoreCase) ||
          property.Value.ValueKind != JsonValueKind.Object)
      {
        continue;
      }

      foreach (var customField in property.Value.EnumerateObject())
      {
        if (string.Equals(customField.Name, field, StringComparison.OrdinalIgnoreCase))
        {
          return customField.Value.ValueKind == JsonValueKind.String
              ? customField.Value.GetString()
              : customField.Value.ToString();
        }
      }
    }

    return null;
  }
}
