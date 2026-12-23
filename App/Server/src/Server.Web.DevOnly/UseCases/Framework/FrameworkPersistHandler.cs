using Microsoft.EntityFrameworkCore;
using Server.Core.AuthorAggregate;
using Server.Infrastructure.Data;

namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Persists an author (flushing inside the open transaction) and returns
/// success, so the unit of work commits. The persisted username carries the
/// scenario marker, making the mutation independently observable.
/// </summary>
#pragma warning disable SRV015 // DevOnly test endpoint
#pragma warning disable PV051 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV002 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV014 // DevOnly — framework verification observes the raw lifecycle, not the repository
public class FrameworkPersistHandler(AppDbContext dbContext) : Server.SharedKernel.MediatR.ICommandHandler<FrameworkPersistCommand, string>
{
  public async Task<Result<string>> Handle(FrameworkPersistCommand request, CancellationToken cancellationToken)
  {
    var username = $"framework-{request.Marker}";
    var author = new Author(Guid.NewGuid(), username, "framework verification author", image: null);

    dbContext.Authors.Add(author);
    await dbContext.SaveChangesAsync(cancellationToken); // flush inside the open transaction

    return Result<string>.Success(username);
  }
}
