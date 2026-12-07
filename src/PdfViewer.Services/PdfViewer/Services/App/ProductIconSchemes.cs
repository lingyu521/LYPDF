using System;
using System.Collections.Generic;
using System.IO;

namespace PdfViewer.Services.App;

public static class ProductIconSchemes
{
	public const string Default = "violet";
	public static IReadOnlyList<string> Ids { get; } = Array.AsReadOnly(new[] { Default, "coral", "ice-blue", "green" });

	public static string Normalize(string? value) => value is "coral" or "ice-blue" or "green" ? value : Default;

	public static string ResolveIcon(string directory, string? scheme, bool document = false)
	{
		string file = document ? "pdf.ico" : "app.ico";
		string id = Normalize(scheme);
		if (id != Default)
		{
			string configured = Path.Combine(directory, "Resources", "ProductIcons", id, file);
			if (File.Exists(configured))
				return configured;
		}
		return Path.Combine(directory, file);
	}
}
