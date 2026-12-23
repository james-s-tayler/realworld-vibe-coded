using System.Security.Cryptography;
using Finbuckle.MultiTenant.Abstractions;
using Microsoft.AspNetCore.Http;
using Server.SharedKernel.MediatR;
using Server.SharedKernel.Persistence;
using Server.UseCases.Interfaces;

namespace Server.Infrastructure.Services;

/// <summary>Builds logical command identity from trusted ambient services, never request-supplied identity.</summary>
public sealed class CommandExecutionContextFactory(
    IMultiTenantContextAccessor multiTenantContextAccessor,
    IUserContext userContext,
    IHttpContextAccessor httpContextAccessor) : ICommandExecutionContextFactory
{
  public CommandExecutionContext Create<TRequest>(TRequest request)
  {
    ArgumentNullException.ThrowIfNull(request);

    var tenantId = multiTenantContextAccessor.MultiTenantContext?.TenantInfo?.Id;
    if (string.IsNullOrWhiteSpace(tenantId) && request is not IPreTenantCommand)
    {
      throw new InvalidOperationException("a tenant command requires an active tenant context");
    }

    var payload = CommandRequestSnapshot.Serialize(request);
    var fingerprint = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
    var principalId = userContext.GetCurrentUserId()?.ToString();
    var commandId = ResolveCommandId(httpContextAccessor.HttpContext);

    return new CommandExecutionContext
    {
      CommandId = commandId,
      CommandType = typeof(TRequest).AssemblyQualifiedName ?? typeof(TRequest).FullName ?? typeof(TRequest).Name,
      PayloadFingerprint = fingerprint,
      TenantId = tenantId ?? string.Empty,
      PrincipalId = principalId,
      RequestId = Guid.NewGuid().ToString(),
      CorrelationId = userContext.GetCorrelationId(),
    };
  }

  private static Guid ResolveCommandId(HttpContext? httpContext)
  {
    if (httpContext is null ||
        !httpContext.Request.Headers.TryGetValue(CommandExecutionContext.IdentityHeaderName, out var values) ||
        values.Count == 0)
    {
      // Requests without an explicit identity are new logical commands. The
      // contract deliberately does not claim deduplication for these callers.
      return Guid.NewGuid();
    }

    if (values.Count != 1 || !Guid.TryParse(values[0], out var commandId) || commandId == Guid.Empty)
    {
      throw new InvalidOperationException("the Idempotency-Key header must contain one non-empty GUID");
    }

    return commandId;
  }
}
