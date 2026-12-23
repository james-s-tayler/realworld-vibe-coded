namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Framework verification scenario: a command that mutates and flushes, but
/// returns an unsuccessful result — the rolled-back path where the mutation
/// must not survive.
/// </summary>
/// <param name="Marker">Unique token for this scenario run.</param>
public record FrameworkPersistThenFailCommand(string Marker) : Server.SharedKernel.MediatR.ICommand<string>, Server.SharedKernel.MediatR.IPreTenantCommand;
