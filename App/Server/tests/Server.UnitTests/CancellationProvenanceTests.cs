using Server.SharedKernel.MediatR;

namespace Server.UnitTests;

/// <summary>
/// Unit tests for the cancellation provenance classifier (round-5 §1): the
/// exception TYPE alone does not establish that the client cancelled — the
/// token the cancellation is attributed to decides. The classifier is shared
/// by the pipeline's exception handling and the global exception handler, so
/// these pins cover the semantics of both classification points.
/// </summary>
public class CancellationProvenanceTests
{
  [Fact]
  public async Task Of_ClientTokenCancelled_ShouldBeClientRequest()
  {
    // The exception is attributed to the request token, which has fired:
    // the client cancelled.
    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();
    var exception = new OperationCanceledException("client disconnected", cts.Token);

    CancellationProvenanceClassifier.Of(exception, cts.Token)
        .ShouldBe(CancellationProvenance.ClientRequest);
  }

  [Fact]
  public async Task Of_InternalTokenCancelled_ShouldBeInternalCancellation()
  {
    // The exception is attributed to a NON-request token (a deadline, bound
    // or application token) while the request token is alive: the client is
    // still connected — not the client-closed provenance.
    using var requestCts = new CancellationTokenSource();
    using var deadlineCts = new CancellationTokenSource();
    await deadlineCts.CancelAsync();
    var exception = new OperationCanceledException("deadline fired", deadlineCts.Token);

    CancellationProvenanceClassifier.Of(exception, requestCts.Token)
        .ShouldBe(CancellationProvenance.InternalCancellation);
  }

  [Fact]
  public async Task Of_UnattributedException_ShouldBeUnattributed()
  {
    // A tokenless exception (handler-originated cancellation signalling —
    // the handler declared the operation's end).
    using var requestCts = new CancellationTokenSource();
    var exception = new OperationCanceledException("handler declared the end");

    CancellationProvenanceClassifier.Of(exception, requestCts.Token)
        .ShouldBe(CancellationProvenance.Unattributed);
  }

  [Fact]
  public async Task Of_LiveTokenException_ShouldBeUnattributed()
  {
    // The exception carries a token that has NOT fired and the request token
    // is alive: no cancelled token is attributed — handler signalling.
    using var liveTokenCts = new CancellationTokenSource();
    using var requestCts = new CancellationTokenSource();
    var exception = new OperationCanceledException("raised with a live token", liveTokenCts.Token);

    CancellationProvenanceClassifier.Of(exception, requestCts.Token)
        .ShouldBe(CancellationProvenance.Unattributed);
  }

  [Fact]
  public async Task Of_BothTokensFired_ShouldPreferClientProvenance()
  {
    // Both tokens fired, the exception attributed to the internal one: the
    // request token's firing dominates — the response goes to a disconnected
    // client regardless of which token fired last.
    using var requestCts = new CancellationTokenSource();
    using var deadlineCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    await deadlineCts.CancelAsync();
    var exception = new OperationCanceledException("deadline fired", deadlineCts.Token);

    CancellationProvenanceClassifier.Of(exception, requestCts.Token)
        .ShouldBe(CancellationProvenance.ClientRequest);
  }

  [Fact]
  public async Task Of_TaskCanceledException_ShouldClassifyByAttribution()
  {
    // TaskCanceledException derives from OperationCanceledException (the
    // token-cancellation carrier from awaited tasks) — classification is by
    // attribution, not by the concrete type. TaskCanceledException's public
    // constructors carry no token; the awaited-task carrier surfaces through
    // the request token's firing (the dominance rule), so the subclass
    // classifies as client cancellation exactly like its base.
    using var requestCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    var exception = new TaskCanceledException("task cancelled");

    CancellationProvenanceClassifier.Of(exception, requestCts.Token)
        .ShouldBe(CancellationProvenance.ClientRequest);
  }
}
