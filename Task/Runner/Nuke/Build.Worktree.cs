using Nuke;
using Serilog;

public partial class Build
{
  /// <summary>
  /// Resolves a host port for the compose stacks. The worktree port offset still
  /// applies; an operator-set PORT_* environment variable wins over both, so a
  /// host whose default port is occupied (e.g. mlflow on 5000) can run the suites
  /// on shifted ports without editing any file.
  /// </summary>
  internal string ResolvePort(string envVarName, int basePort)
  {
    var offset = Constants.Worktree.GetPortOffset(RootDirectory);
    var fromEnv = Environment.GetEnvironmentVariable(envVarName);
    return !string.IsNullOrWhiteSpace(fromEnv) ? fromEnv.Trim() : (basePort + offset).ToString();
  }

  internal Dictionary<string, string> GetWorktreeEnvVars()
  {
    var env = new Dictionary<string, string>
    {
      ["PORT_API_HTTP"] = ResolvePort("PORT_API_HTTP", 5000),
      ["PORT_API_HTTPS"] = ResolvePort("PORT_API_HTTPS", 5001),
      ["PORT_SQL"] = ResolvePort("PORT_SQL", 1433),
      ["PORT_SEQ"] = ResolvePort("PORT_SEQ", 5341),
      ["PORT_GELF"] = ResolvePort("PORT_GELF", 12201),
      ["PORT_OTLP"] = ResolvePort("PORT_OTLP", 4317),
      ["PORT_JAEGER_UI"] = ResolvePort("PORT_JAEGER_UI", 16686),
      ["PORT_PROMETHEUS"] = ResolvePort("PORT_PROMETHEUS", 9090),
      ["PORT_GRAFANA"] = ResolvePort("PORT_GRAFANA", 3000),
      ["NETWORK_NAME"] = ScopedNetworkName,
      ["IMAGE_TAG"] = Constants.Worktree.IsMainCheckout(RootDirectory) ? "local" : Constants.Worktree.GetSlug(RootDirectory),
      ["COOKIE_SUFFIX"] = Constants.Worktree.IsMainCheckout(RootDirectory) ? string.Empty : $".{Constants.Worktree.GetSlug(RootDirectory)}",
    };

    // Nuke replaces (not merges) the child environment when environmentVariables
    // are set. The compose provider (podman-compose via the docker shim, or
    // docker-compose) must be findable, and podman needs HOME/XDG_RUNTIME_DIR —
    // pass the operator's session environment through.
    foreach (var passthrough in new[] { "PATH", "HOME", "USER", "XDG_RUNTIME_DIR", "DBUS_SESSION_BUS_ADDRESS" })
    {
      var value = Environment.GetEnvironmentVariable(passthrough);
      if (!string.IsNullOrEmpty(value))
      {
        env[passthrough] = value;
      }
    }

    return env;
  }

  internal string ScopedProjectName(string baseName)
  {
    return Constants.Worktree.ScopedName(RootDirectory, baseName);
  }

  internal string ScopedNetworkName => Constants.Worktree.ScopedName(RootDirectory, Constants.Docker.Networks.AppNetwork);

  internal string SqlServerVolumeName => $"{ScopedProjectName(Constants.Docker.Projects.DevDependencies)}_sqlserver-data";

  internal int DocsMcpPort => 6280 + Constants.Worktree.GetPortOffset(RootDirectory);

  internal void LogWorktreeInfo()
  {
    var offset = Constants.Worktree.GetPortOffset(RootDirectory);
    var slug = Constants.Worktree.GetSlug(RootDirectory);
    var isMain = Constants.Worktree.IsMainCheckout(RootDirectory);

    Log.Information("Worktree Info:");
    Log.Information("  Root:       {Root}", RootDirectory);
    Log.Information("  Slug:       {Slug}", slug);
    Log.Information("  Main:       {IsMain}", isMain);
    Log.Information("  Offset:     {Offset}", offset);
    Log.Information("  Network:    {Network}", ScopedNetworkName);
    Log.Information("  Image Tag:  {Tag}", isMain ? "local" : slug);
    Log.Information("  Volume:     {Volume}", SqlServerVolumeName);
    Log.Information("Port Mappings:");
    Log.Information("  API HTTP:   {Port}", 5000 + offset);
    Log.Information("  API HTTPS:  {Port}", 5001 + offset);
    Log.Information("  SQL Server: {Port}", 1433 + offset);
    Log.Information("  Seq:        {Port}", 5341 + offset);
    Log.Information("  GELF:       {Port}", 12201 + offset);
    Log.Information("  OTLP:       {Port}", 4317 + offset);
    Log.Information("  Jaeger UI:  {Port}", 16686 + offset);
    Log.Information("  Prometheus: {Port}", 9090 + offset);
    Log.Information("  Grafana:    {Port}", 3000 + offset);
    Log.Information("  Docs MCP:   {Port}", DocsMcpPort);
  }
}
