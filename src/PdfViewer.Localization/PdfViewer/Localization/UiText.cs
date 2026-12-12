using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace PdfViewer.Localization;

public static class UiText
{
	private const string Chinese = "zh-CN";

	private const string English = "en-US";

	private static readonly ReadOnlyCollection<UiTextEntry> Catalog = LoadCatalog();

	private static readonly IReadOnlyDictionary<string, UiTextEntry> ByKey = Catalog.ToDictionary((UiTextEntry entry) => entry.Key, StringComparer.Ordinal);

	private static readonly IReadOnlyDictionary<string, UiTextEntry> BySource = Catalog.ToDictionary((UiTextEntry entry) => entry.ZhCN, StringComparer.Ordinal);

	private static string _currentLanguage = "zh-CN";

	public static string CurrentLanguage => Volatile.Read(in _currentLanguage);

	public static IReadOnlyList<UiTextEntry> Entries => Catalog;

	public static string NormalizeLanguage(string? id)
	{
		string text = id?.Trim().Replace('_', '-') ?? string.Empty;
		if (!text.Equals("en", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
		{
			return "zh-CN";
		}
		return "en-US";
	}

	public static void Initialize(string? id)
	{
		Volatile.Write(ref _currentLanguage, NormalizeLanguage(id));
	}

	public static string Get(string sourceOrKey)
	{
		ArgumentNullException.ThrowIfNull(sourceOrKey, "sourceOrKey");
		return GetForLanguage(sourceOrKey, CurrentLanguage);
	}

	private static string GetForLanguage(string sourceOrKey, string language)
	{
		if (!TryGetEntry(sourceOrKey, out UiTextEntry entry))
		{
			return sourceOrKey;
		}
		if (!(language == "en-US") || string.IsNullOrWhiteSpace(entry.EnUS))
		{
			return entry.ZhCN;
		}
		return entry.EnUS;
	}

	public static string L(string sourceOrKey)
	{
		return Get(sourceOrKey);
	}

	public static bool TryGetEntry(string sourceOrKey, [NotNullWhen(true)] out UiTextEntry? entry)
	{
		ArgumentNullException.ThrowIfNull(sourceOrKey, "sourceOrKey");
		if (!ByKey.TryGetValue(sourceOrKey, out entry))
		{
			return BySource.TryGetValue(sourceOrKey, out entry);
		}
		return true;
	}

	public static string Format(FormattableString value)
	{
		ArgumentNullException.ThrowIfNull(value, "value");
		return Format(value.Format, value.GetArguments());
	}

	public static string LF(FormattableString value)
	{
		return Format(value);
	}

	public static string Format(string sourceOrKey, params object?[] arguments)
	{
		ArgumentNullException.ThrowIfNull(sourceOrKey, "sourceOrKey");
		ArgumentNullException.ThrowIfNull(arguments, "arguments");
		string currentLanguage = CurrentLanguage;
		CultureInfo cultureInfo = CultureInfo.GetCultureInfo(currentLanguage);
		string forLanguage = GetForLanguage(sourceOrKey, currentLanguage);
		UiTextEntry entry;
		try
		{
			return string.Format(cultureInfo, forLanguage, arguments);
		}
		catch (FormatException) when (TryGetEntry(sourceOrKey, out entry) && !string.Equals(forLanguage, entry.ZhCN, StringComparison.Ordinal))
		{
			return string.Format(cultureInfo, entry.ZhCN, arguments);
		}
	}

	public static string StableKey(string source)
	{
		ArgumentNullException.ThrowIfNull(source, "source");
		return "S_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source))).Substring(0, 12);
	}

	private static ReadOnlyCollection<UiTextEntry> LoadCatalog()
	{
		using Stream utf8Json = typeof(UiText).Assembly.GetManifestResourceStream("PdfViewer.Localization.Resources.catalog.json") ?? throw new InvalidOperationException("The embedded UI translation catalog is missing.");
		UiTextEntry[] array = JsonSerializer.Deserialize<UiTextEntry[]>(utf8Json) ?? throw new InvalidOperationException("The embedded UI translation catalog is empty.");
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		HashSet<string> hashSet2 = new HashSet<string>(StringComparer.Ordinal);
		UiTextEntry[] array2 = array;
		foreach (UiTextEntry uiTextEntry in array2)
		{
			if ((object)uiTextEntry == null || string.IsNullOrEmpty(uiTextEntry.ZhCN) || !string.Equals(uiTextEntry.Key, StableKey(uiTextEntry.ZhCN), StringComparison.Ordinal) || !hashSet.Add(uiTextEntry.Key) || !hashSet2.Add(uiTextEntry.ZhCN))
			{
				throw new InvalidOperationException("The UI translation catalog contains an invalid or duplicate key.");
			}
		}
		return Array.AsReadOnly(array);
	}
}
