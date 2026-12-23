using Server.Web.DevOnly.UseCases.Framework;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Framework verification scenario: a command that BLOCKS on the request
/// token; the test aborts the HTTP request, so the surfaced cancellation is
/// attributed to the request token — a CONFIRMED client cancellation
/// (round-6 §3): the client-closed status (499) carries its evidence here,
/// where the tokenless scenario's unattributed end does not.
/// </summary>
public class FrameworkClientCancellation(IMediator mediator) : Endpoint<FrameworkMarkerRequest>
{
  public override void Configure()
  {
    Post("client-cancellation");
    Group<TestFramework>();
    Summary(s =>
    {
      s.Summary = "Framework verification - client cancellation";
      s.Description = "Persists a mutation, then blocks on the request token; aborting the request classifies the end as a confirmed client cancellation.";
    });
  }

  public override async Task HandleAsync(FrameworkMarkerRequest req, CancellationToken cancellationToken)
  {
    var result = await mediator.Send(new FrameworkClientCancellationCommand(req.Marker), cancellationToken);
    await Send.ResultValueAsync(result, cancellationToken);
  }
}
