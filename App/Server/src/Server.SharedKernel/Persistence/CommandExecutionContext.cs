namespace Server.SharedKernel.Persistence;

/// <summary>
/// Immutable identity and authorization context for one logical command.
/// The same value is carried by every execution attempt of that command;
/// a newly generated value denotes a new external submission.
/// </summary>
public sealed record CommandExecutionContext
{
  public const string IdentityHeaderName = "Idempotency-Key";

  public Guid CommandId { get; init; } = Guid.NewGuid();

  public string CommandType { get; init; } = string.Empty;

  public string PayloadFingerprint { get; init; } = string.Empty;

  public string TenantId { get; init; } = string.Empty;

  public string? PrincipalId { get; init; }

  public string RequestId { get; init; } = Guid.NewGuid().ToString();

  public string CorrelationId { get; init; } = string.Empty;
}
