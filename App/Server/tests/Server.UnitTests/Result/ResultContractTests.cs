using System.Reflection;
using FastEndpoints;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Server.Infrastructure;
using Server.SharedKernel.Result;

namespace Server.UnitTests.Result;

/// <summary>
/// The Result&lt;T&gt; contract — round-5 §4's closure. The construction
/// surface is mechanically consistent: Value's init accessor and every
/// status/value setter are class-private, so a contradictory status/value
/// state (failure status with a meaningful value) is unrepresentable from
/// outside the type — not merely documented. The implicit conversion
/// convention (failure → default) is pinned exhaustively, the IsSuccess
/// classification is pinned for every ResultStatus, and the HTTP mapping
/// switch is pinned status by status (the exhaustive switch is the
/// mechanism; these tests pin its semantics — a new status without a mapping
/// arm fails the compile, a changed mapping fails here).
/// </summary>
public class ResultContractTests
{
  // ---------------------------------------------------------------------
  // Construction surface — mechanical rejection (round-5 §4)
  // ---------------------------------------------------------------------

  [Fact]
  public void ConstructionSurface_ShouldExposeOnlyTheValueConstructor()
  {
    // The status/message constructors are protected internal (the factories'
    // surface) and the parameterless one protected — the only PUBLIC
    // constructor is the value constructor (status Ok + the value). No
    // external caller can reach a status constructor directly.
    var publicConstructors = typeof(Result<string>)
        .GetConstructors(BindingFlags.Public | BindingFlags.Instance);

    publicConstructors.ShouldHaveSingleItem(
        "the value constructor is the only public construction path");

    var parameters = publicConstructors[0].GetParameters();
    parameters.ShouldHaveSingleItem();
    parameters[0].ParameterType.ShouldBe(typeof(string));
  }

  [Fact]
  public void ValueInit_ShouldBePrivate()
  {
    // The init accessor is private: only the class's own construction paths
    // (the value constructor, the implicit conversion, the factories)
    // populate Value — an external object initializer cannot.
    var property = typeof(Result<string>).GetProperty("Value")!;
    var initAccessor = property.GetSetMethod(nonPublic: true);

    initAccessor.ShouldNotBeNull("Value carries an accessor surface");
    initAccessor!.IsPrivate.ShouldBeTrue(
        "Value's init accessor is class-private — the value surface is factory/constructor-populated only");
  }

  [Theory]
  [InlineData("Status")]
  [InlineData("SuccessMessage")]
  [InlineData("CorrelationId")]
  [InlineData("Location")]
  [InlineData("ErrorDetails")]
  public void AuxiliarySetters_ShouldBePrivate(string propertyName)
  {
    // The factories are the only writers: every status arrives with its
    // consistent value surface (the contradiction is mechanically rejected,
    // not documented).
    var property = typeof(Result<string>).GetProperty(propertyName)!;

    property.SetMethod!.IsPrivate.ShouldBeTrue(
        $"{propertyName}'s setter is factory-only — the construction surface stays mechanically consistent");
  }

  [Fact]
  public void SubclassConstruction_ShouldNotReachAContradictoryState()
  {
    // Round-6 §5's construction probe: round 5 restricted the setters and
    // justified the safety claim partly by observing that no subclasses
    // exist — but absence does not establish that a problematic subclass is
    // impossible. A subclass's construction surface is exactly the
    // protected/protected-internal constructors: every property setter is
    // class-private, unreachable from a derived type (including via object
    // initializers). This probe exercises each subclass path and pins what
    // a subclass CAN build:
    //   - the value constructor: success + value;
    //   - the value+message constructor: success + value + message;
    //   - the status constructor: the passed status paired with the DEFAULT
    //     value — for a success status, the same shape Success(default)
    //     produces (null/0 is the value surface; not a contradiction);
    //   - the parameterless constructor: Ok + default — the same shape.
    // No path can produce failure-with-meaningful-value: the contradiction
    // stays unrepresentable through ordinary C# usage, subclasses included.
    var valueProbe = new ProbeResult("the-value");
    valueProbe.Status.ShouldBe(ResultStatus.Ok);
    valueProbe.Value.ShouldBe("the-value");
    valueProbe.IsSuccess.ShouldBeTrue();
    string implicitFromProbe = valueProbe; // the conversion works through a subclass
    implicitFromProbe.ShouldBe("the-value");

    var messageProbe = new ProbeResult("the-value", "the-message");
    messageProbe.Status.ShouldBe(ResultStatus.Ok);
    messageProbe.Value.ShouldBe("the-value");
    messageProbe.SuccessMessage.ShouldBe("the-message");

    var statuses = Enum.GetValues<ResultStatus>();
    statuses.ShouldNotBeEmpty();
    foreach (var status in statuses)
    {
      var statusProbe = new ProbeResult(status);
      statusProbe.Status.ShouldBe(status);
      statusProbe.Value.ShouldBe(
          default(string),
          $"the status constructor pairs {status} with the default value — the value surface carries no failure information");
      if (!statusProbe.IsSuccess)
      {
        statusProbe.ErrorDetails.ShouldBeEmpty($"a bare status construction carries no error details ({status})");
      }
    }

    var parameterlessProbe = new ProbeResult();
    parameterlessProbe.Status.ShouldBe(ResultStatus.Ok);
    parameterlessProbe.Value.ShouldBe(default(string));
  }

  // ---------------------------------------------------------------------
  // Exhaustive status classification
  // ---------------------------------------------------------------------

  [Theory]
  [InlineData(ResultStatus.Ok, true)]
  [InlineData(ResultStatus.NoContent, true)]
  [InlineData(ResultStatus.Created, true)]
  [InlineData(ResultStatus.Invalid, false)]
  [InlineData(ResultStatus.Unauthorized, false)]
  [InlineData(ResultStatus.Forbidden, false)]
  [InlineData(ResultStatus.NotFound, false)]
  [InlineData(ResultStatus.Conflict, false)]
  [InlineData(ResultStatus.Error, false)]
  [InlineData(ResultStatus.CriticalError, false)]
  [InlineData(ResultStatus.Unavailable, false)]
  [InlineData(ResultStatus.Canceled, false)]
  public void IsSuccess_ShouldBeExhaustiveOverEveryStatus(ResultStatus status, bool expected)
  {
    // Constructed through the status constructor (reflection — the factory
    // mapping would double-count the classification under test).
    var result = ConstructWithStatus(status);

    result.Status.ShouldBe(status);
    result.IsSuccess.ShouldBe(expected, $"IsSuccess over {status}");
  }

  // ---------------------------------------------------------------------
  // Implicit conversion convention (documented + pinned, round-5 §4)
  // ---------------------------------------------------------------------

  [Fact]
  public void ImplicitConversion_OnSuccess_ShouldReturnTheValue()
  {
    Result<string> success = Result<string>.Success("the-value");
    string successValue = success;
    successValue.ShouldBe("the-value");

    Result<string> created = Result<string>.Created("created-value");
    string createdValue = created;
    createdValue.ShouldBe("created-value");
  }

  [Theory]
  [InlineData(ResultStatus.Invalid)]
  [InlineData(ResultStatus.Unauthorized)]
  [InlineData(ResultStatus.Forbidden)]
  [InlineData(ResultStatus.NotFound)]
  [InlineData(ResultStatus.Conflict)]
  [InlineData(ResultStatus.Error)]
  [InlineData(ResultStatus.CriticalError)]
  [InlineData(ResultStatus.Unavailable)]
  [InlineData(ResultStatus.Canceled)]
  public void ImplicitConversion_OnFailure_ShouldReturnDefault(ResultStatus status)
  {
    // The documented convention: on a FAILED result the value surface is
    // default — the value is meaningful exactly when IsSuccess is true.
    var result = ConstructWithStatus(status);

    string implicitValue = result;
    implicitValue.ShouldBeNull($"the failure convention: the value surface is default for {status}");
  }

  // ---------------------------------------------------------------------
  // HTTP mapping — every status, exhaustively
  // ---------------------------------------------------------------------

  [Theory]
  [InlineData(ResultStatus.Ok, 200)]
  [InlineData(ResultStatus.Created, 201)]
  [InlineData(ResultStatus.NoContent, 204)]
  [InlineData(ResultStatus.Invalid, 400)]
  [InlineData(ResultStatus.Unauthorized, 401)]
  [InlineData(ResultStatus.Forbidden, 403)]
  [InlineData(ResultStatus.NotFound, 404)]
  [InlineData(ResultStatus.Conflict, 409)]
  [InlineData(ResultStatus.Error, 422)]
  [InlineData(ResultStatus.CriticalError, 500)]
  [InlineData(ResultStatus.Unavailable, 503)]
  [InlineData(ResultStatus.Canceled, 499)]
  public async Task ResultValueAsync_ShouldMapEveryStatusToItsHttpStatus(ResultStatus status, int expectedCode)
  {
    // Arrange — constructed through the status constructor for independence
    // from the factory mapping (the switch under test is the mapping).
    var result = ConstructWithStatus(status);
    var sender = new FakeResponseSender();

    // Act
    await sender.ResultValueAsync(result, CancellationToken.None);

    // Assert
    sender.HttpContext.Response.StatusCode.ShouldBe(
        expectedCode,
        $"the HTTP mapping for {status}");
  }

  /// <summary>
  /// Constructs a Result&lt;string&gt; with the given status through the
  /// protected internal status constructor (reflection — the test stays
  /// independent of the factory mapping under test).
  /// </summary>
  private static Result<string> ConstructWithStatus(ResultStatus status)
  {
    var constructor = typeof(Result<string>)
        .GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
        .Single(c =>
        {
          var parameters = c.GetParameters();
          return parameters.Length == 1 && parameters[0].ParameterType == typeof(ResultStatus);
        });

    return (Result<string>)constructor.Invoke([status]);
  }

  /// <summary>
  /// Round-6 §5's construction probe: a subclass exercising every
  /// protected/protected-internal construction path — the subclass's entire
  /// construction surface (the property setters are class-private).
  /// </summary>
  private sealed class ProbeResult : Result<string>
  {
    public ProbeResult(string value)
      : base(value)
    {
    }

    public ProbeResult(string value, string successMessage)
      : base(value, successMessage)
    {
    }

    public ProbeResult(ResultStatus status)
      : base(status)
    {
    }

    public ProbeResult()
      : base()
    {
    }
  }

  /// <summary>
  /// Minimal IResponseSender over a real DefaultHttpContext — the response's
  /// status code is the observable. The error path's ValidationFailures is a
  /// real store (the extension adds the result's error details to it). The
  /// context carries a service provider with logging: the Created result's
  /// execution resolves its logger from RequestServices (the production
  /// endpoint's context always has one).
  /// </summary>
  private sealed class FakeResponseSender : IResponseSender
  {
    public HttpContext HttpContext { get; } = new DefaultHttpContext
    {
      RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
    };

    public List<ValidationFailure> ValidationFailures { get; } = new();

    public EndpointDefinition Definition => null!;
  }
}
