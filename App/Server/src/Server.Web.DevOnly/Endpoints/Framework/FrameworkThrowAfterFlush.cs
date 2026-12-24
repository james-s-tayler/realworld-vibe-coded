using Server.Web.DevOnly.UseCases.Framework;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Framework verification scenario: a command that mutates and flushes, then
/// throws — the original exception must survive and the audit record must
/// state the honest outcome.
/// </summary>
public class FrameworkThrowAfterFlush(IMediator mediator) : Endpoint<FrameworkMarkerRequest>
{
  public override void Configure()
  {
    Post("throw-after-flush");
    Group<TestFramework>();
    Summary(s =>
    {
      s.Summary = "Framework verification - handler exception after flush";
      s.Description = "Persists a mutation, then throws; the mutation rolls back, the exception reaches the caller and the audit record tells the truth.";
    });
  }

  public override async Task HandleAsync(FrameworkMarkerRequest req, CancellationToken cancellationToken)
  {
    var result = await mediator.Send(new FrameworkThrowAfterFlushCommand(req.Marker), cancellationToken);
    await Send.ResultValueAsync(result, cancellationToken);
  }
}
