using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Server.Core.AuthorAggregate;
using Server.Infrastructure.Data;
using Server.SharedKernel.Resources;

namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Persists an author (flushing inside the open transaction) and then returns
/// an unsuccessful result, so the unit of work must roll the flushed mutation
/// back — the failure branch with a confirmed cleanup.
/// </summary>
#pragma warning disable SRV015 // DevOnly test endpoint
#pragma warning disable PV051 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV002 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV014 // DevOnly — framework verification observes the raw lifecycle, not the repository
public class FrameworkPersistThenFailHandler : Server.SharedKernel.MediatR.ICommandHandler<FrameworkPersistThenFailCommand, string>
{
  private readonly AppDbContext _dbContext;
  private readonly IStringLocalizer _localizer;

  public FrameworkPersistThenFailHandler(AppDbContext dbContext, IStringLocalizer localizer)
  {
    _dbContext = dbContext;
    _localizer = localizer;
  }

  public async Task<Result<string>> Handle(FrameworkPersistThenFailCommand request, CancellationToken cancellationToken)
  {
    var username = $"framework-{request.Marker}";
    var author = new Author(Guid.NewGuid(), username, "framework verification author", image: null);

    _dbContext.Authors.Add(author);
    await _dbContext.SaveChangesAsync(cancellationToken); // flush inside the open transaction

    return Result<string>.Error(new ErrorDetail("frameworkVerification", _localizer[SharedResource.Keys.FrameworkVerificationFailed]));
  }
}
