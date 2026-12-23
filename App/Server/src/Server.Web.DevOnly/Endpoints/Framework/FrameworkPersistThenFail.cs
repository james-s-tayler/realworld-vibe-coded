using Server.Web.DevOnly.UseCases.Framework;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Framework verification scenario: a command that mutates and flushes, then
/// fails — the flushed mutation must be rolled back.
/// </summary>
public class FrameworkPersistThenFail(IMediator mediator) : Endpoint<FrameworkMarkerRequest>
{
  public override void Configure()
  {
    Post("persist-then-fail");
    Group<TestFramework>();
    Summary(s =>
    {
      s.Summary = "Framework verification - unsuccessful command after flush";
      s.Description = "Persists a mutation, then returns an unsuccessful result, so the unit of work rolls the mutation back.";
    });
  }

  public override async Task HandleAsync(FrameworkMarkerRequest req, CancellationToken cancellationToken)
  {
    var result = await mediator.Send(new FrameworkPersistThenFailCommand(req.Marker), cancellationToken);
    await Send.ResultValueAsync(result, cancellationToken);
  }
}
