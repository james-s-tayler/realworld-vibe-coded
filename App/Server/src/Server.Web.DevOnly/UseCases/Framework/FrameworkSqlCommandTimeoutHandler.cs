using Microsoft.EntityFrameworkCore;
using Server.Infrastructure.Data;

namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Runs a real provider command that exceeds its timeout budget: a 1-second
/// command timeout against a 3-second server-side wait. SQL Server surfaces
/// the timeout as SqlException Number -2 — NOT TimeoutException — so before
/// round-6 §3 it fell through to the generic critical-error mapping (500),
/// mislabelling a timeout as an internal failure. The existing timeout
/// contract (TimeoutException → Unavailable/503) is the justification for
/// the command timeout joining the same family.
/// </summary>
#pragma warning disable SRV015 // DevOnly test endpoint
#pragma warning disable PV051 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV002 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV014 // DevOnly — framework verification observes the raw lifecycle, not the repository
#pragma warning disable PV003 // DevOnly — the scenario's over-budget command IS the raw SQL wait
public class FrameworkSqlCommandTimeoutHandler(AppDbContext dbContext) : Server.SharedKernel.MediatR.ICommandHandler<FrameworkSqlCommandTimeoutCommand, string>
{
  public async Task<Result<string>> Handle(FrameworkSqlCommandTimeoutCommand request, CancellationToken cancellationToken)
  {
    // A deliberate over-budget command: the provider's own timeout fires.
    dbContext.Database.SetCommandTimeout(1);
    await dbContext.Database.ExecuteSqlRawAsync("WAITFOR DELAY '00:00:03';", cancellationToken);

    var username = $"framework-{request.Marker}";
    return Result<string>.Success(username);
  }
}
#pragma warning restore PV003
#pragma warning restore PV014
#pragma warning restore PV002
#pragma warning restore PV051
#pragma warning restore SRV015
