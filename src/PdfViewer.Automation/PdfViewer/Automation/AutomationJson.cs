using System.Text.Json;
using System.Text.Json.Serialization;

namespace PdfViewer.Automation;

public static class AutomationJson
{
	public static JsonSerializerOptions Options { get; } = new JsonSerializerOptions(JsonSerializerDefaults.Web)
	{
		MaxDepth = 48,
		Converters = { (JsonConverter)new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
	};

	public static JsonElement Serialize<T>(T value)
	{
		return JsonSerializer.SerializeToElement(value, Options);
	}
}
