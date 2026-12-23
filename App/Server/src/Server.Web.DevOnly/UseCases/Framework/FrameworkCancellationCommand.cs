namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Framework verification scenario: a command that mutates and flushes, then
/// observes cancellation — the D-H path where the exception must classify as
/// cancellation (HTTP 499), not as a critical error.
/// </summary>
/// <param name="Marker">Unique token for this scenario run.</param>
public record FrameworkCancellationCommand(string Marker) : Server.SharedKernel.MediatR.ICommand<string>, Server.SharedKernel.MediatR.IPreTenantCommand;
