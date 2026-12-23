using Server.Core.AuthorAggregate;
using Server.Infrastructure.Data;
using Server.SharedKernel.Result;

namespace Server.UnitTests;

/// <summary>Negative controls for durable command-result serialization.</summary>
public class CommandResultSerializerTests
{
  [Fact]
  public void RoundTrip_PreservesResultWithoutFollowingEfCycles()
  {
    var author = new Author(Guid.NewGuid(), "author", "bio", image: null);
    var followed = new Author(Guid.NewGuid(), "followed", "bio", image: null);
    author.Follow(followed);

    var expected = Result<Author>.Success(author);
    var json = CommandResultSerializer.Serialize(expected);

    var actual = CommandResultSerializer.Deserialize<Author>(json);

    actual.Status.ShouldBe(expected.Status);
    actual.Value.Id.ShouldBe(author.Id);
    actual.Value.Username.ShouldBe(author.Username);
    actual.ErrorDetails.ShouldBeEmpty();
  }

  [Fact]
  public void RoundTrip_PreservesFailureOutcome()
  {
    var expected = Result<string>.Unavailable(new ErrorDetail("unavailable", "database unavailable"));

    var json = CommandResultSerializer.Serialize(expected);
    var actual = CommandResultSerializer.Deserialize<string>(json);

    actual.Status.ShouldBe(ResultStatus.Unavailable);
    actual.ErrorDetails.Single().Identifier.ShouldBe("unavailable");
    actual.ErrorDetails.Single().ErrorMessage.ShouldBe("database unavailable");
  }
}
