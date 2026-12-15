using System.Text;
using Nuke.Common.IO;

namespace Nuke;

public static class Constants
{
  public static class Docker
  {
    public static class Projects
    {
      public const string App = "app";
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
      return ((string)rootDir).Split('/').Last().ToLowerInvariant();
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

    /// <summary>
    /// Deterministic host-port resolution: the caller's base port (already
    /// offset-bucketed for sibling worktrees) if free, else the next free port
    /// probing upward in steps of 1. Same host state -> same answer, so the
    /// starting point is established by the tooling instead of by per-call
    /// environment exports the agent has to re-derive. TCP connect probe
    /// (not bind): a port held by another stack's listener is busy; TIME_WAIT
    /// entries do not block.
    /// </summary>
    public static int ResolveFreePort(int basePort)
    {
      for (var port = basePort; port <= 65535; port++)
      {
        using var probe = new System.Net.Sockets.TcpClient();
        try
        {
          probe.Connect("127.0.0.1", port);

          // Connect succeeded: something listens here — keep probing.
        }
        catch (System.Net.Sockets.SocketException)
        {
          return port; // free
        }
      }

      return basePort; // 65535 ports deep: give up deterministically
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
