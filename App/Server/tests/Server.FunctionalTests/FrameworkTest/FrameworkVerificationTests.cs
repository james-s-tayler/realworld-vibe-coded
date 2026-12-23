using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Server.Infrastructure.Data;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;
using Server.Web.DevOnly.Configuration;
using Server.Web.DevOnly.Endpoints.Framework;
using Server.Web.DevOnly.UseCases.Framework;

namespace Server.FunctionalTests.FrameworkTest;

/// <summary>
/// Round-4 framework verification scenarios through the real pipeline:
/// the formal counterexamples and production defects (D-X, D-E, D-H) are
/// translated into controlled DevOnly scenarios, then verified by
/// independent observation — raw SQL for the database state, the audit
/// files for the recorded outcome. No artificial harness code: the same
/// endpoints, behaviors and unit of work serve production requests.
/// </summary>
// SRV007: the framework scenarios POST a marker body and a correlation header
// through a tenant's raw HttpClient; the typed-client generators do not cover
// these DevOnly scenario endpoints.
#pragma warning disable SRV007
public class FrameworkVerificationTests(ApiFixture apiFixture, ITestOutputHelper output) : AppTestBase(apiFixture, output)
{
  private static readonly string PersistRoute = $"/{DevOnly.ROUTE}/{TestFramework.ROUTE}/persist";
  private static readonly string PersistThenFailRoute = $"/{DevOnly.ROUTE}/{TestFramework.ROUTE}/persist-then-fail";
  private static readonly string ThrowAfterFlushRoute = $"/{DevOnly.ROUTE}/{TestFramework.ROUTE}/throw-after-flush";
  private static readonly string CancellationRoute = $"/{DevOnly.ROUTE}/{TestFramework.ROUTE}/cancellation";
  private static readonly string CommitFailureRoute = $"/{DevOnly.ROUTE}/{TestFramework.ROUTE}/commit-failure";
  private static readonly string PreCancelledRoute = $"/{DevOnly.ROUTE}/{TestFramework.ROUTE}/pre-cancelled";
  private static readonly string ClientCancellationRoute = $"/{DevOnly.ROUTE}/{TestFramework.ROUTE}/client-cancellation";
  private static readonly string SqlCommandTimeoutRoute = $"/{DevOnly.ROUTE}/{TestFramework.ROUTE}/sql-command-timeout";
  private static readonly string RetryRoute = $"/{DevOnly.ROUTE}/{TestFramework.ROUTE}/retry";

  [Fact]
  public async Task SuccessfulCommand_PersistsTheMutationAndRecordsCommitted()
  {
    // Arrange
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    var auditDirectory = ResolveAuditDirectory();
    var auditFilesBefore = Directory.GetFiles(auditDirectory, "audit_*.json").ToHashSet();

    var client = await TenantClientAsync();

    // Act
    var (response, content) = await PostScenarioAsync(client, PersistRoute, marker, correlationId);

    // Assert — the mutation survives and the audit record says so.
    response.StatusCode.ShouldBe(HttpStatusCode.OK);
    var username = JsonSerializer.Deserialize<string>(content);
    username.ShouldNotBeNull();
    username.ShouldBe($"framework-{marker}");
    (await AuthorExistsAsync(username)).ShouldBeTrue("the committed mutation must be visible in the database");

    var record = FindTransactionRecord(auditDirectory, auditFilesBefore, correlationId);
    record.ShouldNotBeNull("the request's audit record must exist");
    GetField(record.Value, "TransactionStatus").ShouldBe("Committed");
    GetField(record.Value, "ResultStatus").ShouldBe("Ok");
  }

  [Fact]
  public async Task UnsuccessfulCommand_AfterFlush_RollsBackTheMutationAndRecordsRolledBack()
  {
    // Arrange
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    var auditDirectory = ResolveAuditDirectory();
    var auditFilesBefore = Directory.GetFiles(auditDirectory, "audit_*.json").ToHashSet();

    var client = await TenantClientAsync();

    // Act
    var (response, content) = await PostScenarioAsync(client, PersistThenFailRoute, marker, correlationId);

    // Assert — the flushed mutation does not survive, and the record is honest.
    response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    var problem = DeserializeProblemDetails(content);
    problem.ShouldNotBeNull();
    problem.Errors.ShouldNotBeEmpty();
    problem.Errors.Single(e => e.Name == "frameworkVerification").Reason
      .ShouldBe("the command failed after flushing its mutation");

    (await AuthorExistsAsync($"framework-{marker}")).ShouldBeFalse("the rolled-back mutation must not be visible");

    var record = FindTransactionRecord(auditDirectory, auditFilesBefore, correlationId);
    record.ShouldNotBeNull("the request's audit record must exist");
    GetField(record.Value, "TransactionStatus").ShouldBe("RolledBack");
    GetField(record.Value, "ResultStatus").ShouldBe("Error");
  }

  [Fact]
  public async Task HandlerException_AfterFlush_RollsBackAndRecordsTheHonestOutcome()
  {
    // Arrange
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    var auditDirectory = ResolveAuditDirectory();
    var auditFilesBefore = Directory.GetFiles(auditDirectory, "audit_*.json").ToHashSet();

    var client = await TenantClientAsync();

    // Act
    var (response, content) = await PostScenarioAsync(client, ThrowAfterFlushRoute, marker, correlationId);

    // Assert — D-E: the exception path records a truthful outcome instead of
    // discarding; the original exception reaches the caller.
    response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
    var problem = DeserializeProblemDetails(content);
    problem.ShouldNotBeNull();
    problem.Errors.ShouldNotBeEmpty();
    problem.Errors.Single(e => e.Name == "invalidOperationException").Reason
      .ShouldBe(FrameworkThrowAfterFlushHandler.FailureMessage);

    (await AuthorExistsAsync($"framework-{marker}")).ShouldBeFalse("the exception path must roll the flushed mutation back");

    var record = FindTransactionRecord(auditDirectory, auditFilesBefore, correlationId);
    record.ShouldNotBeNull("the exception path must record an outcome, not discard it (D-E)");
    GetField(record.Value, "TransactionStatus").ShouldBe("RolledBack");

    // The handler exception is classified by the pipeline's exception handling
    // BEFORE the unit of work sees it, so the record carries the classified
    // result status. The Exception field belongs to exceptions that reach the
    // unit of work directly (the commit-failure scenario below, and the unit
    // tests that drive the unit of work without the pipeline).
    GetField(record.Value, "ResultStatus").ShouldBe("CriticalError");
    GetField(record.Value, "Exception").ShouldBeNull();
  }

  [Fact]
  public async Task UnattributedCancellation_EndToEnd_JoinsTheNonClientFamily()
  {
    // Arrange — round-6 §3: the DevOnly handler throws a TOKENLESS
    // OperationCanceledException while the request's aborted token is alive
    // (the client never disconnected). There is no evidence of client
    // cancellation, so the client-closed status (499) must not be used —
    // the handler-originated end joins the non-client family (503) and the
    // uncertainty is preserved in the provenance detail. Regression: the
    // round-5 semantics mapped this world to Canceled/499 via the dominance
    // rule.
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    var auditDirectory = ResolveAuditDirectory();
    var auditFilesBefore = Directory.GetFiles(auditDirectory, "audit_*.json").ToHashSet();

    var client = await TenantClientAsync();

    // Act
    var (response, content) = await PostScenarioAsync(client, CancellationRoute, marker, correlationId);

    // Assert — 503 (the non-client family), not 499: 499 asserts client
    // disconnection, and here there is no evidence of it.
    response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    var problem = DeserializeProblemDetails(content);
    problem.ShouldNotBeNull();
    problem.Errors.ShouldNotBeEmpty();
    problem.Errors.Single(e => e.Name == "operationCanceledException").Reason
      .ShouldBe(FrameworkCancellationHandler.CancellationMessage);
    problem.Errors.Single(e => e.Name == "cancellationProvenance").Reason
      .ShouldContain("unattributed");

    (await AuthorExistsAsync($"framework-{marker}")).ShouldBeFalse("the cancelled attempt must roll its flushed mutation back");

    var record = FindTransactionRecord(auditDirectory, auditFilesBefore, correlationId);
    record.ShouldNotBeNull("the cancelled attempt must still record its outcome");
    GetField(record.Value, "TransactionStatus").ShouldBe("RolledBack");
    GetField(record.Value, "ResultStatus").ShouldBe("Unavailable");
  }

  [Fact]
  public async Task ClientCancellation_EndToEnd_ClassifiesAsClientRequest()
  {
    // Arrange — round-6 §3's distinction, end to end: this handler BLOCKS on
    // the request token (Task.Delay on the pipeline's token); the test
    // aborts the HTTP request, so the request token fires and the surfaced
    // cancellation is attributed to it — a CONFIRMED client cancellation.
    // The audit record (the observation that survives the abort: the client
    // is gone, the response has no reader) must carry the client provenance.
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    var auditDirectory = ResolveAuditDirectory();
    var auditFilesBefore = Directory.GetFiles(auditDirectory, "audit_*.json").ToHashSet();

    var client = await TenantClientAsync();
    using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

    // Act — abort the request mid-handler; the client-side send cancels.
    using (var request = new HttpRequestMessage(HttpMethod.Post, ClientCancellationRoute)
    {
      Content = JsonContent.Create(new FrameworkMarkerRequest(marker)),
    })
    {
      request.Headers.Add("x-correlation-id", correlationId);
      try
      {
        await client.SendAsync(request, abortCts.Token);
      }
      catch (OperationCanceledException)
      {
        // The client aborted — expected: the request token fires, the
        // handler's awaited task observes it, and the 499 response has no
        // reader.
      }
    }

    // Assert — bounded wait for the record (the UoW settles after the abort).
    JsonElement? record = null;
    for (var attempt = 0; attempt < 50 && record is null; attempt++)
    {
      record = FindTransactionRecord(auditDirectory, auditFilesBefore, correlationId);
      if (record is null)
      {
        await Task.Delay(100, TestContext.Current.CancellationToken);
      }
    }

    record.ShouldNotBeNull("the cancelled attempt must record its outcome");
    GetField(record.Value, "TransactionStatus").ShouldBe("RolledBack");
    GetField(record.Value, "ResultStatus").ShouldBe("Canceled", "the request-token cancellation carries the client provenance (499 family)");

    (await AuthorExistsAsync($"framework-{marker}")).ShouldBeFalse("the cancelled attempt must roll its flushed mutation back");
  }

  [Fact]
  public async Task SqlCommandTimeout_EndToEnd_JoinsTheTimeoutFamily()
  {
    // Arrange — round-6 §3: SQL Server's command timeout surfaces as
    // SqlException Number -2 (NOT TimeoutException). The existing timeout
    // contract (TimeoutException -> Unavailable/503) justifies the same
    // mapping for the command timeout; before the fix it fell through to
    // CriticalError (500), mislabelling a timeout as an internal failure.
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    var auditDirectory = ResolveAuditDirectory();
    var auditFilesBefore = Directory.GetFiles(auditDirectory, "audit_*.json").ToHashSet();

    var client = await TenantClientAsync();

    // Act
    var (response, content) = await PostScenarioAsync(client, SqlCommandTimeoutRoute, marker, correlationId);

    // Assert — the timeout family (503), the same family TimeoutException maps to.
    response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);

    (await AuthorExistsAsync($"framework-{marker}")).ShouldBeFalse("the timed-out attempt must not leave a mutation behind");

    var record = FindTransactionRecord(auditDirectory, auditFilesBefore, correlationId);
    record.ShouldNotBeNull("the timed-out attempt must record its outcome");
    GetField(record.Value, "TransactionStatus").ShouldBe("RolledBack");
    GetField(record.Value, "ResultStatus").ShouldBe("Unavailable");
  }

  [Fact]
  public async Task PreCancelledCommand_SettlesAsCancellationWithoutAttempt()
  {
    // Arrange — round-5 §2's admission boundary: the request token is ALREADY
    // cancelled when the command is sent. The transaction behavior's entry
    // guard must settle it as cancellation WITHOUT acquiring a transaction or
    // executing the handler. (The scenario reuses the persist-then-fail use
    // case: had the attempt been admitted, the handler would have run and
    // recorded — the guard's world records nothing.)
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();

    var client = await TenantClientAsync();

    // Act
    var (response, content) = await PostScenarioAsync(client, PreCancelledRoute, marker, correlationId);

    // Assert — the request classifies as cancellation (499)...
    ((int)response.StatusCode).ShouldBe(499, "the admission guard's cancellation must map to the client-closed-request status");
    var problem = DeserializeProblemDetails(content);
    problem.ShouldNotBeNull();
    problem.Errors.ShouldNotBeEmpty();
    problem.Errors.Single(e => e.Name == "cancellationProvenance").Reason
      .ShouldBe("the request was already cancelled at transaction entry — no transaction acquired, no handler executed");

    // ...and NO attempt was made: no handler execution, no outcome record.
    // Regression: against the guard-less behaviour the handler runs and the
    // record exists (RolledBack/Canceled).
    (await AuthorExistsAsync($"framework-{marker}")).ShouldBeFalse("the guard's world executes no handler");
  }

  [Fact]
  public async Task CommitFailure_RecordsTheUncertainOutcomeWithTheExceptionField()
  {
    // Arrange
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    var auditDirectory = ResolveAuditDirectory();
    var auditFilesBefore = Directory.GetFiles(auditDirectory, "audit_*.json").ToHashSet();

    var client = await TenantClientAsync();

    // Act
    var (response, content) = await PostScenarioAsync(client, CommitFailureRoute, marker, correlationId);

    // Assert — D-E's strongest form: the commit exception reaches the unit of
    // work directly; the record persists WITHOUT a classification (the
    // cleanup could not confirm — honestly absent) and WITH the exception.
    response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);

    (await AuthorExistsAsync($"framework-{marker}")).ShouldBeFalse("the failed commit must not leave the mutation behind");

    var record = FindTransactionRecord(auditDirectory, auditFilesBefore, correlationId);
    record.ShouldNotBeNull("the failed commit must still record its outcome (D-E)");
    GetField(record.Value, "TransactionStatus").ShouldBeNull("an unconfirmed cleanup leaves the classification honestly absent");
    GetField(record.Value, "Exception").ShouldNotBeNull("the record carries the exception that reached the unit of work");
  }

  [Theory]
  [InlineData("transient-once", 200, 2, 1)]
  [InlineData("transient-always", 503, 2, 0)]
  [InlineData("deterministic-once", 500, 1, 0)]
  [InlineData("sql-deadlock-once", 200, 2, 1)]
  [InlineData("sql-unrelated-once", 500, 1, 0)]
  [InlineData("wrapped-transient-once", 200, 2, 1)]
  [InlineData("wrapped-deterministic-once", 500, 1, 0)]
  [InlineData("commit-ack-lost-once", 200, 1, 1)]
  public async Task RetryScenarios_ObserveExpectedAttemptAndDurableOutcome(
      string scenario, int expectedStatus, int expectedAttempts, int expectedCount)
  {
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    FrameworkRetryHandler.Reset(marker);
    var client = await TenantClientAsync();

    var (response, content) = await PostRetryScenarioAsync(client, scenario, marker, correlationId);

    response.StatusCode.ShouldBe((HttpStatusCode)expectedStatus);
    FrameworkRetryHandler.AttemptsFor(marker).ShouldBe(expectedAttempts);
    var username = $"framework-{marker}";
    (await AuthorCountAsync(username)).ShouldBe(expectedCount);
    if (expectedStatus == 200)
    {
      JsonSerializer.Deserialize<string>(content).ShouldBe(username);
    }
  }

  [Fact]
  public async Task NonIdempotentCommitAcknowledgementLoss_RecoversOriginalOutcomeWithoutDuplicateEffect()
  {
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    var tenant = await Fixture.RegisterTenantAsync();
    var client = tenant.Users[0].Client;
    var username = tenant.Users[0].Email;
    var initialBioLength = await NonIdempotentBioLengthAsync(username, tenant.Users[0].Email);

    var (response, content) = await PostRetryScenarioAsync(
        client, "non-idempotent-ack-lost-once", marker, correlationId, lookupKey: username);

    response.StatusCode.ShouldBe(HttpStatusCode.OK);
    FrameworkRetryHandler.AttemptsFor(marker).ShouldBe(1);
    var recoveredUsername = JsonSerializer.Deserialize<string>(content);
    recoveredUsername.ShouldBe(username);
    (await NonIdempotentBioLengthAsync(username, tenant.Users[0].Email)).ShouldBe(
        initialBioLength + 1,
        "the durable non-idempotent value must be incremented exactly once");

    var resultJson = await CommandResultJsonAsync(correlationId);
    resultJson.ShouldNotBeNull();
    var recoveredResult = CommandResultSerializer.Deserialize<string>(resultJson!);
    recoveredResult.Status.ShouldBe(ResultStatus.Ok);
    recoveredResult.Value.ShouldBe(recoveredUsername);
  }

  [Fact]
  public async Task RetryScenarios_EntityEventsCarryDistinctAttemptIdentities()
  {
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    FrameworkRetryHandler.Reset(marker);
    var auditDirectory = ResolveAuditDirectory();
    var auditFilesBefore = Directory.GetFiles(auditDirectory, "audit_*.json").ToHashSet();
    var client = await TenantClientAsync();

    var (response, _) = await PostRetryScenarioAsync(client, "transient-once", marker, correlationId);

    response.StatusCode.ShouldBe(HttpStatusCode.OK);
    var transactionRecords = FindTransactionRecords(auditDirectory, auditFilesBefore, correlationId);
    transactionRecords.Count.ShouldBe(2, "each execution attempt records its own transaction outcome");
    var entityEvents = await FindEntityEventsAsync(auditDirectory, auditFilesBefore, correlationId);
    entityEvents.ShouldNotBeEmpty("both rolled-back and committed attempts must have entity audit records");
    var attemptIds = entityEvents.Select(e => GetField(e, "AttemptId")).ToArray();
    foreach (var attemptId in attemptIds)
    {
      attemptId.ShouldNotBeNull();
      Guid.TryParse(attemptId, out var parsedAttemptId).ShouldBeTrue();
      parsedAttemptId.ShouldNotBe(Guid.Empty);
    }

    attemptIds.Distinct().Count().ShouldBe(2, "each execution attempt needs its own audit identity");
    transactionRecords.Select(e => GetField(e, "AttemptId")).Distinct().Count().ShouldBe(
      2,
      "transaction records must preserve the same independent attempt identities");
    transactionRecords.Select(e => GetField(e, "AttemptId")).ShouldBeSubsetOf(attemptIds);
  }

  [Fact]
  public async Task Resubmission_WithTheSameLogicalIdentity_RecoversTheOriginalOutcome()
  {
    var marker = NewMarker();
    var commandId = Guid.NewGuid();
    var client = await TenantClientAsync();

    var first = await PostRetryScenarioAsync(
        client, "transient-once", marker, Guid.NewGuid().ToString(), idempotencyKey: commandId);
    var second = await PostRetryScenarioAsync(
        client, "transient-once", marker, Guid.NewGuid().ToString(), idempotencyKey: commandId);

    first.Response.StatusCode.ShouldBe(HttpStatusCode.OK);
    second.Response.StatusCode.ShouldBe(HttpStatusCode.OK);
    second.Content.ShouldBe(first.Content);
    FrameworkRetryHandler.AttemptsFor(marker).ShouldBe(2);
    (await AuthorCountAsync($"framework-{marker}")).ShouldBe(1);
  }

  [Fact]
  public async Task ConcurrentResubmission_WithTheSameLogicalIdentity_ProducesOneEffect()
  {
    var marker = NewMarker();
    var commandId = Guid.NewGuid();
    FrameworkRetryHandler.Reset(marker);
    var client = await TenantClientAsync();

    var firstTask = PostRetryScenarioAsync(
        client, "concurrent-duplicate", marker, Guid.NewGuid().ToString(), idempotencyKey: commandId);
    await FrameworkRetryHandler.FirstAttemptFlushedObserved(marker)
        .WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    var secondTask = PostRetryScenarioAsync(
        client, "concurrent-duplicate", marker, Guid.NewGuid().ToString(), idempotencyKey: commandId);
    await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
    FrameworkRetryHandler.ReleaseFirstAttempt(marker);

    var results = await Task.WhenAll(firstTask, secondTask)
        .WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);

    foreach (var result in results)
    {
      result.Response.StatusCode.ShouldBe(HttpStatusCode.OK);
      result.Content.ShouldBe(JsonSerializer.Serialize($"framework-{marker}"));
    }

    FrameworkRetryHandler.AttemptsFor(marker).ShouldBe(1);
    (await AuthorCountAsync($"framework-{marker}")).ShouldBe(1);
  }

  [Fact]
  public async Task RetryScenarios_AreIsolatedPerLogicalCommand()
  {
    var firstMarker = NewMarker();
    var secondMarker = NewMarker();
    FrameworkRetryHandler.Reset(firstMarker);
    FrameworkRetryHandler.Reset(secondMarker);
    var firstClient = await TenantClientAsync();
    var secondClient = await TenantClientAsync();

    var firstTask = PostRetryScenarioAsync(firstClient, "transient-once", firstMarker, Guid.NewGuid().ToString());
    var secondTask = PostRetryScenarioAsync(secondClient, "transient-once", secondMarker, Guid.NewGuid().ToString());
    var results = await Task.WhenAll(firstTask, secondTask);

    foreach (var (marker, result) in new[] { (firstMarker, results[0]), (secondMarker, results[1]) })
    {
      result.Response.StatusCode.ShouldBe(HttpStatusCode.OK);
      FrameworkRetryHandler.AttemptsFor(marker).ShouldBe(2);
      (await AuthorCountAsync($"framework-{marker}")).ShouldBe(1);
    }
  }

  [Fact]
  public async Task RetryScenario_CancellationAfterFirstFailure_StopsSecondAttempt()
  {
    var marker = NewMarker();
    FrameworkRetryHandler.Reset(marker);
    using var cts = new CancellationTokenSource();
    var client = await TenantClientAsync();

    var responseTask = PostRetryScenarioAsync(
        client,
        "cancel-after-transient",
        marker,
        Guid.NewGuid().ToString(),
        cts.Token);
    await FrameworkRetryHandler.FirstAttemptObserved(marker)
        .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    await cts.CancelAsync();

    HttpResponseMessage? response = null;
    try
    {
      var result = await responseTask;
      response = result.Response;
    }
    catch (OperationCanceledException)
    {
      // TestServer may surface the cancelled send directly instead of a response.
    }

    if (response is not null)
    {
      response.StatusCode.ShouldBe((HttpStatusCode)499);
    }

    FrameworkRetryHandler.AttemptsFor(marker).ShouldBe(1);
    (await AuthorCountAsync($"framework-{marker}")).ShouldBe(0);
  }

  private static string NewMarker() => Guid.NewGuid().ToString("N")[..12];

  /// <summary>
  /// Finds this request's DatabaseTransactionEvent among the audit files
  /// written since the request started, matched by correlation id. The
  /// audit directory is shared with parallel test classes, so a neighbour's
  /// file can be mid-write; bounded retries absorb that contention (this
  /// scenario's own record is complete and closed before the response —
  /// the scope's disposal is awaited).
  /// </summary>
  private static JsonElement? FindTransactionRecord(string auditDirectory, HashSet<string> filesBefore, string correlationId) =>
    FindTransactionRecords(auditDirectory, filesBefore, correlationId).FirstOrDefault();

  private static List<JsonElement> FindTransactionRecords(
    string auditDirectory, HashSet<string> filesBefore, string correlationId) =>
    ReadNewAuditEvents(auditDirectory, filesBefore)
      .Where(e => GetField(e, "EventType") == "DatabaseTransactionEvent"
        && GetField(e, "CorrelationId") == correlationId)
      .ToList();

  private static async Task<List<JsonElement>> FindEntityEventsAsync(
    string auditDirectory, HashSet<string> filesBefore, string correlationId)
  {
    var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
    while (DateTime.UtcNow < deadline)
    {
      var events = ReadNewAuditEvents(auditDirectory, filesBefore)
        .Where(e => GetField(e, "EventType") == "AppDbContext"
          && GetField(e, "CorrelationId") == correlationId)
        .ToList();
      if (events.Select(e => GetField(e, "AttemptId")).Distinct().Count() == 2)
      {
        return events;
      }

      await Task.Delay(50, TestContext.Current.CancellationToken);
    }

    return ReadNewAuditEvents(auditDirectory, filesBefore)
      .Where(e => GetField(e, "EventType") == "EntityFrameworkEvent"
        && GetField(e, "CorrelationId") == correlationId)
      .ToList();
  }

  private static List<JsonElement> ReadNewAuditEvents(string auditDirectory, HashSet<string> filesBefore)
  {
    var events = new List<JsonElement>();
    var newFiles = Directory.GetFiles(auditDirectory, "audit_*.json").Where(f => !filesBefore.Contains(f));
    foreach (var file in newFiles)
    {
      JsonElement auditEvent = default;
      var readable = false;
      for (var attempt = 0; attempt < 5 && !readable; attempt++)
      {
        try
        {
          auditEvent = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(file));
          readable = true;
        }
        catch (IOException)
        {
          Thread.Sleep(20);
        }
        catch (JsonException)
        {
          Thread.Sleep(20);
        }
      }

      if (readable && auditEvent.ValueKind == JsonValueKind.Object)
      {
        events.Add(auditEvent);
      }
    }

    return events;
  }

  private static string? GetField(JsonElement element, string name) =>
    element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
      ? value.GetString()
      : null;

  private static ProblemDetails? DeserializeProblemDetails(string content)
  {
    try
    {
      return JsonSerializer.Deserialize<ProblemDetails>(content, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
    catch (JsonException)
    {
      return null;
    }
  }

  private static async Task<(HttpResponseMessage Response, string Content)> PostScenarioAsync(
    HttpClient client, string route, string marker, string correlationId, Guid? idempotencyKey = null)
  {
    using var request = new HttpRequestMessage(HttpMethod.Post, route)
    {
      Content = JsonContent.Create(new FrameworkMarkerRequest(marker)),
    };
    request.Headers.Add("x-correlation-id", correlationId);
    if (idempotencyKey is not null)
    {
      request.Headers.Add(CommandExecutionContext.IdentityHeaderName, idempotencyKey.Value.ToString());
    }

    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
    var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    return (response, content);
  }

  private static async Task<(HttpResponseMessage Response, string Content)> PostRetryScenarioAsync(
      HttpClient client,
      string scenario,
      string marker,
      string correlationId,
      CancellationToken? requestCancellationToken = null,
      Guid? idempotencyKey = null,
      string? lookupKey = null)
  {
    using var request = new HttpRequestMessage(HttpMethod.Post, RetryRoute)
    {
      Content = JsonContent.Create(new FrameworkRetryRequest(marker, scenario, lookupKey)),
    };
    request.Headers.Add("x-correlation-id", correlationId);
    if (idempotencyKey is not null)
    {
      request.Headers.Add(CommandExecutionContext.IdentityHeaderName, idempotencyKey.Value.ToString());
    }

    var response = await client.SendAsync(
      request,
        requestCancellationToken ?? TestContext.Current.CancellationToken);
    var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    return (response, content);
  }

  /// <summary>
  /// Every entity in this database is multi-tenant (the context stamps
  /// TenantInfo on every change), so the scenarios run through a registered
  /// tenant's client — the same authentication path production requests use.
  /// </summary>
  private async Task<HttpClient> TenantClientAsync()
  {
    var tenant = await Fixture.RegisterTenantAsync();
    return tenant.Users[0].Client;
  }

  /// <summary>
  /// Resolves the audit directory the same way the application's middleware
  /// does (relative paths resolve against the current directory).
  /// </summary>
  private string ResolveAuditDirectory()
  {
    var configuration = Fixture.Services.GetRequiredService<IConfiguration>();
    var path = configuration["Audit:LogsPath"] ?? "Logs/Audit";
    if (!Path.IsPathRooted(path))
    {
      path = Path.Combine(Directory.GetCurrentDirectory(), path);
    }

    return path;
  }

  /// <summary>
  /// Independent database observation: raw SQL, bypassing the ORM's query
  /// filters and change tracking, so the assertion sees what the database
  /// actually holds.
  /// </summary>
  private async Task<bool> AuthorExistsAsync(string username) =>
      await AuthorCountAsync(username) > 0;

  private async Task<int> AuthorCountAsync(string username)
  {
    await using var connection = new SqlConnection(FunctionalTestDatabase.ResolveConnectionString());
    await connection.OpenAsync(TestContext.Current.CancellationToken);

    var command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM Authors WHERE Username = @username";
    command.Parameters.AddWithValue("@username", username);

    return (int)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
  }

  private async Task<int> NonIdempotentBioLengthAsync(string username, string email)
  {
    await using var connection = new SqlConnection(FunctionalTestDatabase.ResolveConnectionString());
    await connection.OpenAsync(TestContext.Current.CancellationToken);

    var tenantId = await TenantIdAsync(email);
    var command = connection.CreateCommand();
    command.CommandText = "SELECT LEN(Bio) FROM Authors WHERE Username = @username AND TenantId = @tenantId";
    command.Parameters.AddWithValue("@username", username);
    command.Parameters.AddWithValue("@tenantId", tenantId);

    return Convert.ToInt32(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken));
  }

  private async Task<string> TenantIdAsync(string email)
  {
    await using var connection = new SqlConnection(FunctionalTestDatabase.ResolveConnectionString());
    await connection.OpenAsync(TestContext.Current.CancellationToken);

    var command = connection.CreateCommand();
    command.CommandText = "SELECT TenantId FROM AspNetUsers WHERE Email = @email";
    command.Parameters.AddWithValue("@email", email);

    return (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
  }

  private async Task<string?> CommandResultJsonAsync(string correlationId)
  {
    await using var connection = new SqlConnection(FunctionalTestDatabase.ResolveConnectionString());
    await connection.OpenAsync(TestContext.Current.CancellationToken);

    var command = connection.CreateCommand();
    command.CommandText = "SELECT ResultJson FROM CommandExecutionRecords WHERE CorrelationId = @correlationId";
    command.Parameters.AddWithValue("@correlationId", correlationId);

    return (string?)await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
  }
}
#pragma warning restore SRV007
