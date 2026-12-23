namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Framework verification scenario: a successful command that persists its
/// mutation and lets the transaction commit — the healthy path through the
/// real pipeline.
/// </summary>
/// <param name="Marker">Unique token for this scenario run.</param>
public record FrameworkPersistCommand(string Marker) : Server.SharedKernel.MediatR.ICommand<string>, Server.SharedKernel.MediatR.IPreTenantCommand;
