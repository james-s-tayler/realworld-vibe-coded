using Server.Core.CommandExecutionAggregate;

namespace Server.Infrastructure.Data.Config;

public sealed class CommandExecutionRecordConfiguration : IEntityTypeConfiguration<CommandExecutionRecord>
{
  public void Configure(EntityTypeBuilder<CommandExecutionRecord> builder)
  {
    builder.HasKey(x => new { x.TenantId, x.CommandId });
    builder.Property(x => x.TenantId).HasMaxLength(CommandExecutionRecord.TenantIdMaxLength).IsRequired();
    builder.Property(x => x.CommandType).HasMaxLength(CommandExecutionRecord.CommandTypeMaxLength).IsRequired();
    builder.Property(x => x.PayloadFingerprint).HasMaxLength(CommandExecutionRecord.PayloadFingerprintMaxLength).IsRequired();
    builder.Property(x => x.PrincipalId).HasMaxLength(CommandExecutionRecord.PrincipalIdMaxLength);
    builder.Property(x => x.RequestId).HasMaxLength(CommandExecutionRecord.RequestIdMaxLength).IsRequired();
    builder.Property(x => x.CorrelationId).HasMaxLength(CommandExecutionRecord.CorrelationIdMaxLength).IsRequired();
    builder.Property(x => x.State).IsRequired();
    builder.Property(x => x.ResultJson).IsRequired();
    builder.Property(x => x.CommittedAtUtc);
  }
}
