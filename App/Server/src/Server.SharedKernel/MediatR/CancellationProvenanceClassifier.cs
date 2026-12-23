namespace Server.SharedKernel.MediatR;

/// <summary>
/// Decodes an OperationCanceledException's cancellation provenance from the
/// token attribution. Shared by the MediatR pipeline's exception handling
/// and the global exception handler so both classification points agree
/// (round-5 §1: consistency across the pipeline and the handler).
///
/// Round-6 §3 — the rules are CAUSALITY rules, not firing-state rules: the
/// classifier establishes which cancellation PRODUCED the exception (the
/// attributed token), not which tokens happen to be cancelled when the
/// exception is observed. The round-5 dominance rule ("the request token's
/// firing dominates — whatever was attributed") mislabelled an internal
/// failure as client cancellation whenever the client disconnected during
/// error propagation: client disconnection, causality of the original
/// failure, and feasibility of response delivery are different properties.
/// The disconnection is a delivery fact; the attribution is the provenance.
///
/// The attributed token is evidence of the cancellation source, not proof
/// of it: an exception may carry a token that did not fire, or no token at
/// all — those worlds classify as <see cref="CancellationProvenance.Unattributed"/>
/// (provenance unestablished) rather than being forced into a provenance.
/// </summary>
public static class CancellationProvenanceClassifier
{
  /// <summary>
  /// Classifies the cancellation. <paramref name="requestToken"/> is the
  /// request's cancellation token (the pipeline's token / the HTTP
  /// request's aborted token) — the attribution reference.
  /// </summary>
  /// <remarks>
  /// Ordered rules (round-6 §3):
  /// <list type="number">
  /// <item>the attributed token IS the request token and has fired — the
  /// client's cancellation produced the exception (confirmed request
  /// cancellation; HTTP 499 carries its evidence);</item>
  /// <item>a DIFFERENT token has fired — an internal cancellation
  /// (deadline, bound or application token) produced the exception; the
  /// client may or may not have disconnected, but disconnection is not the
  /// cause (HTTP 503 family — the client-closed status would mislabel the
  /// provenance);</item>
  /// <item>no cancelled token is attributed (tokenless exception, or a
  /// live attributed token) — handler-originated signalling or an
  /// unestablished provenance; the request token's firing alone does not
  /// manufacture one.</item>
  /// </list>
  /// Multiple cancellation sources: when the request token and an internal
  /// token have both fired, the ATTRIBUTION decides — an exception caused
  /// by the internal token keeps the internal provenance even though the
  /// client has disconnected (the response may be undeliverable; that is
  /// recorded as a delivery fact, not as the failure's provenance).
  /// </remarks>
  public static CancellationProvenance Of(OperationCanceledException exception, CancellationToken requestToken)
  {
    // Rule 1 — confirmed request cancellation: the exception's attributed
    // token IS the request token, and it has fired. The client's
    // cancellation produced this exception.
    if (exception.CancellationToken.IsCancellationRequested
        && exception.CancellationToken.Equals(requestToken))
    {
      return CancellationProvenance.ClientRequest;
    }

    // Rule 2 — attributed internal cancellation: a DIFFERENT token fired.
    // The client's disconnection (if any) is a delivery fact, not the
    // failure's cause — the round-5 dominance rule lived here and is gone.
    if (exception.CancellationToken.IsCancellationRequested)
    {
      return CancellationProvenance.InternalCancellation;
    }

    // Rule 3 — unattributed: no cancelled token is attributed (tokenless
    // exception, or a live attributed token). Handler-originated signalling
    // or an unestablished provenance; the uncertainty is preserved, not
    // forced into a provenance the evidence does not carry.
    return CancellationProvenance.Unattributed;
  }
}
