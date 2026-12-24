using Server.Web.DevOnly.UseCases.Framework;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Framework verification scenario: a command whose database command exceeds
/// its timeout budget — SQL Server surfaces the timeout as SqlException
/// Number -2 (NOT TimeoutException). Round-6 §3: the timeout family
/// (TimeoutException → Unavailable/503) justifies the same mapping for the
/// command timeout; before the fix it fell through to CriticalError (500),
/// mislabelling a timeout as an internal failure.
/// </summary>
public class FrameworkSqlCommandTimeout(IMediator mediator) : Endpoint<FrameworkMarkerRequest>
{
  public override void Configure()
  {
    Post("sql-command-timeout");
    Group<TestFramework>();
    Summary(s =>
    {
      s.Summary = "Framework verification - SQL command timeout";
      s.Description = "Runs an over-budget database command; the provider's command timeout classifies into the timeout family end to end.";
    });
  }

  public override async Task HandleAsync(FrameworkMarkerRequest req, CancellationToken cancellationToken)
  {
    var result = await mediator.Send(new FrameworkSqlCommandTimeoutCommand(req.Marker), cancellationToken);
    await Send.ResultValueAsync(result, cancellationToken);
  }
}
