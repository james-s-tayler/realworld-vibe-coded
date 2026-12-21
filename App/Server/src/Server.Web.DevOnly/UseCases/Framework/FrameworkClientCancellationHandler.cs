using Microsoft.EntityFrameworkCore;
using Server.Core.AuthorAggregate;
using Server.Infrastructure.Data;

namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Persists an author (flushing inside the open transaction) and then BLOCKS
/// on the request token: the scenario's only exit is the request's
/// cancellation firing — the client aborting the HTTP request, which fires
/// the pipeline's token (RequestAborted) and the awaited task surfaces the
/// cancellation attributed to it. Round-6 §3's confirmed client cancellation
/// — 499's client-disconnection assertion carries its evidence here (the
/// request token fired and produced the exception), where the tokenless
/// scenario's unattributed end does not.
/// </summary>
#pragma warning disable SRV015 // DevOnly test endpoint
#pragma warning disable PV051 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV002 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV014 // DevOnly — framework verification observes the raw lifecycle, not the repository
public class FrameworkClientCancellationHandler(AppDbContext dbContext) : Server.SharedKernel.MediatR.ICommandHandler<FrameworkClientCancellationCommand, string>
{
  public async Task<Result<string>> Handle(FrameworkClientCancellationCommand request, CancellationToken cancellationToken)
  {
    var username = $"framework-{request.Marker}";
    var author = new Author(Guid.NewGuid(), username, "framework verification author", image: null);

    dbContext.Authors.Add(author);
    await dbContext.SaveChangesAsync(cancellationToken); // flush inside the open transaction

    // Block on the request token — the client's abort is the only exit.
    await Task.Delay(Timeout.Infinite, cancellationToken);

    return Result<string>.Success(username);
  }
}
