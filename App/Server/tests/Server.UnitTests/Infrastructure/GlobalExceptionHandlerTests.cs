using System.Reflection;
using System.Runtime.ExceptionServices;
using FastEndpoints;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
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

  /// <summary>
  /// Minimal fake of the FastEndpoints post-processor context: an optional
  /// exception plus a real DefaultHttpContext (the handler resolves its
  /// logger through FastEndpoints' service resolver and writes the problem
  /// details through the response).
  /// </summary>
  private sealed class FakePostProcessorContext : IPostProcessorContext
  {
    private readonly Exception? _exception;

    public FakePostProcessorContext(Exception? exception)
    {
      _exception = exception;
      var services = new ServiceCollection()
        .AddLogging()
        .BuildServiceProvider();
      HttpContext = new DefaultHttpContext { RequestServices = services };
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
}
