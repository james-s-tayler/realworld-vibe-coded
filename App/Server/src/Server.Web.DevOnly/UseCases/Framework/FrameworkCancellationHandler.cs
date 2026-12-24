using Microsoft.EntityFrameworkCore;
using Server.Core.AuthorAggregate;
using Server.Infrastructure.Data;

namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Persists an author (flushing inside the open transaction) and then throws
/// OperationCanceledException, mirroring a request cancelled mid-handler.
/// The exception must classify as cancellation end to end: HTTP 499, and an
/// audit record whose result status is Canceled (D-H), with the flushed
/// mutation rolled back.
/// </summary>
#pragma warning disable SRV015 // DevOnly test endpoint
#pragma warning disable PV051 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV002 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV014 // DevOnly — framework verification observes the raw lifecycle, not the repository
public class FrameworkCancellationHandler(AppDbContext dbContext) : Server.SharedKernel.MediatR.ICommandHandler<FrameworkCancellationCommand, string>
{
  public const string CancellationMessage = "framework verification: request cancelled";

  public async Task<Result<string>> Handle(FrameworkCancellationCommand request, CancellationToken cancellationToken)
  {
    var username = $"framework-{request.Marker}";
    var author = new Author(Guid.NewGuid(), username, "framework verification author", image: null);

    dbContext.Authors.Add(author);
    await dbContext.SaveChangesAsync(cancellationToken); // flush inside the open transaction

    throw new OperationCanceledException(CancellationMessage);
  }
}
