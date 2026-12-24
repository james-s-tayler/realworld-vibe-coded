using Server.SharedKernel.MediatR;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;

namespace Server.Infrastructure.Data;

/// <summary>Adapts the generic logical-command coordinator to the SharedKernel pipeline contract.</summary>
public sealed class CommandRetryCoordinatorAdapter(CommandRetryCoordinator coordinator) : ICommandRetryCoordinator
{
  public async Task<Result<T>> ExecuteAsync<TRequest, T>(
      TRequest request,
      CommandExecutionContext command,
      Func<IServiceProvider, MediatR.RequestHandlerDelegate<Result<T>>> handlerFactory,
      CancellationToken cancellationToken)
      where TRequest : IResultRequest<T>
  {
    var result = await coordinator.ExecuteAsync(
        command,
        (provider, ct) => handlerFactory(provider)(ct),
        cancellationToken);
    var adapterCompleted = result.Status.ToString();
    return result;
  }
}
