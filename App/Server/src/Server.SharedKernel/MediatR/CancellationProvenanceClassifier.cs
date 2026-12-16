namespace Server.SharedKernel.MediatR;

/// <summary>
/// Decodes an OperationCanceledException's cancellation provenance from the
/// token attribution. Shared by the MediatR pipeline's exception handling
/// and the global exception handler so both classification points agree
/// (round-5 §1: consistency across the pipeline and the handler).
/// </summary>
public static class CancellationProvenanceClassifier
{
  /// <summary>
  /// Classifies the cancellation. <paramref name="requestToken"/> is the
  /// request's cancellation token (the pipeline's token / the HTTP
  /// request's aborted token) — the attribution reference.
  /// </summary>
  public static CancellationProvenance Of(OperationCanceledException exception, CancellationToken requestToken)
  {
    // The exception carries the token whose cancellation produced it. When
    // that token IS the request token and has fired, the client cancelled.
    if (exception.CancellationToken.IsCancellationRequested
        && exception.CancellationToken.Equals(requestToken))
    {
      return CancellationProvenance.ClientRequest;
    }

    // The request token has fired: the client disconnected — a cancellation
    // observed while it has fired carries the client's provenance (the
    // response goes to a disconnected client regardless of which token
    // fired last).
    if (requestToken.IsCancellationRequested)
    {
      return CancellationProvenance.ClientRequest;
    }

    // A different token fired: an internal cancellation (deadline, bound or
    // application token) — the client is still connected.
    if (exception.CancellationToken.IsCancellationRequested)
    {
      return CancellationProvenance.InternalCancellation;
    }

    // No attributed, cancelled token: handler-originated signalling.
    return CancellationProvenance.Unattributed;
  }
}
