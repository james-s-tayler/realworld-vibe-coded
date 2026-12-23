using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Server.SharedKernel.MediatR;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;

namespace Server.UnitTests;

/// <summary>Tests the admission boundary of the journaled command pipeline.</summary>
public class TransactionBehaviorTests
{
  private readonly ICommandExecutionContextFactory _contextFactory = Substitute.For<ICommandExecutionContextFactory>();
  private readonly ICommandRetryCoordinator _coordinator = Substitute.For<ICommandRetryCoordinator>();

  [Fact]
  public async Task Handle_WithQuery_PassesThroughWithoutCoordinator()
  {
    var behavior = new TransactionBehavior<TestQuery, string>(
        Substitute.For<IUnitOfWork>(),
        NullLogger<TransactionBehavior<TestQuery, string>>.Instance);
    var expected = Result<string>.Success("query");

    var result = await behavior.Handle(new TestQuery(), _ => Task.FromResult(expected), TestContext.Current.CancellationToken);

    result.ShouldBe(expected);
    await _coordinator.DidNotReceiveWithAnyArgs().ExecuteAsync<TestQuery, string>(
        Arg.Any<TestQuery>(),
        Arg.Any<CommandExecutionContext>(),
        Arg.Any<Func<IServiceProvider, RequestHandlerDelegate<Result<string>>>>(),
        Arg.Any<CancellationToken>());
  }

  [Fact]
  public async Task Handle_WithPreCancelledCommand_DoesNotAdmitOrInvokeHandler()
  {
    var behavior = CreateBehavior<TestCommand>();
    var handlerInvoked = false;
    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();

    var result = await behavior.Handle(
        new TestCommand(),
        _ =>
        {
          handlerInvoked = true;
          return Task.FromResult(Result<string>.Success("unexpected"));
        },
        cts.Token);

    result.Status.ShouldBe(ResultStatus.Canceled);
    result.ErrorDetails.ShouldContain(error => error.Identifier == "cancellationProvenance");
    handlerInvoked.ShouldBeFalse();
    _contextFactory.DidNotReceiveWithAnyArgs().Create(Arg.Any<TestCommand>());
    await _coordinator.DidNotReceiveWithAnyArgs().ExecuteAsync<TestCommand, string>(
        Arg.Any<TestCommand>(),
        Arg.Any<CommandExecutionContext>(),
        Arg.Any<Func<IServiceProvider, RequestHandlerDelegate<Result<string>>>>(),
        Arg.Any<CancellationToken>());
  }

  [Fact]
  public async Task Handle_WithCommand_UsesFreshScopeHandlerFactory()
  {
    var behavior = CreateBehavior<TestCommand>();
    var command = new TestCommand();
    var identity = new CommandExecutionContext
    {
      CommandType = typeof(TestCommand).FullName!,
      PayloadFingerprint = "payload",
      TenantId = "tenant",
      PrincipalId = "principal",
    };
    _contextFactory.Create(command).Returns(identity);
    var expected = Result<string>.Success("ok");
    _coordinator.ExecuteAsync<TestCommand, string>(
            command,
            identity,
            Arg.Any<Func<IServiceProvider, RequestHandlerDelegate<Result<string>>>>(),
            Arg.Any<CancellationToken>())
        .Returns(async call =>
        {
          var factory = call.Arg<Func<IServiceProvider, RequestHandlerDelegate<Result<string>>>>();
          var handler = new TestHandler(expected);
          var mediator = Substitute.For<IMediator>();
          mediator.Send(Arg.Any<IResultRequest<string>>(), Arg.Any<CancellationToken>())
              .Returns(call => handler.Handle((TestCommand)call.Arg<IResultRequest<string>>(), call.Arg<CancellationToken>()));

          await using var services = new ServiceCollection()
              .AddSingleton(handler)
              .AddSingleton(mediator)
              .AddSingleton(new CommandExecutionAttemptContext())
              .BuildServiceProvider();
          return await factory(services)(TestContext.Current.CancellationToken);
        });

    var result = await behavior.Handle(
        command,
        _ => Task.FromResult(Result<string>.Error(new ErrorDetail("unused", "unused"))),
        TestContext.Current.CancellationToken);

    result.ShouldBe(expected);
    await _coordinator.Received(1).ExecuteAsync<TestCommand, string>(
        command, identity, Arg.Any<Func<IServiceProvider, RequestHandlerDelegate<Result<string>>>>(), TestContext.Current.CancellationToken);
  }

  [Fact]
  public async Task Handle_WithCommand_UsesTheAdmittedSnapshotForEveryAttempt()
  {
    var behavior = CreateBehavior<MutableCommand>();
    var command = new MutableCommand("admitted");
    var identity = new CommandExecutionContext
    {
      CommandType = typeof(MutableCommand).FullName!,
      PayloadFingerprint = "payload",
      TenantId = "tenant",
      PrincipalId = "principal",
    };
    _contextFactory.Create(command).Returns(identity);
    var observedValues = new List<string>();
    _coordinator.ExecuteAsync<MutableCommand, string>(
            command,
            identity,
            Arg.Any<Func<IServiceProvider, RequestHandlerDelegate<Result<string>>>>(),
            Arg.Any<CancellationToken>())
        .Returns(async call =>
        {
          var factory = call.Arg<Func<IServiceProvider, RequestHandlerDelegate<Result<string>>>>();
          var mediator = Substitute.For<IMediator>();
          mediator.Send(Arg.Any<IResultRequest<string>>(), Arg.Any<CancellationToken>())
              .Returns(call =>
              {
                var attempt = (MutableCommand)call.Arg<IResultRequest<string>>();
                observedValues.Add(attempt.Value);
                attempt.Value = "mutated by attempt handler";
                return Task.FromResult(Result<string>.Success("ok"));
              });

          await using var services = new ServiceCollection()
              .AddSingleton(mediator)
              .AddSingleton(new CommandExecutionAttemptContext())
              .BuildServiceProvider();
          var first = await factory(services)(TestContext.Current.CancellationToken);
          first.Status.ShouldBe(ResultStatus.Ok);
          command.Value = "mutated by the admitted object";
          var second = await factory(services)(TestContext.Current.CancellationToken);
          second.Status.ShouldBe(ResultStatus.Ok);
          return Result<string>.Success("ok");
        });

    var result = await behavior.Handle(
        command,
        _ => Task.FromResult(Result<string>.Error(new ErrorDetail("unused", "unused"))),
        TestContext.Current.CancellationToken);

    result.Status.ShouldBe(ResultStatus.Ok);
    observedValues.ShouldBe(new[] { "admitted", "admitted" });
  }

  [Fact]
  public async Task Handle_WithoutProductionDependencies_FailsClosed()
  {
    var behavior = new TransactionBehavior<TestCommand, string>(
        Substitute.For<IUnitOfWork>(),
        NullLogger<TransactionBehavior<TestCommand, string>>.Instance);

    var exception = await Should.ThrowAsync<InvalidOperationException>(() =>
        behavior.Handle(
            new TestCommand(),
            _ => Task.FromResult(Result<string>.Success("unexpected")),
            TestContext.Current.CancellationToken));

    exception.Message.ShouldContain("not activated");
  }

  private TransactionBehavior<TRequest, string> CreateBehavior<TRequest>()
      where TRequest : IResultRequest<string> =>
      new(
          Substitute.For<IUnitOfWork>(),
          NullLogger<TransactionBehavior<TRequest, string>>.Instance,
          _contextFactory,
          _coordinator);

  private sealed record TestCommand : ICommand<string>;

  private sealed class MutableCommand(string value) : ICommand<string>
  {
    public string Value { get; set; } = value;
  }

  private sealed record TestQuery : IQuery<string>;

  private sealed class TestHandler(Result<string> result) : IRequestHandler<TestCommand, Result<string>>
  {
    public Task<Result<string>> Handle(TestCommand request, CancellationToken cancellationToken) => Task.FromResult(result);
  }
}
