using Server.SharedKernel.Result;

namespace Server.SharedKernel.Persistence;

/// <summary>Optional outcome-completion hook used by the logical command coordinator.</summary>
public interface IUnitOfWorkOutcomeCompletion
{
  void ReserveCommand(CommandExecutionContext command, Guid attemptId);

  void CompleteCommand<T>(CommandExecutionContext command, Guid attemptId, Result<T> result);
}
