using Server.SharedKernel.MediatR;

namespace Server.UnitTests;

/// <summary>
/// Unit tests for the cancellation provenance classifier (round-5 §1,
/// round-6 §3): the exception TYPE alone does not establish that the client
/// cancelled — the token the cancellation is ATTRIBUTED to decides, and the
/// classification is causal: which cancellation PRODUCED the exception, not
/// which tokens happen to be cancelled at observation time. The classifier
/// is shared by the pipeline's exception handling and the global exception
/// handler, so these pins cover the semantics of both classification points.
/// </summary>
public class CancellationProvenanceTests
{
  [Fact]
  public async Task Of_ClientTokenCancelled_ShouldBeClientRequest()
  {
    // The exception is attributed to the request token, which has fired:
    // the client cancelled — confirmed request cancellation.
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
    // or application token) while the request token is alive: the internal
    // cancellation produced the exception.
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
    // the handler declared the operation's end): no cancelled token is
    // attributed, provenance unestablished.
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
  public async Task Of_RequestTokenFiredButExceptionAttributedElsewhere_ShouldNotReattribute()
  {
    // Round-6 §3 — the round-5 dominance rule is gone. The exception carries
    // a LIVE attributed token (not the request token, not fired): the
    // request token's firing alone does not manufacture a client
    // provenance — no cancelled token is attributed, so the provenance is
    // unestablished. (Regression: the old rule 2 classified this as
    // ClientRequest whenever the request token had fired.)
    using var liveTokenCts = new CancellationTokenSource();
    using var requestCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    var exception = new OperationCanceledException("raised with a live token", liveTokenCts.Token);

    CancellationProvenanceClassifier.Of(exception, requestCts.Token)
        .ShouldBe(CancellationProvenance.Unattributed);
  }

  [Fact]
  public async Task Of_BothTokensFired_InternalAttributionKeepsInternalProvenance()
  {
    // Round-6 §3 — multiple cancellation sources: both tokens fired, the
    // exception attributed to the internal one. The client disconnected
    // during error propagation (a delivery fact), but the internal deadline
    // CAUSED the failure — the provenance stays internal. (Regression: the
    // old dominance rule classified this as ClientRequest.)
    using var requestCts = new CancellationTokenSource();
    using var deadlineCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    await deadlineCts.CancelAsync();
    var exception = new OperationCanceledException("deadline fired", deadlineCts.Token);

    CancellationProvenanceClassifier.Of(exception, requestCts.Token)
        .ShouldBe(CancellationProvenance.InternalCancellation);
  }

  [Fact]
  public async Task Of_BothTokensFiredRequestAttribution_ShouldBeClientRequest()
  {
    // Both tokens fired, the exception attributed to the request token: the
    // client's cancellation produced it — confirmed client cancellation
    // regardless of the other fired token.
    using var requestCts = new CancellationTokenSource();
    using var deadlineCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    await deadlineCts.CancelAsync();
    var exception = new OperationCanceledException("client disconnected", requestCts.Token);

    CancellationProvenanceClassifier.Of(exception, requestCts.Token)
        .ShouldBe(CancellationProvenance.ClientRequest);
  }

  [Fact]
  public async Task Of_TaskCanceledExceptionUnattributed_ShouldBeUnattributed()
  {
    // TaskCanceledException derives from OperationCanceledException (the
    // token-cancellation carrier from awaited tasks) — classification is by
    // attribution, not by the concrete type. TaskCanceledException's public
    // constructors carry no token; a tokenless one attributes nothing, so
    // round-6 §3 classifies it as unattributed (the awaited-task carriers
    // that surface through the request token's firing are attributed and
    // covered by Of_ClientTokenCancelled / the behaviour tests). Regression:
    // the old dominance rule classified the tokenless carrier as
    // ClientRequest.
    using var requestCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    var exception = new TaskCanceledException("task cancelled");

    CancellationProvenanceClassifier.Of(exception, requestCts.Token)
        .ShouldBe(CancellationProvenance.Unattributed);
  }
}
