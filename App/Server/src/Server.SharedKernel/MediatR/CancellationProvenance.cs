namespace Server.SharedKernel.MediatR;

/// <summary>
/// The provenance of a cancellation (round-5 §1): the exception TYPE alone
/// does not establish that the CLIENT cancelled its request — the token the
/// cancellation is attributed to does. An OperationCanceledException carries
/// the token whose cancellation produced it; the classifier decodes that
/// attribution against the request's token, so the pipeline's exception
/// handling and the global exception handler classify consistently instead
/// of mapping every OperationCanceledException to the client-closed status.
/// </summary>
public enum CancellationProvenance
{
  /// <summary>
  /// The request token fired, or the cancellation is attributed to it: the
  /// client cancelled (or disconnected). Classifies as Result.Canceled —
  /// HTTP 499, the de facto client-closed-request status (D-H).
  /// </summary>
  ClientRequest,

  /// <summary>
  /// A NON-request token fired — a server-side operation deadline, an
  /// internal bound or an application token (the sub-attribution belongs to
  /// the source that created it). The client is still connected, so the
  /// client-closed status would mislabel the provenance: classifies as
  /// Result.Unavailable — HTTP 503, the timeout family (consistent with
  /// TimeoutException's mapping). The classifier's rules are ORDERED: the
  /// request token's firing dominates — when both tokens have fired, the
  /// cancellation carries the client's provenance regardless of attribution
  /// (the response goes to a disconnected client). Today's production
  /// sources: the cleanup bound (contained inside the unit of work — on
  /// both the exception and failure paths since round-5 §3) and, for future
  /// deadline sources, this class directly.
  /// </summary>
  InternalCancellation,

  /// <summary>
  /// No CANCELLED token is attributed: an OperationCanceledException raised
  /// without a token (handler-originated cancellation signalling — the
  /// handler declared the operation's end) or carrying a live token.
  /// Classifies as Result.Canceled — the handler's own cancellation
  /// decision, D-H's environmental end.
  /// </summary>
  Unattributed,
}
