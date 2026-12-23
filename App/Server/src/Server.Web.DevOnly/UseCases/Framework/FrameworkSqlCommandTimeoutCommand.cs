namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Framework verification scenario: a command whose database command exceeds
/// its timeout budget — the real provider surfaces SQL Server's command
/// timeout as SqlException Number -2 (NOT TimeoutException). Round-6 §3: the
/// existing timeout contract (TimeoutException → the timeout family) justifies
/// the same mapping for the command timeout.
/// </summary>
/// <param name="Marker">Unique token for this scenario run.</param>
public record FrameworkSqlCommandTimeoutCommand(string Marker) : Server.SharedKernel.MediatR.ICommand<string>, Server.SharedKernel.MediatR.IPreTenantCommand;
