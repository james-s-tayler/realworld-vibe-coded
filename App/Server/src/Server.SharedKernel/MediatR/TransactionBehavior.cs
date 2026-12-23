using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;

namespace Server.SharedKernel.MediatR;

/// <summary>
/// MediatR pipeline behavior that executes each command as one logical,
/// journaled unit of work. Queries bypass the command coordinator.
/// </summary>
/// <typeparam name="TRequest">The request type implementing IResultRequest{T}</typeparam>
/// <typeparam name="T">The inner value type of Result{T}</typeparam>
public class TransactionBehavior<TRequest, T> : IPipelineBehavior<TRequest, Result<T>>
  where TRequest : IResultRequest<T>
{
  private readonly ILogger<TransactionBehavior<TRequest, T>> _logger;
  private readonly ICommandExecutionContextFactory? _contextFactory;
  private readonly ICommandRetryCoordinator? _coordinator;
  private readonly CommandExecutionAttemptContext? _attemptContext;

  // Existing tests construct this behavior directly. Production composition
  // must supply both coordinated dependencies; otherwise activation fails
  // explicitly rather than silently selecting an unjournaled transaction.
  public TransactionBehavior(IUnitOfWork unitOfWork, ILogger<TransactionBehavior<TRequest, T>> logger)
  {
    _logger = logger;
  }

  public TransactionBehavior(
    IUnitOfWork unitOfWork,
    ILogger<TransactionBehavior<TRequest, T>> logger,
    ICommandExecutionContextFactory contextFactory,
    ICommandRetryCoordinator coordinator)
  {
    _logger = logger;
    _contextFactory = contextFactory;
    _coordinator = coordinator;
  }

  public TransactionBehavior(
    IUnitOfWork unitOfWork,
    ILogger<TransactionBehavior<TRequest, T>> logger,
    ICommandExecutionContextFactory contextFactory,
    ICommandRetryCoordinator coordinator,
    CommandExecutionAttemptContext attemptContext)
    : this(unitOfWork, logger, contextFactory, coordinator)
  {
    _attemptContext = attemptContext;
  }

  public async Task<Result<T>> Handle(TRequest request, global::MediatR.RequestHandlerDelegate<Result<T>> next, CancellationToken cancellationToken)
  {
    if (request is not ICommand<T>)
    {
      return await next(cancellationToken);
    }

    if (_attemptContext?.IsAttemptFor(request) == true)
    {
      return await next(cancellationToken).ConfigureAwait(false);
    }

    if (cancellationToken.IsCancellationRequested)
    {
      return Result<T>.Canceled(new ErrorDetail("cancellationProvenance", "the request was already cancelled at transaction entry — no transaction acquired, no handler executed"));
    }

    if (_contextFactory is null || _coordinator is null)
    {
      throw new InvalidOperationException("the journaled command coordinator is not activated");
    }

    _logger.LogInformation("Starting journaled command execution for {RequestName}", typeof(TRequest).Name);
    Console.Error.WriteLine($"TRACE-BEHAVIOR command={request.GetType().Name} coordinator={_coordinator!.GetType().FullName}");
    var requestPayload = CommandRequestSnapshot.Serialize(request);
    var command = _contextFactory.Create(request);
    var response = await _coordinator.ExecuteAsync<TRequest, T>(
        request,
        command,
        provider =>
        {
          var mediator = provider.GetRequiredService<IMediator>();
          var attemptContext = provider.GetRequiredService<CommandExecutionAttemptContext>();
          return (global::MediatR.RequestHandlerDelegate<Result<T>>)(async ct =>
          {
            var attemptRequest = CommandRequestSnapshot.Deserialize<TRequest>(requestPayload);
            attemptContext.Request = attemptRequest;
            try
            {
              return await mediator.Send((IResultRequest<T>)attemptRequest, ct);
            }
            finally
            {
              attemptContext.Request = null;
            }
          });
        },
        cancellationToken);

    if (response.IsSuccess)
    {
      _logger.LogInformation("Command application result {ResultStatus} for {RequestName}", response.Status, typeof(TRequest).Name);
    }
    else
    {
      _logger.LogWarning("Command application result {ResultStatus} for {RequestName}", response.Status, typeof(TRequest).Name);
    }

    return response;
  }
}
