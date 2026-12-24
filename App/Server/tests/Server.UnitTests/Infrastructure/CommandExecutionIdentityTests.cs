using Finbuckle.MultiTenant.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Server.Core.CommandExecutionAggregate;
using Server.Infrastructure.Data;
using Server.Infrastructure.Services;
using Server.SharedKernel.MediatR;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;
using Server.UseCases.Interfaces;
using AppTenantInfo = Server.Core.TenantInfoAggregate.TenantInfo;

namespace Server.UnitTests.Infrastructure;

/// <summary>Regression controls for external logical identity and admitted payload snapshots.</summary>
public class CommandExecutionIdentityTests
{
  [Fact]
  public void SuppliedIdempotencyKey_IsTheLogicalCommandIdentity()
  {
    var commandId = Guid.NewGuid();
    var httpContext = new DefaultHttpContext();
    httpContext.Request.Headers[CommandExecutionContext.IdentityHeaderName] = commandId.ToString();
    var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
    httpContextAccessor.HttpContext.Returns(httpContext);
    var userContext = Substitute.For<IUserContext>();
    userContext.GetCurrentUserId().Returns(Guid.NewGuid());
    userContext.GetCorrelationId().Returns("correlation");
    var factory = new CommandExecutionContextFactory(
        Substitute.For<Finbuckle.MultiTenant.Abstractions.IMultiTenantContextAccessor>(),
        userContext,
        httpContextAccessor);
    var request = new PreTenantTestCommand("payload");

    var first = factory.Create(request);
    var second = factory.Create(request);

    first.CommandId.ShouldBe(commandId);
    second.CommandId.ShouldBe(commandId);
    second.RequestId.ShouldNotBe(first.RequestId);
    first.PayloadFingerprint.ShouldBe(second.PayloadFingerprint);
  }

  [Fact]
  public void MissingIdempotencyKey_CreatesANewLogicalCommandWithoutClaimingDeduplication()
  {
    var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
    httpContextAccessor.HttpContext.Returns(new DefaultHttpContext());
    var userContext = Substitute.For<IUserContext>();
    userContext.GetCurrentUserId().Returns(Guid.NewGuid());
    userContext.GetCorrelationId().Returns("correlation");
    var factory = new CommandExecutionContextFactory(
        Substitute.For<Finbuckle.MultiTenant.Abstractions.IMultiTenantContextAccessor>(),
        userContext,
        httpContextAccessor);
    var request = new PreTenantTestCommand("payload");

    var first = factory.Create(request);
    var second = factory.Create(request);

    first.CommandId.ShouldNotBe(second.CommandId);
  }

  [Theory]
  [InlineData("")]
  [InlineData("not-a-guid")]
  [InlineData("00000000-0000-0000-0000-000000000000")]
  public void InvalidIdempotencyKey_IsRejected(string headerValue)
  {
    var httpContext = new DefaultHttpContext();
    httpContext.Request.Headers[CommandExecutionContext.IdentityHeaderName] = headerValue;
    var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
    httpContextAccessor.HttpContext.Returns(httpContext);
    var userContext = Substitute.For<IUserContext>();
    userContext.GetCurrentUserId().Returns(Guid.NewGuid());
    userContext.GetCorrelationId().Returns("correlation");
    var factory = new CommandExecutionContextFactory(
        Substitute.For<Finbuckle.MultiTenant.Abstractions.IMultiTenantContextAccessor>(),
        userContext,
        httpContextAccessor);

    Should.Throw<InvalidOperationException>(() => factory.Create(new PreTenantTestCommand("payload")));
  }

  [Fact]
  public void RequestSnapshot_DoesNotChangeWhenTheAdmittedObjectIsMutated()
  {
    var request = new PreTenantTestCommand("original");
    var payload = CommandRequestSnapshot.Serialize(request);

    request.Value = "changed by the first handler";
    var attemptRequest = CommandRequestSnapshot.Deserialize<PreTenantTestCommand>(payload);

    attemptRequest.Value.ShouldBe("original");
  }

  [Theory]
  [InlineData(CommandExecutionState.Reserved)]
  [InlineData(CommandExecutionState.Uncertain)]
  public async Task ExistingJournalRecord_ValidatesPrincipalAndPayloadBeforeStateRecovery(
      CommandExecutionState state)
  {
    var command = NewCommand();
    var record = NewRecord(command, state);
    var coordinator = new CommandRetryCoordinator(
        new SingleScopeServiceScopeFactory(record),
        NullLogger<CommandRetryCoordinator>.Instance);

    var wrongPrincipal = await coordinator.ExecuteAsync<string>(
        command with { PrincipalId = "different-principal" },
        (_, _) => throw new InvalidOperationException("the handler must not run"),
        CancellationToken.None);
    var wrongPayload = await coordinator.ExecuteAsync<string>(
        command with { PayloadFingerprint = "different-payload" },
        (_, _) => throw new InvalidOperationException("the handler must not run"),
        CancellationToken.None);

    wrongPrincipal.Status.ShouldBe(ResultStatus.Forbidden);
    wrongPrincipal.ErrorDetails.Single().Identifier.ShouldBe("commandPrincipal");
    wrongPayload.Status.ShouldBe(ResultStatus.Conflict);
    wrongPayload.ErrorDetails.Single().Identifier.ShouldBe("commandIdentity");
  }

  [Fact]
  public async Task CallerCancellationDuringReservationPolling_IsPropagated()
  {
    var command = NewCommand();
    var record = NewRecord(command, CommandExecutionState.Reserved);
    using var callerCancellation = new CancellationTokenSource();
    var scopeFactory = new CancellingReservedScopeFactory(callerCancellation, record);
    var coordinator = new CommandRetryCoordinator(
        scopeFactory,
        NullLogger<CommandRetryCoordinator>.Instance)
    {
      ReconciliationTimeout = TimeSpan.FromSeconds(30),
    };

    await Should.ThrowAsync<OperationCanceledException>(() => coordinator.ExecuteAsync<string>(
        command,
        (_, _) => throw new InvalidOperationException("the handler must not run"),
        callerCancellation.Token));

    scopeFactory.ScopeCount.ShouldBeGreaterThan(1);
  }

  [Fact]
  public async Task ReconciliationTimeout_IsIndependentOfCallerCancellation()
  {
    var command = NewCommand();
    var record = NewRecord(command, CommandExecutionState.Committed);
    record.ResultJson = CommandResultSerializer.Serialize(Result<string>.Success("recovered"));
    using var callerCancellation = new CancellationTokenSource();
    var scopeFactory = new CancellingCommittedScopeFactory(callerCancellation, record);
    var coordinator = new CommandRetryCoordinator(
        scopeFactory,
        NullLogger<CommandRetryCoordinator>.Instance)
    {
      ReconciliationTimeout = TimeSpan.FromSeconds(2),
    };

    var result = await coordinator.ExecuteAsync<string>(
        command,
        (_, _) => throw new InvalidOperationException("the handler must not run"),
        callerCancellation.Token);

    result.Status.ShouldBe(ResultStatus.Ok);
    result.Value.ShouldBe("recovered");
    scopeFactory.ScopeCount.ShouldBe(2);
  }

  [Fact]
  public async Task ReconciliationTimeout_BoundsNonCooperativeScopeCreation()
  {
    var command = NewCommand();
    var record = NewRecord(command, CommandExecutionState.Reserved);
    using var scopeRelease = new ManualResetEventSlim(false);
    var scopeFactory = new BlockingScopeFactory(scopeRelease, record);
    var coordinator = new CommandRetryCoordinator(
        scopeFactory,
        NullLogger<CommandRetryCoordinator>.Instance)
    {
      ReconciliationTimeout = TimeSpan.FromMilliseconds(50),
    };

    try
    {
      var result = await coordinator.ExecuteAsync<string>(
          command,
          (_, _) => throw new InvalidOperationException("the handler must not run"),
          CancellationToken.None);

      result.Status.ShouldBe(ResultStatus.Unavailable);
      scopeFactory.CreateCount.ShouldBe(2);
    }
    finally
    {
      scopeRelease.Set();
    }
  }

  private static CommandExecutionContext NewCommand() =>
      new()
      {
        CommandId = Guid.NewGuid(),
        CommandType = "test-command",
        PayloadFingerprint = "payload",
        TenantId = "tenant",
        PrincipalId = "principal",
      };

  private static CommandExecutionRecord NewRecord(
      CommandExecutionContext command,
      CommandExecutionState state) =>
      new()
      {
        CommandId = command.CommandId,
        TenantId = command.TenantId,
        CommandType = command.CommandType,
        PayloadFingerprint = command.PayloadFingerprint,
        PrincipalId = command.PrincipalId,
        State = state,
      };

  private sealed class CancellingReservedScopeFactory(
      CancellationTokenSource callerCancellation,
      CommandExecutionRecord record) : IServiceScopeFactory
  {
    private readonly SingleScopeServiceScopeFactory _inner = new(record);
    private int _scopeCount;

    public int ScopeCount => _scopeCount;

    public IServiceScope CreateScope() => CreateAsyncScope();

    public IServiceScope CreateAsyncScope()
    {
      _scopeCount++;
      var scope = _inner.CreateAsyncScope();
      return _scopeCount == 2
          ? new CancelOnDisposeScope(scope, callerCancellation)
          : scope;
    }
  }

  private sealed class CancelOnDisposeScope(
      IServiceScope inner,
      CancellationTokenSource cancellation) : IServiceScope, IAsyncDisposable
  {
    public IServiceProvider ServiceProvider => inner.ServiceProvider;

    public void Dispose()
    {
      inner.Dispose();
      cancellation.Cancel();
    }

    public ValueTask DisposeAsync()
    {
      Dispose();
      return ValueTask.CompletedTask;
    }
  }

  private sealed class CancellingCommittedScopeFactory(
      CancellationTokenSource callerCancellation,
      CommandExecutionRecord record) : IServiceScopeFactory
  {
    private readonly SingleScopeServiceScopeFactory _inner = new(record);

    public int ScopeCount { get; private set; }

    public IServiceScope CreateScope() => CreateAsyncScope();

    public IServiceScope CreateAsyncScope()
    {
      ScopeCount++;
      callerCancellation.Cancel();
      return _inner.CreateAsyncScope();
    }
  }

  private sealed class BlockingScopeFactory(
      ManualResetEventSlim scopeRelease,
      CommandExecutionRecord record) : IServiceScopeFactory
  {
    private readonly SingleScopeServiceScopeFactory _inner = new(record);
    private int _createCount;

    public int CreateCount => _createCount;

    public IServiceScope CreateScope()
    {
      _createCount++;
      if (_createCount > 1)
      {
        scopeRelease.Wait(TimeSpan.FromSeconds(5));
      }

      return _inner.CreateScope();
    }
  }

  private sealed class SingleScopeServiceScopeFactory(CommandExecutionRecord record) : IServiceScopeFactory
  {
    public IServiceScope CreateScope() => CreateAsyncScope();

    public IServiceScope CreateAsyncScope()
    {
      var options = new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlite($"DataSource=file:command-identity-{Guid.NewGuid()};Mode=Memory;Cache=Shared")
        .Options;
      var tenantAccessor = Substitute.For<IMultiTenantContextAccessor<AppTenantInfo>>();
      var tenantContext = new MultiTenantContext<AppTenantInfo>(
        new AppTenantInfo("tenant", "tenant", "Identity Test"));
      tenantAccessor.MultiTenantContext.Returns(tenantContext);
      ((IMultiTenantContextAccessor)tenantAccessor).MultiTenantContext.Returns(tenantContext);
      var context = new AppDbContext(tenantAccessor, options, dispatcher: null);
      context.Database.OpenConnection();
      context.Database.EnsureCreated();
      context.CommandExecutionRecords.Add(record);
      context.SaveChanges();
      var services = new ServiceCollection();
      services.AddSingleton(context);
      var provider = services.BuildServiceProvider();
      return provider.CreateAsyncScope();
    }
  }

  private sealed class PreTenantTestCommand(string value) : ICommand<string>, IPreTenantCommand
  {
    public string Value { get; set; } = value;
  }
}
