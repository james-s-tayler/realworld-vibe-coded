using Audit.Core;
using Server.SharedKernel.Persistence;

namespace Server.Infrastructure.Data;

/// <summary>
/// Adds the current execution attempt to every Audit.NET scope created in the
/// same dependency-injection scope. EntityFramework events and the explicit
/// transaction event therefore carry the same independent attempt identity.
/// </summary>
public sealed class CommandExecutionAuditScopeFactory(CommandExecutionAttemptContext attemptContext) : AuditScopeFactory
{
  public override void OnScopeCreated(AuditScope auditScope)
  {
    base.OnScopeCreated(auditScope);
    if (attemptContext.AttemptId != Guid.Empty)
    {
      auditScope.SetCustomField("AttemptId", attemptContext.AttemptId);
    }
  }
}
