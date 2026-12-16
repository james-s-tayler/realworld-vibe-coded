using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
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
  public async Task Cancellation_EndToEnd_ClassifiesAsCancellationNotCriticalError()
  {
    // Arrange
    var marker = NewMarker();
    var correlationId = Guid.NewGuid().ToString();
    var auditDirectory = ResolveAuditDirectory();
    var auditFilesBefore = Directory.GetFiles(auditDirectory, "audit_*.json").ToHashSet();

    var client = await TenantClientAsync();

    // Act
    var (response, content) = await PostScenarioAsync(client, CancellationRoute, marker, correlationId);

    // Assert — D-H: cancellation classifies as 499, not 500; the audit record
    // carries the Canceled result status.
    ((int)response.StatusCode).ShouldBe(499, "cancellation must map to the client-closed-request status");
    var problem = DeserializeProblemDetails(content);
    problem.ShouldNotBeNull();
    problem.Errors.ShouldNotBeEmpty();
    problem.Errors.Single(e => e.Name == "operationCanceledException").Reason
      .ShouldBe(FrameworkCancellationHandler.CancellationMessage);

    (await AuthorExistsAsync($"framework-{marker}")).ShouldBeFalse("the cancelled attempt must roll its flushed mutation back");

    var record = FindTransactionRecord(auditDirectory, auditFilesBefore, correlationId);
    record.ShouldNotBeNull("the cancelled attempt must still record its outcome");
    GetField(record.Value, "TransactionStatus").ShouldBe("RolledBack");
    GetField(record.Value, "ResultStatus").ShouldBe("Canceled");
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
    var auditDirectory = ResolveAuditDirectory();
    var auditFilesBefore = Directory.GetFiles(auditDirectory, "audit_*.json").ToHashSet();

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

    var record = FindTransactionRecord(auditDirectory, auditFilesBefore, correlationId);
    record.ShouldBeNull("an already-cancelled request must not acquire a transaction or record an outcome");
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

  private static string NewMarker() => Guid.NewGuid().ToString("N")[..12];

  /// <summary>
  /// Finds this request's DatabaseTransactionEvent among the audit files
  /// written since the request started, matched by correlation id. The
  /// audit directory is shared with parallel test classes, so a neighbour's
  /// file can be mid-write; bounded retries absorb that contention (this
  /// scenario's own record is complete and closed before the response —
  /// the scope's disposal is awaited).
  /// </summary>
  private static JsonElement? FindTransactionRecord(string auditDirectory, HashSet<string> filesBefore, string correlationId)
  {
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

      if (!readable || auditEvent.ValueKind != JsonValueKind.Object)
      {
        continue;
      }

      if (GetField(auditEvent, "EventType") == "DatabaseTransactionEvent"
        && GetField(auditEvent, "CorrelationId") == correlationId)
      {
        return auditEvent;
      }
    }

    return null;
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
    HttpClient client, string route, string marker, string correlationId)
  {
    using var request = new HttpRequestMessage(HttpMethod.Post, route)
    {
      Content = JsonContent.Create(new FrameworkMarkerRequest(marker)),
    };
    request.Headers.Add("x-correlation-id", correlationId);

    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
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
  private async Task<bool> AuthorExistsAsync(string username)
  {
    await using var connection = new SqlConnection(FunctionalTestDatabase.ResolveConnectionString());
    await connection.OpenAsync(TestContext.Current.CancellationToken);

    var command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM Authors WHERE Username = @username";
    command.Parameters.AddWithValue("@username", username);

    var count = (int)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    return count > 0;
  }
}
#pragma warning restore SRV007
