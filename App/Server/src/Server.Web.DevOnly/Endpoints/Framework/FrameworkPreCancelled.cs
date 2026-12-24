using Server.Web.DevOnly.UseCases.Framework;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Framework verification scenario (round-5 §2): the request token is
/// ALREADY cancelled when the command is sent — the transaction behavior's
/// entry guard must settle it as cancellation WITHOUT acquiring a
/// transaction or executing the handler (no audit record for the
/// correlation). Reuses the persist-then-fail use case: if the attempt were
/// admitted, the handler would run and record; the guard's world records
/// nothing.
/// </summary>
public class FrameworkPreCancelled(IMediator mediator) : Endpoint<FrameworkMarkerRequest>
{
  public override void Configure()
  {
    Post("pre-cancelled");
    Group<TestFramework>();
    Summary(s =>
    {
      s.Summary = "Framework verification - pre-cancelled command";
      s.Description = "Sends the command with an already-cancelled request token; the admission guard settles it as cancellation without an attempt.";
    });
  }

  public override async Task HandleAsync(FrameworkMarkerRequest req, CancellationToken cancellationToken)
  {
    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();

    var result = await mediator.Send(new FrameworkPersistThenFailCommand(req.Marker), cts.Token);
    await Send.ResultValueAsync(result, cancellationToken);
  }
}
