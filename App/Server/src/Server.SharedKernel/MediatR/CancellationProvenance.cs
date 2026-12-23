namespace Server.SharedKernel.MediatR;

/// <summary>
/// The provenance of a cancellation (round-5 §1, round-6 §3): the exception
/// TYPE alone does not establish that the CLIENT cancelled its request — the
/// token the cancellation is attributed to does. An OperationCanceledException
/// carries the token whose cancellation produced it; the classifier decodes
/// that attribution against the request's token, so the pipeline's exception
/// handling and the global exception handler classify consistently instead
/// of mapping every OperationCanceledException to the client-closed status.
/// Round-6 §3: the classification is CAUSAL — the attributed token decides,
/// not which tokens happen to be cancelled when the exception is observed.
/// Client disconnection during error propagation is a delivery fact, not a
/// provenance: it never reattributes an internal failure to the client.
/// </summary>
public enum CancellationProvenance
{
  /// <summary>
  /// The cancellation is attributed to the request token, which has fired:
  /// the client cancelled (or disconnected) and PRODUCED this exception —
  /// confirmed request cancellation. Classifies as Result.Canceled — HTTP
  /// 499, the de facto client-closed-request status (D-H); 499's
  /// client-disconnection assertion carries its evidence here (the request
  /// token fired and is the exception's attribution).
  /// </summary>
  ClientRequest,

  /// <summary>
  /// A DIFFERENT token fired — a server-side operation deadline, an internal
  /// bound or an application token (the sub-attribution belongs to the source
  /// that created it). The client may or may not have disconnected, but the
  /// disconnection is not the cause: the client-closed status would mislabel
  /// the provenance, so this classifies as Result.Unavailable — HTTP 503, the
  /// timeout family (consistent with TimeoutException's mapping). When the
  /// request token ALSO fired (the client disconnected during error
  /// propagation), the provenance stays internal: delivery feasibility is a
  /// separate property from causality (round-6 §3). Today's production
  /// sources: the cleanup bound (contained inside the unit of work — on both
  /// the exception and failure paths since round-5 §3) and, for future
  /// deadline sources, this class directly.
  /// </summary>
  InternalCancellation,

  /// <summary>
  /// No CANCELLED token is attributed: an OperationCanceledException raised
  /// without a token (handler-originated cancellation signalling — the
  /// handler declared the operation's end) or carrying a live token. The
  /// provenance is unestablished — there is no evidence of client
  /// cancellation (a fired request token alone does not manufacture one:
  /// HTTP 499 must not assert client disconnection without evidence).
  /// Round-6 §3: classifies as Result.Unavailable — HTTP 503 with an
  /// explicit unattributed-provenance error detail: the handler's own
  /// cancellation end joins the non-client family, and the uncertainty is
  /// preserved in the record instead of being forced into the
  /// client-closed status.
  /// </summary>
  Unattributed,
}
