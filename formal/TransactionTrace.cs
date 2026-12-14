// TransactionTrace — the TlaLink trace workload for TransactionProtocol.tla.
//
// Drives ONE real Conduit command execution through the real MediatR
// pipeline (Tracing, Logging, Transaction, ExceptionHandling behaviors over
// TransactionBehavior -> UnitOfWork.ExecuteInTransactionAsync -> EF Core
// transaction on an in-memory SQLite AppDbContext) so the @link-instrumented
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
//              fires (CommitFailsBeforeCommit) instead of its complete
//              capture (CommitConfirmed). The unit of work's catch branch
//              rethrows, the exception escapes the pipeline (the
//              InfraExceptionsEscape routing), and the workload expects the
//              escape. Expected: trace conforms — a valid failure execution.
//
// Single-threaded, sequential, deterministic. args[0] is the trace file
// (TraceRuntime.Complete); args[1] (optional) is the mode.
using System.Runtime.InteropServices;
using Audit.Core;
using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Server.Core.AuthorAggregate;
using Server.SharedKernel.DomainEvents;
using Server.SharedKernel.Persistence;
using Server.Infrastructure.Data;
using Server.SharedKernel.MediatR;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;
using TlaLink.Runtime;

/// <summary>The traced command: a minimal ICommand&lt;string&gt; request.</summary>
public record TestCommand : ICommand<string>;

/// <summary>
/// The traced handler: performs one repository mutation inside the open
/// transaction (PV014 — the audit model's flush gate requires at least one
/// entity event before the handler's result), then succeeds, so the commit
/// path (result-recording -> commit) is exercised. In commit-failure mode
/// it closes the database connection first, so the commit throws and the
/// fault capture fires.
/// </summary>
public sealed class TestCommandHandler : ICommandHandler<TestCommand, string>
{
  private readonly AppDbContext _dbContext;

  public TestCommandHandler(AppDbContext dbContext) => _dbContext = dbContext;

  public async Task<Result<string>> Handle(TestCommand request, CancellationToken cancellationToken)
  {
    // PV014: a repository mutation auto-saves inside the open transaction —
    // the mutation plus its save is the audit model's FlushEntityEvents
    // (one mutation, one entity-event flush). ChangeCheck is the
    // rowversion concurrency token: SQL Server generates it store-side;
    // SQLite has no store generation, so the workload seeds it.
    var author = new Author(Guid.NewGuid(), "trace-author", "traced", null);
    author.ChangeCheck = new byte[] { 1 };
    _dbContext.Authors.Add(author);
    _dbContext.Entry(author).Property(nameof(EntityBase.ChangeCheck)).IsModified = true;
    await _dbContext.SaveChangesAsync(cancellationToken);

    if (Program.CommitFailureMode)
    {
      // Close the physical connection the transaction was opened on — the
      // commit issued on the success branch throws on the closed connection
      // (the failure-path capture, CommitFailsBeforeCommit at the CommitAsync
      // fault point, is the one that fires). EF's own CloseConnectionAsync
      // is not enough: the execution strategy may simply reopen the
      // connection, so close the one the transaction holds.
      _dbContext.Database.GetDbConnection().Close();
    }

    return Result<string>.Success("trace");
  }
}

/// <summary>
/// Trace scaffolding: the workload's SQLite database has no store-side
/// rowversion generation, so the rowversion concurrency token the real app
/// gets from SQL Server (ChangeCheck, IsRowVersion in AppDbContext's model)
/// would insert NULL and violate the NOT NULL column. The derived context
/// makes the property value-generated-never for the trace (the handler
/// seeds the value); model, pipeline, transaction and save pipeline are the
/// real AppDbContext's.
/// </summary>
internal sealed class TraceAppDbContext : AppDbContext
{
  public TraceAppDbContext(
    IMultiTenantContextAccessor multiTenantContextAccessor,
    DbContextOptions<AppDbContext> options,
    IDomainEventDispatcher? dispatcher)
    : base(multiTenantContextAccessor, options, dispatcher) { }

  protected override void OnModelCreating(ModelBuilder modelBuilder)
  {
    base.OnModelCreating(modelBuilder);
    modelBuilder.Entity<Author>().Property(a => a.ChangeCheck).ValueGeneratedNever();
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

internal static class Program
{
  /// <summary>Set from the workload mode before the pipeline runs.</summary>
  internal static bool CommitFailureMode;

  static async Task Main(string[] args)
  {
    string mode = args.Length > 1 ? args[1] : "healthy";
    if (mode is not ("healthy" or "corrupt" or "commit-failure"))
    {
      throw new ArgumentException("Expected healthy, corrupt or commit-failure workload mode.");
    }

    CommitFailureMode = mode == "commit-failure";

    // Microsoft.Data.Sqlite resolves its native library from the app
    // directory; the generated capture project has no NuGet runtime assets,
    // so stage the shared framework's linux-x64 native next to the workload
    // before the first SQLite call. (Container-stable workspace path.)
    const string NativeSource =
        "/workspace/App/Server/src/Server.Web/bin/Debug/net10.0/runtimes/linux-x64/native/libe_sqlite3.so";
    if (!File.Exists(NativeSource))
    {
      throw new FileNotFoundException(
          "libe_sqlite3.so not found at " + NativeSource +
          " — run the server build and keep the workload's native path in sync.", NativeSource);
    }

    string nativeTarget = Path.Combine(AppContext.BaseDirectory, "libe_sqlite3.so");
    if (!File.Exists(nativeTarget))
    {
      File.Copy(NativeSource, nativeTarget);
    }

    // Audit.NET: minimal file-log provider so UnitOfWork's
    // AuditScope.CreateAsync (EventType "DatabaseTransactionEvent") works.
    // Mirrors Server.Infrastructure/Data/AuditConfiguration.cs: file provider
    // + InsertOnEnd creation policy (the event is written at scope disposal —
    // the commit/rollback path sets its custom fields before then).
    string auditDirectory = Path.Combine(Path.GetTempPath(), "conduit-transaction-trace");
    Directory.CreateDirectory(auditDirectory);
    Configuration.Setup()
        .UseFileLogProvider(config => config
            .Directory(auditDirectory)
            .FilenameBuilder(auditEvent =>
                $"audit_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.json"))
        .WithCreationPolicy(EventCreationPolicy.InsertOnEnd);

    // AppDbContext — the proven recipe from
    // App/Server/tests/Server.UnitTests/Infrastructure/UnitOfWorkTests.cs
    // CreateTestUnitOfWorkAsync: in-memory SQLite, Finbuckle accessor,
    // null domain-event dispatcher, open connection + EnsureCreated.
    var options = new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlite("DataSource=:memory:")
        .Options;
    // The handler's repository mutation is a multi-tenant entity change:
    // Finbuckle rejects a change without a tenant context. The Finbuckle
    // accessor's context is read-only, so use the repo's fixed-context
    // test pattern (Server.IntegrationTests TestMultiTenantContextAccessor).
    var multiTenantContextAccessor = new FixedMultiTenantContextAccessor(
        new MultiTenantContext<TenantInfo>(new TenantInfo(Guid.NewGuid().ToString(), "trace", "Trace")));
    var dbContext = new TraceAppDbContext(multiTenantContextAccessor, options, dispatcher: null);
    await dbContext.Database.OpenConnectionAsync();
    await dbContext.Database.EnsureCreatedAsync();

    var services = new ServiceCollection();

    // Real MediatR registration: handlers discovered from the workload
    // assembly (TestCommand + TestCommandHandler), exactly as MediatrConfigs
    // does for the server assemblies.
    services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(typeof(TestCommand).Assembly));

    // The four pipeline behaviors for TestCommand, closed generics, in
    // MediatrConfigs registration order (Tracing, Logging, Transaction,
    // ExceptionHandling — MediatR reverses DI order, first-registered is
    // outermost).
    var requestType = typeof(TestCommand);
    var innerType = typeof(string);
    var resultType = typeof(Result<string>);
    var behaviorInterface = typeof(IPipelineBehavior<,>).MakeGenericType(requestType, resultType);
    foreach (var behaviorGenericType in new[]
             {
               typeof(TracingBehavior<,>),
               typeof(LoggingBehavior<,>),
               typeof(TransactionBehavior<,>),
               typeof(ExceptionHandlingBehavior<,>),
             })
    {
      services.AddScoped(behaviorInterface, behaviorGenericType.MakeGenericType(requestType, innerType));
    }

    services.AddLogging(builder => builder.AddProvider(NullLoggerProvider.Instance));
    services.AddScoped<IUnitOfWork, UnitOfWork>();
    services.AddScoped<AppDbContext>(_ => dbContext);

    using var serviceProvider = services.BuildServiceProvider();
    using var scope = serviceProvider.CreateScope();

    if (mode == "healthy")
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
    else
    {
      // Commit-failure mode: the handler closed the connection, so the
      // commit issued on the success branch throws. The unit of work's catch
      // branch rethrows — the exception escapes the pipeline (the
      // InfraExceptionsEscape routing). The escape IS the expected outcome:
      // the trace ends at CommitFailsBeforeCommit (the CommitAsync fault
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

    TraceRuntime.Complete(args[0]);
  }
}