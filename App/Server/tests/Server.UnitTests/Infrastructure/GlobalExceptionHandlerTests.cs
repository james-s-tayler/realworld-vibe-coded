using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using FastEndpoints;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Server.Web.Infrastructure;

namespace Server.UnitTests.Infrastructure;

/// <summary>
/// Unit tests for the global exception post processor — D-H's last
/// classification point. Handler-phase cancellations are classified inside
/// the pipeline (ExceptionHandling behavior); a cancellation that escapes
/// the unit of work — e.g. the request's token fires during the commit
/// phase — reaches this handler. Round-6 §3: the classification here is
/// CAUSAL and must agree with the pipeline's (the shared classifier): only
/// a confirmed client cancellation carries 499; internal and unattributed
/// cancellations join the timeout family (503). The pipeline's token and
/// this handler's <c>RequestAborted</c> are the same request token in
/// production (the endpoints send through MediatR with the request's
/// aborted token) — the shared classifier guarantees the semantics, and
/// the explicit-token tests below pin the parity rather than assuming it.
/// </summary>
public class GlobalExceptionHandlerTests
{
  [Fact]
  public async Task PostProcessAsync_WithTokenlessOperationCanceledException_ShouldReturnServiceUnavailable()
  {
    // Arrange — round-6 §3: a TOKENLESS OCE with a live aborted token is
    // handler-originated signalling — no evidence of client cancellation,
    // so 499 must not be used; the unattributed end joins the 503 family.
    // Regression: the old rule mapped every escaping OCE to 499.
    var handler = new GlobalExceptionHandler();
    var ctx = new FakePostProcessorContext(new OperationCanceledException("client disconnected"));

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(503);
  }

  [Fact]
  public async Task PostProcessAsync_WithTokenlessTaskCanceledException_ShouldReturnServiceUnavailable()
  {
    // Arrange — TaskCanceledException is an OperationCanceledException and
    // shares the classification: tokenless + live request = unattributed.
    var handler = new GlobalExceptionHandler();
    var ctx = new FakePostProcessorContext(new TaskCanceledException("cancelled"));

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(503);
  }

  [Fact]
  public async Task PostProcessAsync_WithSqlCommandTimeout_ShouldReturnServiceUnavailable()
  {
    // Arrange — round-6 §3's phase symmetry: a COMMIT-phase command timeout
    // (SqlException Number -2 — the provider aborts the connection on a
    // commit timeout, SA1 Q1) escapes the unit of work and reaches this
    // last classification point. The timeout contract applies at BOTH
    // classification points: the timeout family (503), not the
    // phase-dependent 500. Regression: before the fix this escaped as 500.
    var handler = new GlobalExceptionHandler();
    var ctx = new FakePostProcessorContext(CreateSqlException(-2, "Execution Timeout Expired"));

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(503);
  }

  [Fact]
  public async Task PostProcessAsync_WithTimeoutException_ShouldReturnServiceUnavailable()
  {
    var handler = new GlobalExceptionHandler();
    var ctx = new FakePostProcessorContext(new TimeoutException("retry exhausted"));

    await handler.PostProcessAsync(ctx, CancellationToken.None);

    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(503);
  }

  [Fact]
  public async Task PostProcessAsync_WithUnrelatedSqlException_ShouldReturnInternalServerError()
  {
    // Negative control: the timeout mapping must not broaden — an unrelated
    // SqlException (1205, deadlock victim) keeps the 500 classification at
    // this point.
    var handler = new GlobalExceptionHandler();
    var ctx = new FakePostProcessorContext(CreateSqlException(1205, "Deadlock victim"));

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(500);
  }

  [Fact]
  public async Task PostProcessAsync_WithOtherException_ShouldReturnInternalServerError()
  {
    // Arrange — non-cancellation escapes keep the existing classification.
    var handler = new GlobalExceptionHandler();
    var ctx = new FakePostProcessorContext(new InvalidOperationException("boom"));

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(500);
  }

  [Fact]
  public async Task PostProcessAsync_WithoutException_ShouldDoNothing()
  {
    // Arrange — no exception occurred: the handler must not touch the
    // response.
    var handler = new GlobalExceptionHandler();
    var ctx = new FakePostProcessorContext(null);

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert
    ctx.Handled.ShouldBeFalse();
    ctx.HttpContext.Response.StatusCode.ShouldBe(200);
  }

  [Fact]
  public async Task PostProcessAsync_WithRequestTokenCancellation_ShouldReturnClientClosedRequest()
  {
    // Arrange — parity pin: the escaping cancellation is attributed to the
    // request's aborted token and it has fired (the commit-phase
    // cancellation — the unit of work rethrew it). The SAME classifier
    // serves the pipeline; the global handler must agree.
    var handler = new GlobalExceptionHandler();
    using var requestCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    var ctx = new FakePostProcessorContext(
        new OperationCanceledException("client disconnected", requestCts.Token),
        requestCts.Token);

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert — 499: the client closed the request, and 499's
    // client-disconnection assertion carries its evidence (the request
    // token fired and is the attribution).
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(499);
  }

  [Fact]
  public async Task PostProcessAsync_WithInternalTokenCancellation_ShouldReturnServiceUnavailable()
  {
    // Arrange — the escaping cancellation is attributed to a NON-request
    // token (an internal deadline or bound) while the request's aborted
    // token is alive — the client-closed status would mislabel the
    // provenance.
    var handler = new GlobalExceptionHandler();
    using var requestCts = new CancellationTokenSource();
    using var deadlineCts = new CancellationTokenSource();
    await deadlineCts.CancelAsync();
    var ctx = new FakePostProcessorContext(
        new OperationCanceledException("deadline fired", deadlineCts.Token),
        requestCts.Token);

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert — the timeout family (503), not 499.
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(503);
  }

  [Fact]
  public async Task PostProcessAsync_WithRequestCancelledAndInternalAttribution_ShouldReturnServiceUnavailable()
  {
    // Arrange — round-6 §3 parity: the request's aborted token has fired
    // (the client disconnected during error propagation) AND an internal
    // token fired, with the exception attributed to the internal one. The
    // disconnection is a delivery fact, not the failure's cause — the
    // provenance stays internal. Regression: the old dominance rule mapped
    // this to 499 at both classification points.
    var handler = new GlobalExceptionHandler();
    using var requestCts = new CancellationTokenSource();
    using var deadlineCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    await deadlineCts.CancelAsync();
    var ctx = new FakePostProcessorContext(
        new OperationCanceledException("deadline fired", deadlineCts.Token),
        requestCts.Token);

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert — the timeout family (503): disconnection never reattributes.
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(503);
  }

  [Fact]
  public async Task PostProcessAsync_WithFiredRequestTokenAndTokenlessException_ShouldReturnServiceUnavailable()
  {
    // Arrange — round-6 §3: the request's aborted token has fired, but the
    // escaping OCE is tokenless — the firing alone does not manufacture a
    // client provenance for an unattributed exception.
    var handler = new GlobalExceptionHandler();
    using var requestCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    var ctx = new FakePostProcessorContext(
        new OperationCanceledException("no attribution"),
        requestCts.Token);

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert — the unattributed end joins 503; 499 requires evidence.
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(503);
  }

  /// <summary>
  /// SqlException's constructors are private and its Number reads from the
  /// error collection it takes (Errors[0]), so the exception is built
  /// reflectively: one SqlError carrying the number under test. (Shared
  /// shape with ExceptionHandlingBehaviorTests' helper — the two test
  /// classes pin the same provider fact at two classification points.)
  /// </summary>
  private static SqlException CreateSqlException(int number, string message)
  {
    var exceptionConstructor = typeof(SqlException)
      .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
      .Single(c =>
      {
        var ps = c.GetParameters();
        return ps.Length == 4
          && ps[0].ParameterType == typeof(string)
          && ps[1].ParameterType.Name == "SqlErrorCollection"
          && ps[2].ParameterType == typeof(Exception)
          && ps[3].ParameterType == typeof(Guid);
      });

    var errorConstructor = typeof(SqlError)
      .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
      .Single(c =>
      {
        var ps = c.GetParameters();
        return ps.Length == 9
          && ps[0].ParameterType == typeof(int)
          && ps[7].ParameterType == typeof(int)
          && ps[8].ParameterType == typeof(Exception);
      });

    var error = errorConstructor.Invoke(new object?[]
    {
      number,        // infoNumber — the number under test
      (byte)0,       // errorState
      (byte)0,       // errorClass
      "test-server", // server
      message,       // errorMessage
      "test-procedure",
      1,             // lineNumber
      0,             // win32ErrorCode
      null,          // exception
    });

    var collectionParameter = exceptionConstructor.GetParameters()[1];

    // SqlErrorCollection's parameterless ctor is internal and it implements
    // ICollection (not IList) — construction and Add go through reflection.
    var collection = Activator.CreateInstance(collectionParameter.ParameterType, nonPublic: true)!;
    var add = collectionParameter.ParameterType
      .GetMethod("Add", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
    add.Invoke(collection, new object?[] { error });

    return (SqlException)exceptionConstructor.Invoke(new object?[] { message, collection, null, Guid.Empty });
  }

  /// <summary>
  /// Minimal fake of the FastEndpoints post-processor context: an optional
  /// exception plus a real DefaultHttpContext (the handler resolves its
  /// logger through FastEndpoints' service resolver and writes the problem
  /// details through the response).
  /// </summary>
  private sealed class FakePostProcessorContext : IPostProcessorContext
  {
    private readonly Exception? _exception;

    public FakePostProcessorContext(Exception? exception, CancellationToken requestAborted = default)
    {
      _exception = exception;
      var services = new ServiceCollection()
        .AddLogging()
        .BuildServiceProvider();
      var httpContext = new CancellableHttpContext(services);

      // Round-6 §3 identity parity: in production the escaping cancellation
      // is attributed to the very token the context reports as
      // RequestAborted — the pipeline passes one token down. The classifier
      // compares token identity, so the fake must wire the SAME token;
      // otherwise the test's token and the context's internal aborted token
      // differ, and a confirmed client cancellation misclassifies.
      httpContext.RequestAborted = requestAborted;

      if (requestAborted.IsCancellationRequested)
      {
        httpContext.Abort();
      }

      HttpContext = httpContext;
      EnsureUnitTestResolver(services, HttpContext);
    }

    /// <summary>
    /// FastEndpoints 7 resolves services through the global
    /// Config.ServiceResolver (internal static — normally the FastEndpoints
    /// host or the testing fixture plays host and installs it). A unit test
    /// without a host must play host itself: install a resolver over a small
    /// provider so Resolve&lt;ILogger&lt;...&gt;&gt;() works. Idempotent — the
    /// resolver is global static state, and xUnit may run these tests in
    /// parallel with other classes in the assembly.
    /// </summary>
    private static void EnsureUnitTestResolver(IServiceProvider services, HttpContext httpContext)
    {
      var config = typeof(Config);
      var property = config.GetProperty("ServiceResolver", BindingFlags.NonPublic | BindingFlags.Static)!;

      // The getter throws while unset, so the guard reads the backing field.
      var resolverField = config.GetField("_resolver", BindingFlags.NonPublic | BindingFlags.Static)!;
      if (resolverField.GetValue(null) is not null)
      {
        return;
      }

      var resolverType = config.Assembly.GetType("FastEndpoints.ServiceResolver")!;
      var accessor = new HttpContextAccessor { HttpContext = httpContext };
      var resolver = Activator.CreateInstance(resolverType, services, accessor, true);
      property.SetValue(null, resolver);
    }

    public object? Request => null;

    public object? Response => null;

    public HttpContext HttpContext { get; }

    public IReadOnlyCollection<ValidationFailure> ValidationFailures => Array.Empty<ValidationFailure>();

    public ExceptionDispatchInfo? ExceptionDispatchInfo =>
        _exception is null ? null : ExceptionDispatchInfo.Capture(_exception);

    public bool HasExceptionOccurred => _exception is not null;

    public bool HasValidationFailures => false;

    public bool Handled { get; private set; }

    public void MarkExceptionAsHandled() => Handled = true;
  }

  /// <summary>
  /// A delegating HttpContext with a cancellable aborted token (round-5 §1):
  /// the global handler classifies escaping cancellations by their
  /// attribution against the request's aborted token, so the test context
  /// must be able to carry one. DefaultHttpContext is sealed, so the
  /// cancellation seam is a delegation wrapper over a real context (the
  /// response writes and the service resolution are the real thing).
  /// </summary>
  private sealed class CancellableHttpContext : HttpContext
  {
    private readonly DefaultHttpContext _inner = new();
    private CancellationTokenSource _aborted = new();
    private CancellationToken? _explicitToken;

    public CancellableHttpContext(IServiceProvider services) => _inner.RequestServices = services;

    public override CancellationToken RequestAborted
    {
      get => _explicitToken ?? _aborted.Token;
      set => _explicitToken = value;
    }

    public override void Abort() => _aborted.Cancel();

    public override HttpRequest Request => _inner.Request;

    public override HttpResponse Response => _inner.Response;

    public override ConnectionInfo Connection => _inner.Connection;

    public override ClaimsPrincipal User { get => _inner.User; set => _inner.User = value; }

    public override IDictionary<object, object?> Items { get => _inner.Items; set => _inner.Items = value; }

    public override IFeatureCollection Features => _inner.Features;

    public override IServiceProvider RequestServices { get => _inner.RequestServices; set => _inner.RequestServices = value; }

    public override ISession Session { get => _inner.Session!; set => _inner.Session = value; }

    public override string TraceIdentifier { get => _inner.TraceIdentifier; set => _inner.TraceIdentifier = value; }

    public override WebSocketManager WebSockets => _inner.WebSockets;
  }
}
