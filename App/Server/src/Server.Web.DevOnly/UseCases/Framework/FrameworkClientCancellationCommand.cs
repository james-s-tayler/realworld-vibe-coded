namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Framework verification scenario: a command that mutates and flushes, then
/// BLOCKS on the request token — the scenario's only exit is the request's
/// cancellation firing (the client aborting the HTTP request). Round-6 §3:
/// the confirmed client cancellation — the counterpart of the tokenless
/// (unattributed) cancellation scenario.
/// </summary>
/// <param name="Marker">Unique token for this scenario run.</param>
public record FrameworkClientCancellationCommand(string Marker) : Server.SharedKernel.MediatR.ICommand<string>, Server.SharedKernel.MediatR.IPreTenantCommand;
