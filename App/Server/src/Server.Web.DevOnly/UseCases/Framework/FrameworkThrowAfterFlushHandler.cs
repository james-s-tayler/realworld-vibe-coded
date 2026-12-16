using Microsoft.EntityFrameworkCore;
using Server.Core.AuthorAggregate;
using Server.Infrastructure.Data;

namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Persists an author (flushing inside the open transaction) and then throws.
/// The flushed mutation must be rolled back, the original exception must
/// reach the caller, and the audit record must state the honest outcome
/// (D-E: a record, not a discard).
/// </summary>
#pragma warning disable SRV015 // DevOnly test endpoint
#pragma warning disable PV051 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV002 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV014 // DevOnly — framework verification observes the raw lifecycle, not the repository
public class FrameworkThrowAfterFlushHandler(AppDbContext dbContext) : Server.SharedKernel.MediatR.ICommandHandler<FrameworkThrowAfterFlushCommand, string>
{
  public const string FailureMessage = "framework verification: handler failure after flush";

  public async Task<Result<string>> Handle(FrameworkThrowAfterFlushCommand request, CancellationToken cancellationToken)
  {
    var username = $"framework-{request.Marker}";
    var author = new Author(Guid.NewGuid(), username, "framework verification author", image: null);

    dbContext.Authors.Add(author);
    await dbContext.SaveChangesAsync(cancellationToken); // flush inside the open transaction

    throw new InvalidOperationException(FailureMessage);
  }
}
