using System.Diagnostics;
using System.Text.Json.Nodes;
using Nuke;
using Nuke.Common.IO;
using Xunit;

namespace BuildTests;

public class FormalVerificationSurfaceTests
{
  private const string ImplementationPath =
      "App/Server/src/Server.SharedKernel/MediatR/Implementation.cs";
  private const string ErrorDetailPath =
      "App/Server/src/Server.SharedKernel/Result/ErrorDetail.cs";

  [Fact]
  public void EvaluateRejectsUnstagedImplementationWhenAnotherSurfaceFileIsStaged()
  {
    var root = CreateRepo();
    try
    {
      Write(root, "formal/Model.tla", "model A");
      RunGit(root, "add", "formal/Model.tla");
      Write(root, ImplementationPath, "implementation B");

      var decision = new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate();

      Xunit.Assert.True(decision.HasStagedChanges);
      Xunit.Assert.Contains(ImplementationPath, decision.DirtyFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateDetectsUntrackedDeclaredInput()
  {
    var root = CreateRepo();
    try
    {
      const string untrackedPath = "App/Server/src/Server.SharedKernel/MediatR/NewImplementation.cs";
      Write(root, "formal/Model.tla", "model A");
      RunGit(root, "add", "formal/Model.tla");
      Write(root, untrackedPath, "untracked implementation");

      var decision = new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate();

      Xunit.Assert.Contains(untrackedPath, decision.DirtyFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateDetectsDirtyInputWithoutAStagedSurfaceHit()
  {
    var root = CreateRepo();
    try
    {
      Write(root, "README.md", "unrelated staged change");
      RunGit(root, "add", "README.md");
      Write(root, ImplementationPath, "unstaged declared input");

      var decision = new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate();

      Xunit.Assert.False(decision.HasStagedChanges);
      Xunit.Assert.Contains(ImplementationPath, decision.DirtyFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateDetectsPartiallyStagedInput()
  {
    var root = CreateRepo();
    try
    {
      Write(root, ImplementationPath, "staged version");
      RunGit(root, "add", ImplementationPath);
      Write(root, ImplementationPath, "worktree version");

      var decision = new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate();

      Xunit.Assert.Contains(ImplementationPath, decision.StagedFiles);
      Xunit.Assert.Contains(ImplementationPath, decision.DirtyFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateDetectsRenamedDeclaredInput()
  {
    var root = CreateRepo();
    try
    {
      const string renamedPath = "App/Server/src/Server.SharedKernel/MediatR/RenamedImplementation.cs";
      RunGit(root, "mv", ImplementationPath, renamedPath);

      var decision = new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate();

      Xunit.Assert.Contains(ImplementationPath, decision.StagedFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateIncludesTransitiveResultSources()
  {
    var root = CreateRepo();
    try
    {
      Write(root, ErrorDetailPath, "changed transitive source");
      RunGit(root, "add", ErrorDetailPath);

      var decision = new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate();

      Xunit.Assert.Contains(ErrorDetailPath, decision.StagedFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateIncludesTransitivePersistenceSources()
  {
    var root = CreateRepo();
    try
    {
      const string persistencePath = "App/Server/src/Server.SharedKernel/Persistence/IUnitOfWork.cs";
      Write(root, persistencePath, "changed transitive source");
      RunGit(root, "add", persistencePath);

      var decision = new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate();

      Xunit.Assert.Contains(persistencePath, decision.StagedFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateDetectsIgnoredDeclaredInput()
  {
    var root = CreateRepo();
    try
    {
      Write(root, ".gitignore", ImplementationPath + "\n");
      RunGit(root, "rm", "--cached", ImplementationPath);

      var decision = new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate();

      Xunit.Assert.Contains(ImplementationPath, decision.DirtyFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateFailsClosedOnMalformedComponent()
  {
    var root = CreateRepo();
    try
    {
      Write(root, "formal/component.json", "{not-json");
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate());
      Xunit.Assert.Contains("surface discovery", exception.Message);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateFailsClosedOnIncompleteComponent()
  {
    var root = CreateRepo();
    try
    {
      Write(root, "formal/component.json", "{}");
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate());
      Xunit.Assert.Contains("id", exception.Message);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateFailsClosedOnGitFailure()
  {
    var root = CreateRepo();
    try
    {
      Directory.Delete(Path.Combine(root, ".git"), true);
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate());
      Xunit.Assert.Contains("git", exception.Message);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateDetectsModifiedIgnoredCompilerReference()
  {
    var root = CreateRepo();
    try
    {
      Write(root, ".gitignore", "[Bb]in/\n.nuke/temp/\n");
      const string reference = "App/Server/src/Server.Web/bin/Debug/net10.0/Fixture.dll";
      var projectPath = Path.Combine(root, "formal", "tlalink.project.json");
      var project = JsonNode.Parse(File.ReadAllText(projectPath))!.AsObject();
      project["compiler"] = new JsonObject
      {
        ["references"] = new JsonArray("../App/Server/src/Server.Web/bin/Debug/net10.0/Fixture.dll")
      };
      File.WriteAllText(projectPath, project.ToJsonString());
      Write(root, reference, "original");
      RunGit(root, "add", ".");
      RunGit(root, "commit", "-m", "reference fixture");

      var surface = new FormalVerificationSurface(AbsolutePath.Create(root));
      surface.CaptureReferenceIdentity();
      surface.CommitReferenceIdentity();
      Write(root, reference, "modified");
      Write(root, ImplementationPath, "staged change");
      RunGit(root, "add", ImplementationPath);

      var decision = surface.Evaluate();

      Xunit.Assert.Contains(reference, decision.DirtyFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void ContainerRuntimeReferencesDoNotRequireHostFiles()
  {
    var root = CreateRepo();
    try
    {
      var projectPath = Path.Combine(root, "formal", "tlalink.project.json");
      var project = JsonNode.Parse(File.ReadAllText(projectPath))!.AsObject();
      project["compiler"] = new JsonObject
      {
        ["references"] = new JsonArray(
            "/usr/share/dotnet/shared/Microsoft.AspNetCore.App/10.0.7/ContainerOnly.dll")
      };
      File.WriteAllText(projectPath, project.ToJsonString());

      var surface = new FormalVerificationSurface(AbsolutePath.Create(root));
      surface.CaptureReferenceIdentity();
      surface.CommitReferenceIdentity();
      var decision = surface.Evaluate();

      Xunit.Assert.DoesNotContain("ContainerOnly.dll", decision.DirtyFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void RequireIndexIdentityUnchangedRejectsChangedContentsWithSameStagedFilenames()
  {
    var root = CreateRepo();
    try
    {
      Write(root, ImplementationPath, "staged version");
      RunGit(root, "add", ImplementationPath);
      var surface = new FormalVerificationSurface(AbsolutePath.Create(root));
      var before = surface.Evaluate();

      Write(root, ImplementationPath, "changed staged version");
      RunGit(root, "add", ImplementationPath);
      var after = surface.Evaluate();

      Xunit.Assert.True(before.StagedFiles.SequenceEqual(after.StagedFiles));
      Xunit.Assert.NotEqual(before.IndexTree, after.IndexTree);
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => surface.RequireIndexIdentityUnchanged(before));
      Xunit.Assert.Contains("index content", exception.Message);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void EvaluateHandlesNulDelimitedUnusualFilenames()
  {
    var root = CreateRepo();
    try
    {
      const string unusualPath =
          "App/Server/src/Server.SharedKernel/MediatR/Implementation with space\nand newline.cs";
      Write(root, unusualPath, "unusual filename");
      RunGit(root, "add", unusualPath);

      var decision = new FormalVerificationSurface(AbsolutePath.Create(root)).Evaluate();

      Xunit.Assert.Contains(unusualPath, decision.StagedFiles);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  private static string CreateRepo()
  {
    var root = Path.Combine(Path.GetTempPath(), "conduit-formal-surface-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    RunGit(root, "init", "-q");
    RunGit(root, "config", "user.email", "formal-tests@example.com");
    RunGit(root, "config", "user.name", "Formal Tests");
    Write(root, "formal/tlalink.project.json", "{\"components\":[\"component.json\"]}");
    Write(root, "formal/component.json",
        "{\"id\":\"fixture\",\"kind\":\"project-component\",\"stages\":[{\"sources\":[\"../App/Server/src/Server.SharedKernel/MediatR/Implementation.cs\",\"../App/Server/src/Server.SharedKernel/MediatR/NewImplementation.cs\"]}],\"obligations\":[]}");
    Write(root, "formal/Model.tla", "model original");
    Write(root, ImplementationPath, "implementation original");
    Write(root, ErrorDetailPath, "error detail original");
    RunGit(root, "add", ".");
    RunGit(root, "commit", "-m", "initial");
    return root;
  }

  private static void Write(string root, string relativePath, string content)
  {
    var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, content);
  }

  private static void RunGit(string root, params string[] args)
  {
    var startInfo = new ProcessStartInfo("git")
    {
      WorkingDirectory = root,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    foreach (var arg in args) startInfo.ArgumentList.Add(arg);
    using var process = Process.Start(startInfo)
        ?? throw new InvalidOperationException("could not start git");
    var (stdout, stderr) = TlaPlusVerification.DrainProcess(process);
    if (process.ExitCode != 0)
      throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stdout}{stderr}");
  }
}
