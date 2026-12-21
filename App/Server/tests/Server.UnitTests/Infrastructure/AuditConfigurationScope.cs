using Audit.Core;

namespace Server.UnitTests.Infrastructure;

/// <summary>
/// Isolation fixture for Audit.NET's global Configuration (round-6 §6).
/// Configuration is process-wide static state: a test that configures it
/// (data provider, custom actions) mutates state every later test in the
/// assembly would inherit unless it is restored. Disposing this scope
/// <see cref="Configuration.Reset"/>s the whole configuration — providers,
/// policies and every custom-action queue — back to the defaults each test
/// expects to start from (Reset's contract: "resets all the global
/// configurations to its default values; will also remove all the custom
/// actions").
///
/// Mutation attribution (round-6 §6): UnitOfWorkTests is the only test class
/// in this assembly that mutates the global Configuration (verified by
/// sweep — no other class calls Configuration.Setup / AddCustomAction /
/// Reset). xUnit runs one class's tests sequentially (a class is its own
/// collection), and the sibling test assemblies run in their own processes
/// (parallelizeAssembly) — so the restore is exact for this assembly's
/// execution model, and parallel execution needs no wider mechanism.
/// </summary>
internal sealed class AuditConfigurationScope : IDisposable
{
  public void Dispose() => Configuration.Reset();
}
