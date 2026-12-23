using Server.Web.DevOnly.UseCases.Framework;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// DevOnly scenario: a transient failure retries the complete transaction
/// attempt through the production execution strategy.
/// </summary>
public class FrameworkRetry(IMediator mediator) : Endpoint<FrameworkRetryRequest>
{
  public override void Configure()
  {
    Post("retry");
    Group<TestFramework>();
    Summary(s =>
    {
      s.Summary = "Framework verification - transient retry";
      s.Description = "Retries a transient failure through the real pipeline and commits exactly one mutation.";
    });
  }

  public override async Task HandleAsync(FrameworkRetryRequest req, CancellationToken cancellationToken)
  {
    var result = await mediator.Send(new FrameworkRetryCommand(req.Marker, req.Scenario ?? "transient-once", req.LookupKey), cancellationToken);
    await Send.ResultValueAsync(result, cancellationToken);
  }
}
