using System.Text.Json;
using System.Text.Json.Serialization;
using Server.SharedKernel.Result;

namespace Server.Infrastructure.Data;

/// <summary>Serializes durable command outcomes without retaining EF object graphs.</summary>
public static class CommandResultSerializer
{
  private static readonly JsonSerializerOptions Options = new()
  {
    ReferenceHandler = ReferenceHandler.IgnoreCycles,
  };

  public static string Serialize<T>(Result<T> result) => JsonSerializer.Serialize(result, Options);

  public static Result<T> Deserialize<T>(string json) =>
      JsonSerializer.Deserialize<Result<T>>(json, Options)
      ?? throw new InvalidOperationException("the committed command outcome could not be deserialized");
}
