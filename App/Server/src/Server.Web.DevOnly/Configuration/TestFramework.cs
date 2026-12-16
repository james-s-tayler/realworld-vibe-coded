namespace Server.Web.DevOnly.Configuration;

/// <summary>
/// DevOnly subgroup hosting the framework verification scenarios (round-4
/// prompt §2): controlled command scenarios that drive the real request
/// pipeline — transaction lifecycle, cancellation classification and audit
/// outcome — so production defects and formal counterexamples are verified
/// through actual execution instead of artificial code.
/// </summary>
public sealed class TestFramework : SubGroup<DevOnly>
{
  public const string ROUTE = "test-framework";

  public TestFramework()
  {
    Configure(ROUTE, ep =>
    {
      ep.AllowAnonymous();
    });
  }
}
