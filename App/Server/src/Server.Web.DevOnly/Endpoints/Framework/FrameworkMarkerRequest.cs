namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Identifies one framework verification run. The marker makes every
/// scenario's mutation uniquely observable (the persisted username is
/// prefixed with it) and is echoed through the audit correlation so a test
/// can match its own records.
/// </summary>
/// <param name="Marker">A unique token for this scenario run.</param>
public record FrameworkMarkerRequest(string Marker);
