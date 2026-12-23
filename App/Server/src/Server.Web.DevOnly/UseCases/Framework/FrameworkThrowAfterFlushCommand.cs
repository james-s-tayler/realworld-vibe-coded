namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Framework verification scenario: a command that mutates and flushes, then
/// throws — the exception path where the original exception must survive and
/// the audit record must tell the truth about the outcome.
/// </summary>
/// <param name="Marker">Unique token for this scenario run.</param>
public record FrameworkThrowAfterFlushCommand(string Marker) : Server.SharedKernel.MediatR.ICommand<string>, Server.SharedKernel.MediatR.IPreTenantCommand;
