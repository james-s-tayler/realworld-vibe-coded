using MediatR;
using Microsoft.Extensions.Logging;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;

namespace Server.SharedKernel.MediatR;

/// <summary>
/// MediatR pipeline behavior that wraps Command handling in an EF Core transaction.
/// Only applies to ICommand{T} requests; IQuery{T} requests are not wrapped.
/// Commits the transaction if Result.IsSuccess is true; otherwise, rolls back.
/// </summary>
/// <typeparam name="TRequest">The request type implementing IResultRequest{T}</typeparam>
/// <typeparam name="T">The inner value type of Result{T}</typeparam>
public class TransactionBehavior<TRequest, T> : IPipelineBehavior<TRequest, Result<T>>
  where TRequest : IResultRequest<T>
{
  private readonly IUnitOfWork _unitOfWork;
  private readonly ILogger<TransactionBehavior<TRequest, T>> _logger;

  public TransactionBehavior(
    IUnitOfWork unitOfWork,
    ILogger<TransactionBehavior<TRequest, T>> logger)
  {
    _unitOfWork = unitOfWork;
    _logger = logger;
  }

  public async Task<Result<T>> Handle(TRequest request, RequestHandlerDelegate<Result<T>> next, CancellationToken cancellationToken)
  {
    // Only wrap commands in transactions, not queries
    if (request is not ICommand<T>)
    {
      return await next(cancellationToken);
    }

    // Round-5 §2 — the admission boundary: an ALREADY-CANCELLED request must
    // not acquire a transaction or execute the handler. The guard observes the
    // request token once, at entry; cancellation racing the guard (firing
    // after this check) admits the attempt — the handler then observes the
    // token and the cleanup settles the owned state. The model carries both
    // worlds: CancelBeforeEntry (settled, unrecorded — no attempt, no handler,
    // no record) versus the admitted attempt, and the race is the model's
    // nondeterminism between the two actions. This reverses round 4's
    // accommodation: the independent cleanup token (D-X) is PRESERVED (it
    // guards cleanup AFTER ownership), but production no longer opens a
    // transaction merely to "enter the protocol" — the model gained the
    // cancelled-before-begin state instead of the implementation bending to
    // the model's gap.
    if (cancellationToken.IsCancellationRequested)
    {
      return Result<T>.Canceled(new ErrorDetail("cancellationProvenance", "the request was already cancelled at transaction entry — no transaction acquired, no handler executed"));
    }

    _logger.LogInformation("Starting transaction for {RequestName}", typeof(TRequest).Name);

    var response = await _unitOfWork.ExecuteInTransactionAsync(
      async (ct) =>
      {
        // Round-5 §1: the request token reaches the handler — client
        // cancellation becomes observable MID-handler (EF operations observe
        // the token; their OperationCanceledException is attributed to the
        // request token and classifies as client cancellation). Previously
        // the delegate was invoked without it, so the handler ran on the
        // default token and cancellation surfaced only at the commit phase.
        return await next(ct);
      },
      cancellationToken);

    if (response.IsSuccess)
    {
      _logger.LogInformation(
        "Transaction application result {ResultStatus} for {RequestName}; database outcome is observed by the unit of work",
        response.Status,
        typeof(TRequest).Name);
    }
    else
    {
      _logger.LogWarning(
        "Transaction application result {ResultStatus} for {RequestName}; database outcome is observed by the unit of work",
        response.Status,
        typeof(TRequest).Name);
    }

    return response;
  }
}
