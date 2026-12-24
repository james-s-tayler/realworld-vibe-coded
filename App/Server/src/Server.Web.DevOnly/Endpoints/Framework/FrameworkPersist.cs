using Server.Web.DevOnly.UseCases.Framework;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Framework verification scenario: a successful command through the real
/// pipeline — the mutation persists and the transaction commits.
/// </summary>
public class FrameworkPersist(IMediator mediator) : Endpoint<FrameworkMarkerRequest>
{
  public override void Configure()
  {
    Post("persist");
    Group<TestFramework>();
    Summary(s =>
    {
      s.Summary = "Framework verification - successful command";
      s.Description = "Persists a mutation and returns success, so the unit of work commits. Used by the functional tests to verify the framework lifecycle end to end.";
    });
  }

  public override async Task HandleAsync(FrameworkMarkerRequest req, CancellationToken cancellationToken)
  {
    var result = await mediator.Send(new FrameworkPersistCommand(req.Marker), cancellationToken);
    await Send.ResultValueAsync(result, cancellationToken);
  }
}
