using System.Text.Json.Serialization;

namespace PdfViewer.Localization;

public sealed record UiTextEntry([property: JsonPropertyName("key")] string Key, [property: JsonPropertyName("zhCN")] string ZhCN, [property: JsonPropertyName("enUS")] string EnUS);
