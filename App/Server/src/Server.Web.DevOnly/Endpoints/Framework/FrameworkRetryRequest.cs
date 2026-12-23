namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// DevOnly retry scenario input. Scenario is optional so the original
/// transient-once scenario remains compatible with the marker-only request.
/// </summary>
/// <param name="Marker">Unique token for this scenario run.</param>
/// <param name="Scenario">Controlled failure class; defaults to transient-once.</param>
/// <param name="LookupKey">Optional durable entity lookup key for non-idempotent scenarios.</param>
public record FrameworkRetryRequest(string Marker, string? Scenario = null, string? LookupKey = null);
