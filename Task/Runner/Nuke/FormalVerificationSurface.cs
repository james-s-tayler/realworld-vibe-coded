using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Nuke.Common.IO;

namespace Nuke;

internal sealed record FormalSurfaceDecision(
    IReadOnlyList<string> StagedFiles,
    IReadOnlyList<string> DirtyFiles,
    string IndexTree)
{
  public bool HasStagedChanges => StagedFiles.Count > 0;
}

/// <summary>
/// Discovers the source identity of the formal pre-commit gate from the
/// TlaLink project's own declarations. Git, JSON and filesystem failures are
/// verification failures: discovery never interprets an unreadable surface as
/// an empty one.
/// </summary>
internal sealed class FormalVerificationSurface(AbsolutePath root)
{
  private readonly AbsolutePath _root = root;
  private readonly AbsolutePath _referenceBaseline = root / ".nuke" / "temp" / "tlaplus-reference-hashes.json";
  private Dictionary<string, string> _referenceHashes = new();

  public FormalSurfaceDecision Evaluate()
  {
    var indexTree = GitText("write-tree");
    var staged = GitPaths("diff", "--cached", "--name-only", "--no-renames");
    var unstaged = GitPaths("diff", "--name-only", "--no-renames");
    var untracked = GitPaths("ls-files", "--others", "--exclude-standard");
    var paths = DiscoverPaths(out var declaredFiles, out var referenceFiles);
    var ignored = GitPaths("ls-files", "--others", "--exclude-standard", "--ignored");

    var hits = staged.Where(file => OnSurface(file, paths)).ToArray();
    var dirty = unstaged.Concat(untracked)
        .Concat(ignored.Where(file => declaredFiles.Contains(file)))
        .Concat(ChangedReferences(referenceFiles))
        .Distinct(StringComparer.Ordinal)
        .Where(file => OnSurface(file, paths))
        .OrderBy(file => file, StringComparer.Ordinal)
        .ToArray();
    return new FormalSurfaceDecision(hits, dirty, indexTree);
  }

  public FormalSurfaceDecision RequireIndexIdentityUnchanged(FormalSurfaceDecision expected)
  {
    var actual = Evaluate();
    if (!string.Equals(actual.IndexTree, expected.IndexTree, StringComparison.Ordinal))
      throw new InvalidOperationException(
          $"the Git index content changed during formal verification: expected {expected.IndexTree}, actual {actual.IndexTree}");
    return actual;
  }

  private HashSet<string> DiscoverPaths(out HashSet<string> declaredFiles, out HashSet<string> referenceFiles)
  {
    const string projectPath = "formal/tlalink.project.json";
    using var project = ReadJson(projectPath);
    if (!project.RootElement.TryGetProperty("components", out var components) ||
        components.ValueKind != JsonValueKind.Array)
      throw new InvalidOperationException($"{projectPath} must declare a components array");

    var componentNames = new List<string>();
    foreach (var component in components.EnumerateArray())
    {
      if (component.ValueKind != JsonValueKind.String ||
          string.IsNullOrWhiteSpace(component.GetString()))
        throw new InvalidOperationException($"{projectPath} contains an invalid component declaration");
      componentNames.Add(component.GetString()!);
    }

    if (componentNames.Count == 0)
      throw new InvalidOperationException($"{projectPath} must declare at least one component");

    var paths = new HashSet<string>(StringComparer.Ordinal)
    {
      "formal",
      projectPath,
      "formal/scope.json",
      "formal/verification/requirements.json",
      "formal/verification/reviews",
      // Declared C# sources have transitive production dependencies. Keep the
      // whole production tree in the surface so a new dependency cannot escape
      // the pre-commit gate by being omitted from a hand-maintained list.
      "App/Server/src",
      // Build infrastructure is also verification input: client installation,
      // test execution and target discovery can all change the evidence chain.
      "Task/Runner/Nuke",
      "Task/Runner/Nuke.Tests",
      "Task/Runner/Nuke.Analyzers",
      "Task/Runner/Nuke.sln",
      "build.sh",
      ".husky/pre-commit",
    };
    declaredFiles = new HashSet<string>(StringComparer.Ordinal)
    {
      projectPath,
      "formal/scope.json",
      "formal/verification/requirements.json",
      "Task/Runner/Nuke/Build.TlaPlus.cs",
      "Task/Runner/Nuke/Build.Build.cs",
      "Task/Runner/Nuke/TlaPlusVerification.cs",
      "Task/Runner/Nuke/FormalVerificationSurface.cs",
      "Task/Runner/Nuke/Nuke.csproj",
      "Task/Runner/Nuke.sln",
      "Task/Runner/Nuke.Analyzers/NukeTargetLocationAnalyzer.cs",
      "build.sh",
      ".husky/pre-commit",
    };
    referenceFiles = new HashSet<string>(StringComparer.Ordinal);
    if (project.RootElement.TryGetProperty("compiler", out var compiler) &&
        compiler.TryGetProperty("references", out var references))
    {
      if (references.ValueKind != JsonValueKind.Array)
        throw new InvalidOperationException("compiler references must be an array");
      foreach (var reference in references.EnumerateArray())
      {
        if (reference.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(reference.GetString()))
          throw new InvalidOperationException("compiler references must contain paths");
        var normalized = NormalizeFromFormal(reference.GetString()!);
        referenceFiles.Add(normalized);
        paths.Add(normalized);
      }
    }

    foreach (var component in componentNames)
    {
      var componentPath = NormalizeFromFormal(component);
      paths.Add(componentPath);
      declaredFiles.Add(componentPath);
      using var document = ReadJson(componentPath);
      if (!document.RootElement.TryGetProperty("id", out var id) ||
          id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString()))
        throw new InvalidOperationException($"{componentPath} must declare a non-empty string id");
      if (!document.RootElement.TryGetProperty("kind", out var kind) ||
          kind.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(kind.GetString()))
        throw new InvalidOperationException($"{componentPath} must declare a non-empty string kind");
      if (!document.RootElement.TryGetProperty("stages", out var stages) ||
          stages.ValueKind != JsonValueKind.Array || stages.GetArrayLength() == 0)
        throw new InvalidOperationException($"{componentPath} must declare a non-empty stages array");

      foreach (var stage in stages.EnumerateArray())
      {
        foreach (var key in new[] { "sources", "models" })
        {
          foreach (var path in StringValues(stage, key))
          {
            var normalized = NormalizeFromFormal(path);
            paths.Add(normalized);
            declaredFiles.Add(normalized);
          }
        }

        foreach (var key in new[] { "config", "scope" })
        {
          var path = OptionalString(stage, key);
          if (path is not null)
          {
            var normalized = NormalizeFromFormal(path);
            paths.Add(normalized);
            declaredFiles.Add(normalized);
          }
        }
      }

      if (!document.RootElement.TryGetProperty("obligations", out var obligations) ||
          obligations.ValueKind != JsonValueKind.Array)
        throw new InvalidOperationException($"{componentPath} must declare an obligations array");
      foreach (var obligation in obligations.EnumerateArray())
      {
        foreach (var path in StringValues(obligation, "inputs"))
        {
          var normalized = NormalizeFromFormal(path);
          paths.Add(normalized);
          declaredFiles.Add(normalized);
        }
      }
    }

    return paths;
  }

  private IEnumerable<string> ChangedReferences(HashSet<string> references)
  {
    var baseline = ReadReferenceBaseline();
    if (baseline is null) return [];
    return references.Where(file => !IsContainerRuntimeReference(file)).Where(file =>
    {
      var path = _root / file;
      return !path.FileExists() ||
             !baseline.TryGetValue(file, out var expected) || Sha256(path) != expected;
    });
  }

  private Dictionary<string, string>? ReadReferenceBaseline()
  {
    if (!_referenceBaseline.FileExists()) return null;
    try
    {
      return JsonSerializer.Deserialize<Dictionary<string, string>>(_referenceBaseline.ReadAllText())
          ?? throw new InvalidOperationException($"compiler-reference baseline is empty: {_referenceBaseline}");
    }
    catch (Exception ex) when (ex is IOException or JsonException)
    {
      throw new InvalidOperationException($"compiler-reference baseline is unreadable: {_referenceBaseline}", ex);
    }
  }

  public void CommitReferenceIdentity()
  {
    _referenceBaseline.Parent.CreateDirectory();
    _referenceBaseline.WriteAllText(JsonSerializer.Serialize(_referenceHashes));
  }

  public void CaptureReferenceIdentity()
  {
    _ = DiscoverPaths(out _, out var references);
    var hostReferences = references.Where(file =>
    {
      var path = _root / file;
      if (path.FileExists()) return true;
      if (IsContainerRuntimeReference(file)) return false;
      throw new InvalidOperationException($"formal compiler reference missing on host: {file}");
    }).ToArray();
    _referenceHashes = hostReferences.ToDictionary(file => file, file => Sha256(_root / file));
  }

  public void RequireReferenceIdentityUnchanged()
  {
    foreach (var pair in _referenceHashes)
    {
      var path = _root / pair.Key;
      if (!path.FileExists() || Sha256(path) != pair.Value)
        throw new InvalidOperationException(
            $"formal compiler reference changed during verification: {pair.Key}");
    }
  }

  // The pinned TlaLink image carries its own ASP.NET runtime. The host
  // pre-commit surface hashes repository references; image-source freshness
  // covers these container-only runtime files instead of requiring them on the
  // host filesystem.
  private static bool IsContainerRuntimeReference(string file) =>
      file.Replace('\\', '/').Contains("/usr/share/dotnet/shared/", StringComparison.Ordinal);

  private static string Sha256(AbsolutePath path) =>
      Convert.ToHexString(SHA256.HashData(path.ReadAllBytes())).ToLowerInvariant();

  private JsonDocument ReadJson(string relativePath)
  {
    var path = _root / relativePath;
    try
    {
      return JsonDocument.Parse(path.ReadAllText());
    }
    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
    {
      throw new InvalidOperationException(
          $"formal pre-commit surface discovery could not read '{relativePath}': {ex.Message}", ex);
    }
  }

  private string NormalizeFromFormal(string path)
  {
    // NUKE002: Git paths are repository-relative; AbsolutePath does not expose
    // the full-path and relative-path normalization needed for declared ../ inputs.
#pragma warning disable NUKE002
    var fullPath = Path.GetFullPath(Path.Combine(_root.ToString(), "formal", path));
    return Path.GetRelativePath(_root.ToString(), fullPath).Replace('\\', '/');
#pragma warning restore NUKE002
  }

  private string GitText(params string[] args) => GitOutput(args).Trim();

  private IReadOnlyList<string> GitPaths(params string[] args)
  {
    var output = GitOutput(args.Concat(new[] { "-z" }).ToArray());
    return output.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToArray();
  }

  private string GitOutput(params string[] args)
  {
    var startInfo = new ProcessStartInfo("git")
    {
      WorkingDirectory = _root.ToString(),
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    foreach (var arg in args) startInfo.ArgumentList.Add(arg);

    using var process = Process.Start(startInfo)
        ?? throw new InvalidOperationException($"could not start git {string.Join(' ', args)}");
    var (stdout, stderr) = TlaPlusVerification.DrainProcess(process);
    if (process.ExitCode != 0)
      throw new InvalidOperationException(
          $"git {string.Join(' ', args)} failed with exit {process.ExitCode}: {stderr.Trim()}");

    return stdout;
  }

  private static bool OnSurface(string file, HashSet<string> paths) =>
      paths.Any(path => file == path || file.StartsWith(path + "/", StringComparison.Ordinal));

  private static IEnumerable<JsonElement> ArrayElements(JsonElement element, string property)
  {
    if (!element.TryGetProperty(property, out var value)) yield break;
    if (value.ValueKind != JsonValueKind.Array)
      throw new InvalidOperationException($"formal component property '{property}' must be an array");
    foreach (var item in value.EnumerateArray()) yield return item;
  }

  private static IEnumerable<string> StringValues(JsonElement element, string property)
  {
    foreach (var item in ArrayElements(element, property))
    {
      if (item.ValueKind != JsonValueKind.String)
        throw new InvalidOperationException($"formal component property '{property}' must contain strings");
      yield return item.GetString()!;
    }
  }

  private static string? OptionalString(JsonElement element, string property)
  {
    if (!element.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
      return null;
    if (value.ValueKind != JsonValueKind.String)
      throw new InvalidOperationException($"formal component property '{property}' must be a string");
    return value.GetString();
  }
}
