using Server.Core.CommandExecutionAggregate;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;

namespace Server.Infrastructure.Data;

/// <summary>Durable reservation and outcome evidence for one logical command.</summary>
public sealed class CommandExecutionJournal(AppDbContext dbContext)
{
  public static Result<T> RecoverResult<T>(CommandExecutionRecord record)
  {
    if (record.State != CommandExecutionState.Committed || string.IsNullOrWhiteSpace(record.ResultJson))
    {
      throw new InvalidOperationException("the command row does not contain a committed outcome");
    }

    return CommandResultSerializer.Deserialize<T>(record.ResultJson);
  }

  public async Task<CommandExecutionRecord?> FindAsync(
      CommandExecutionContext command,
      CancellationToken cancellationToken = default) =>
      await dbContext.CommandExecutionRecords
          .AsNoTracking()
          .SingleOrDefaultAsync(
              x => x.TenantId == command.TenantId && x.CommandId == command.CommandId,
              cancellationToken);

  /// <summary>Adds a reservation; the enclosing unit-of-work transaction commits it with business effects.</summary>
  public CommandExecutionRecord Reserve(CommandExecutionContext command, Guid attemptId)
  {
    if (dbContext.Database.CurrentTransaction is null)
    {
      throw new InvalidOperationException("a journal reservation requires an owned transaction");
    }

    var record = new CommandExecutionRecord
    {
      CommandId = command.CommandId,
      TenantId = command.TenantId,
      CommandType = command.CommandType,
      PayloadFingerprint = command.PayloadFingerprint,
      PrincipalId = command.PrincipalId,
      RequestId = command.RequestId,
      CorrelationId = command.CorrelationId,
      AttemptId = attemptId,
      State = CommandExecutionState.Reserved,
      ResultJson = string.Empty,
      CommittedAtUtc = null,
    };

    dbContext.CommandExecutionRecords.Add(record);
    return record;
  }

  /// <summary>Completes the reservation in the same tracked context and transaction as the handler.</summary>
  public CommandExecutionRecord Complete<T>(
      CommandExecutionContext command,
      Guid attemptId,
      Result<T> result)
  {
    if (dbContext.Database.CurrentTransaction is null)
    {
      throw new InvalidOperationException("a journal outcome requires an owned transaction");
    }

    var record = dbContext.CommandExecutionRecords.Local.SingleOrDefault(
        x => x.TenantId == command.TenantId && x.CommandId == command.CommandId)
        ?? throw new InvalidOperationException("the command reservation is not tracked by this attempt");

    if (record.AttemptId != attemptId || record.State != CommandExecutionState.Reserved)
    {
      throw new InvalidOperationException("the command outcome is owned by a different execution attempt");
    }

    record.ResultJson = CommandResultSerializer.Serialize(result);
    record.State = CommandExecutionState.Committed;
    record.CommittedAtUtc = DateTime.UtcNow;
    return record;
  }
}
