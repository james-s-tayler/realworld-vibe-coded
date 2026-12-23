namespace Server.Core.CommandExecutionAggregate;

public enum CommandExecutionState
{
  Reserved = 1,
  Committed = 2,
  Uncertain = 3,
}

/// <summary>
/// Durable evidence that a logical command committed, including the original
/// result payload. The record is written in the same database transaction as
/// the business effects; it is never updated to manufacture an observation.
/// </summary>
public sealed class CommandExecutionRecord
{
  public const int CommandTypeMaxLength = 512;
  public const int PayloadFingerprintMaxLength = 64;
  public const int TenantIdMaxLength = 450;
  public const int PrincipalIdMaxLength = 450;
  public const int RequestIdMaxLength = 128;
  public const int CorrelationIdMaxLength = 128;

  public Guid CommandId { get; set; }

  public string TenantId { get; set; } = string.Empty;

  public string CommandType { get; set; } = string.Empty;

  public string PayloadFingerprint { get; set; } = string.Empty;

  public string? PrincipalId { get; set; }

  public string RequestId { get; set; } = string.Empty;

  public string CorrelationId { get; set; } = string.Empty;

  public Guid AttemptId { get; set; }

  public CommandExecutionState State { get; set; }

  public string ResultJson { get; set; } = string.Empty;

  public DateTime? CommittedAtUtc { get; set; }
}
