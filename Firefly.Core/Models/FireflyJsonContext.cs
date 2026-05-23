using System.Text.Json.Serialization;
using Firefly.Core.Models;

namespace Firefly.Core.Models;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true, AllowTrailingCommas = true)]
[JsonSerializable(typeof(MissionConfig))]
[JsonSerializable(typeof(System.Text.Json.JsonElement))]
public partial class FireflyJsonContext : JsonSerializerContext
{
}
