using Server.Web.DevOnly.UseCases.Framework;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Framework verification scenario: a command that throws a TOKENLESS
/// OperationCanceledException mid-handler while the request's aborted token
/// is alive — the end's provenance is UNATTRIBUTED (no cancelled token
/// produced it). Round-6 §3: the unattributed end joins the non-client
/// family (503 with the cancellationProvenance detail), NOT the
/// client-disconnection 499 — 499 asserts disconnection, and there is no
/// evidence of it here. The confirmed client cancellation lives in the
/// client-cancellation scenario.
/// </summary>
public class FrameworkCancellation(IMediator mediator) : Endpoint<FrameworkMarkerRequest>
{
  public override void Configure()
  {
    Post("cancellation");
    Group<TestFramework>();
    Summary(s =>
    {
      s.Summary = "Framework verification - cancelled command";
      s.Description = "Persists a mutation, then observes cancellation; the request classifies as cancellation end to end.";
    });
  }

  public override async Task HandleAsync(FrameworkMarkerRequest req, CancellationToken cancellationToken)
  {
    var result = await mediator.Send(new FrameworkCancellationCommand(req.Marker), cancellationToken);
    await Send.ResultValueAsync(result, cancellationToken);
  }
}
