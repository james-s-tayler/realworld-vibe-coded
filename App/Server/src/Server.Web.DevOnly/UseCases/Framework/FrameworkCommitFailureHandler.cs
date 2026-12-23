using Microsoft.EntityFrameworkCore;
using Server.Core.AuthorAggregate;
using Server.Infrastructure.Data;

namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Persists an author (flushing inside the open transaction), then closes
/// the physical connection so the unit of work's COMMIT fails. The failure
/// reaches the unit of work directly — D-E's honest uncertain outcome: the
/// record persists without a classification, carrying the exception.
/// </summary>
#pragma warning disable SRV015 // DevOnly test endpoint
#pragma warning disable PV051 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV002 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV014 // DevOnly — framework verification observes the raw lifecycle, not the repository
public class FrameworkCommitFailureHandler(AppDbContext dbContext) : Server.SharedKernel.MediatR.ICommandHandler<FrameworkCommitFailureCommand, string>
{
  public async Task<Result<string>> Handle(FrameworkCommitFailureCommand request, CancellationToken cancellationToken)
  {
    var username = $"framework-{request.Marker}";
    var author = new Author(Guid.NewGuid(), username, "framework verification author", image: null);

    dbContext.Authors.Add(author);
    await dbContext.SaveChangesAsync(cancellationToken); // flush inside the open transaction

    // Break the connection the transaction holds — the adjacent fact of the
    // commit-failure trace workload: cleanup on the broken connection fails,
    // so the outcome must be recorded as uncertain.
    await dbContext.Database.GetDbConnection().CloseAsync();

    return Result<string>.Success(username);
  }
}
