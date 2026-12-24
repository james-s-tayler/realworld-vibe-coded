namespace Server.SharedKernel.Persistence;

/// <summary>Creates the stable identity and authorization context for a logical command.</summary>
public interface ICommandExecutionContextFactory
{
  CommandExecutionContext Create<TRequest>(TRequest request);
}
