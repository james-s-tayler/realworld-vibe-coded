using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using FastEndpoints;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Server.Web.Infrastructure;

namespace Server.UnitTests.Infrastructure;

/// <summary>
/// Unit tests for the global exception post processor — D-H's last
/// classification point. Handler-phase cancellations are classified inside
/// the pipeline (ExceptionHandling behavior); a cancellation that escapes
/// the unit of work — e.g. the request's token fires during the commit
/// phase — reaches this handler and must still classify as 499 (client
/// closed request), not 500, so the response's provenance stays truthful.
/// </summary>
public class GlobalExceptionHandlerTests
{
  [Fact]
  public async Task PostProcessAsync_WithOperationCanceledException_ShouldReturnClientClosedRequest()
  {
    // Arrange — the commit-phase cancellation: the unit of work rethrew the
    // cancellation; the global handler is the last classification point.
    var handler = new GlobalExceptionHandler();
    var ctx = new FakePostProcessorContext(new OperationCanceledException("client disconnected"));

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert — 499, not 500: cancellation is environmental wherever it
    // surfaces (D-H).
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(499);
  }

  [Fact]
  public async Task PostProcessAsync_WithTaskCanceledException_ShouldReturnClientClosedRequest()
  {
    // Arrange — TaskCanceledException is an OperationCanceledException and
    // shares the classification (the token-fired path surfaces as it).
    var handler = new GlobalExceptionHandler();
    var ctx = new FakePostProcessorContext(new TaskCanceledException("cancelled"));

    // Act
    await handler.PostProcessAsync(ctx, CancellationToken.None);

    // Assert
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(499);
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
    // Arrange — round-5 §1 parity pin: the escaping cancellation is
    // attributed to the request's aborted token (the commit-phase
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

    // Assert — 499: the client closed the request.
    ctx.Handled.ShouldBeTrue();
    ctx.HttpContext.Response.StatusCode.ShouldBe(499);
  }

  [Fact]
  public async Task PostProcessAsync_WithInternalTokenCancellation_ShouldReturnServiceUnavailable()
  {
    // Arrange — round-5 §1: the escaping cancellation is attributed to a
    // NON-request token (an internal deadline or bound) while the request's
    // aborted token is alive — the client is still connected; the
    // client-closed status would mislabel the provenance.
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
