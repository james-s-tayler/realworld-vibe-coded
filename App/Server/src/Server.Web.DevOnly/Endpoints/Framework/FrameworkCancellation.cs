using Server.Web.DevOnly.UseCases.Framework;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Framework verification scenario: a command cancelled mid-handler — the
/// exception must classify as cancellation (HTTP 499), not a critical error.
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
