using System.Text;
using Nuke.Common.IO;

namespace Nuke;

public static class Constants
{
  /// <summary>
  /// The environment variable under which the provisioning side declares the
  /// functional tests' OWN SQL Server instance: the exact endpoint
  /// (host,port) of the dev-dependencies container published for this
  /// worktree. The destructive reset (FunctionalTestDatabase.ResetAsync)
  /// fail-closes without it — round-6 §4: locality plus an authorized name is
  /// not instance identity. Keep in sync with
  /// Server.FunctionalTests FunctionalTestDatabase.AuthorizedSqlEndpointVariable.
  /// </summary>
  public const string FunctionalTestsSqlEndpointVariable = "FUNCTIONAL_TESTS_SQL_ENDPOINT";

  public static class Docker
  {
    public static class Projects
    {
      public const string App = "app";
      public const string Server = "server";
      public const string DevDependencies = "dev-dependencies";
    }

    public static class Networks
    {
      public const string AppNetwork = "app-network";
    }

    public static class Volumes
    {
      public const string SqlServer = $"{Projects.DevDependencies}_sqlserver-data";
    }
  }

  public static class Worktree
  {
    private const string WorktreeMarker = ".claude/worktrees/";

    public static string GetSlug(AbsolutePath rootDir)
    {
      var raw = ((string)rootDir).Split('/').Last().ToLowerInvariant();

      // Sanitize for Docker compose project names: only lowercase alphanumeric, hyphens, underscores
      return System.Text.RegularExpressions.Regex.Replace(raw, @"[^a-z0-9\-_]", "-");
    }

    public static bool IsMainCheckout(AbsolutePath rootDir)
    {
      return !((string)rootDir).Contains(WorktreeMarker);
    }

    public static int GetPortOffset(AbsolutePath rootDir)
    {
      if (IsMainCheckout(rootDir))
      {
        return 0;
      }

      var slug = GetSlug(rootDir);
      var hash = Fnv1A(slug);

      // Map to range [100, 9900] in steps of 100
      var bucket = (int)(hash % 99) + 1;
      return bucket * 100;
    }

    public static string ScopedName(AbsolutePath rootDir, string baseName)
    {
      if (IsMainCheckout(rootDir))
      {
        return baseName;
      }

      return $"{GetSlug(rootDir)}-{baseName}";
    }

    private static uint Fnv1A(string input)
    {
      const uint fnvOffsetBasis = 2166136261;
      const uint fnvPrime = 16777619;

      var hash = fnvOffsetBasis;
      foreach (var b in Encoding.UTF8.GetBytes(input))
      {
        hash ^= b;
        hash *= fnvPrime;
      }

      return hash;
    }
  }
}
