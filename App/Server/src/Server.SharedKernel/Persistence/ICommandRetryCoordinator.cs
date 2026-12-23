using MediatR;
using Server.SharedKernel.MediatR;
using Server.SharedKernel.Result;

namespace Server.SharedKernel.Persistence;

/// <summary>Infrastructure adapter for executing one logical command with bounded attempts.</summary>
public interface ICommandRetryCoordinator
{
  Task<Result<T>> ExecuteAsync<TRequest, T>(
      TRequest request,
      CommandExecutionContext command,
      Func<IServiceProvider, RequestHandlerDelegate<Result<T>>> handlerFactory,
      CancellationToken cancellationToken)
      where TRequest : IResultRequest<T>;
}
