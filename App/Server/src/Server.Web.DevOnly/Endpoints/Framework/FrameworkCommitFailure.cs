using Server.Web.DevOnly.UseCases.Framework;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Framework verification scenario: a command whose commit fails — the
/// unit of work records the honest uncertain outcome (D-E).
/// </summary>
public class FrameworkCommitFailure(IMediator mediator) : Endpoint<FrameworkMarkerRequest>
{
  public override void Configure()
  {
    Post("commit-failure");
    Group<TestFramework>();
    Summary(s =>
    {
      s.Summary = "Framework verification - commit failure";
      s.Description = "Flushes a mutation, breaks the connection, and lets the commit fail; the audit record states the uncertain outcome.";
    });
  }

  public override async Task HandleAsync(FrameworkMarkerRequest req, CancellationToken cancellationToken)
  {
    var result = await mediator.Send(new FrameworkCommitFailureCommand(req.Marker), cancellationToken);
    await Send.ResultValueAsync(result, cancellationToken);
  }
}
