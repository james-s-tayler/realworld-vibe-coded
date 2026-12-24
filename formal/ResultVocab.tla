----------------------------- MODULE ResultVocab -----------------------------
(***
 Shared Result vocabulary for the Conduit formal specifications
 (Phase 5 — the framework's formal vocabulary). One definition of the
 success rule used by every spec that reasons about Result<T>, so the
 transaction and pipeline specs cannot drift apart on what "success"
 means.

 From the implementation (Server.SharedKernel/Result/Result.cs):

   public bool IsSuccess => Status is ResultStatus.Ok or
       ResultStatus.NoContent or ResultStatus.Created;

 The specs abstract ResultStatus into handler outcome names; the success
 rule is the only part the execution protocol depends on (TransactionBehavior
 and UnitOfWork both branch on it).

 Status -> HTTP mapping (Server.Infrastructure/ResultExtensions.cs):
   Ok->200, Created->201, NoContent->204   (success classes)
   Invalid->400, NotFound->404, Unauthorized->401, Forbidden->403,
   Conflict->409, Error->422, CriticalError->500, Unavailable->503,
   Canceled->499 (the de facto client-closed-request code; D-H —
   cancellation classifies separately from CriticalError).
 The deterministic mapping is exhaustively checkable by parameterised
 tests; the specs use only the success/error class split, where it
 interacts with the execution protocol. An escaped exception bypasses
 the mapping entirely — GlobalExceptionHandler answers 500.
***)

EXTENDS Integers

(* Handler outcome abstraction over ResultStatus. "Success" is the only
   successful outcome (Ok); the rest are unsuccessful. Conflict,
   Unavailable, Critical and Canceled are the exception-mapping targets;
   Failure is a plain unsuccessful Result. "Pending" means not yet
   decided. Canceled (D-H) is an environmental, expected end — an
   unsuccessful Result that is NOT an internal failure. *)
Results == {"Pending", "Success", "Failure", "Conflict", "Unavailable", "Critical", "Canceled"}
SuccessfulResults == {"Success"}
UnsuccessfulResults == {"Failure", "Conflict", "Unavailable", "Critical", "Canceled"}
MappedExceptionResults == {"Conflict", "Unavailable", "Critical", "Canceled"}

IsSuccess(res) == res \in SuccessfulResults
IsUnsuccessful(res) == res \in UnsuccessfulResults

(* Response classes: the protocol-relevant split of the HTTP mapping. *)
ResponseClasses == {"None", "Success", "Error"}
SuccessResponseClasses == {"Success"}

(* The response class for a propagated result: successful results answer
   in the success class (200/201/204), unsuccessful ones in the error
   class (4xx/5xx). *)
ResponseClassOf(res) == IF IsSuccess(res) THEN "Success" ELSE "Error"

=============================================================================