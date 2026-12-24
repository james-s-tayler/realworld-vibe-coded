using System.Text.Json;
using System.Text.Json.Serialization;

namespace Server.SharedKernel.Persistence;

/// <summary>Captures the admitted command payload so every retry executes the same input.</summary>
public static class CommandRequestSnapshot
{
  private static readonly JsonSerializerOptions Options = new()
  {
    ReferenceHandler = ReferenceHandler.IgnoreCycles,
  };

  public static byte[] Serialize<TRequest>(TRequest request) =>
      JsonSerializer.SerializeToUtf8Bytes(request, Options);

  public static TRequest Deserialize<TRequest>(byte[] payload) =>
      JsonSerializer.Deserialize<TRequest>(payload, Options)
      ?? throw new InvalidOperationException("the command request snapshot could not be deserialized");
}
