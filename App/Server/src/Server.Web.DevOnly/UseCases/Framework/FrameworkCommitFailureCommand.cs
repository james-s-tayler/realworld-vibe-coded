namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Framework verification scenario: a command whose mutation flushes but
/// whose COMMIT fails — the exception reaches the unit of work directly
/// (not classified by the pipeline), exercising the honest uncertain
/// outcome: the record persists, the classification stays absent.
/// </summary>
/// <param name="Marker">Unique token for this scenario run.</param>
public record FrameworkCommitFailureCommand(string Marker) : Server.SharedKernel.MediatR.ICommand<string>, Server.SharedKernel.MediatR.IPreTenantCommand;
