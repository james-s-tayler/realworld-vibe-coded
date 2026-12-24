using Nuke.Common;
using Nuke.Common.Tooling;
using Serilog;

public partial class Build
{
  internal Target BuildGenerateApiClient => _ => _
    .Description("Generate TypeScript API client from FastEndpoints using Kiota")
    .DependsOn(BuildServer)
    .Executes(() =>
    {
      Log.Information("Generating TypeScript API client from {ServerProject}", ServerProject);

      // The generation run boots the web host to export the Swagger spec.
      // Port 0 lets Kestrel pick an ephemeral port: the host's default
      // (launchSettings' http://localhost:5000) can collide with whatever
      // already owns 5000 (on this host, the MLflow tracking server), and
      // the generator needs no stable address — it exports and exits.
      var result = ProcessTasks.StartProcess(
        "dotnet",
        $"run --project {ServerProject} -- --generateclients true --urls http://127.0.0.1:0",
        RootDirectory);
      result.AssertWaitForExit();
      result.AssertZeroExitCode();
    });

  internal Target LintApiClientVerify => _ => _
    .Description("Verify generated API client is in sync with server endpoints")
    .DependsOn(BuildGenerateApiClient)
    .Executes(() =>
    {
      Log.Information("Checking for API client drift in {ClientApiGeneratedDirectory}", ClientApiGeneratedDirectory);

      var result = ProcessTasks.StartProcess(
        "git",
        $"diff --exit-code -- {ClientApiGeneratedDirectory}",
        RootDirectory);
      result.AssertWaitForExit();

      if (result.ExitCode != 0)
      {
        throw new System.Exception(
          "Generated API client is out of sync with server endpoints. " +
          "Run './build.sh BuildGenerateApiClient' and commit the changes.");
      }

      Log.Information("Generated API client is in sync with server endpoints");
    });
}
