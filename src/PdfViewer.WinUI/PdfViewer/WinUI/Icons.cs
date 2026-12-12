using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace PdfViewer.WinUI;

internal static class Icons
{
	private static readonly Dictionary<string, string?> _raw = new Dictionary<string, string>();

	public static string PathOf(string key)
	{
		return Path.Combine(AppContext.BaseDirectory, "Resources", "Icons", key + ".svg");
	}

	private static string? Raw(string key)
	{
		if (_raw.TryGetValue(key, out string value))
		{
			return value;
		}
		string path = PathOf(key);
		string text = null;
		try
		{
			if (File.Exists(path))
			{
				text = File.ReadAllText(path, Encoding.UTF8);
			}
		}
		catch
		{
			text = null;
		}
		_raw[key] = text;
		return text;
	}

	public static bool Exists(string key)
	{
		return Raw(key) != null;
	}

	public static async Task<Image?> CreateAsync(string key, double dip, Color fg)
	{
		string text = Raw(key);
		if (text == null)
		{
			return null;
		}
		string newValue = $"#{fg.R:X2}{fg.G:X2}{fg.B:X2}";
		string s = text.Replace("currentColor", newValue);
		try
		{
			SvgImageSource src = new SvgImageSource
			{
				RasterizePixelWidth = Math.Max(8, (int)Math.Round(dip * 2.0)),
				RasterizePixelHeight = Math.Max(8, (int)Math.Round(dip * 2.0))
			};
			using InMemoryRandomAccessStream ms = new InMemoryRandomAccessStream();
			DataWriter writer = new DataWriter(ms);
			writer.WriteBytes(Encoding.UTF8.GetBytes(s));
			await writer.StoreAsync();
			await writer.FlushAsync();
			writer.DetachStream();
			ms.Seek(0uL);
			await src.SetSourceAsync(ms);
			return new Image
			{
				Source = src,
				Width = dip,
				Height = dip,
				Stretch = Stretch.Uniform
			};
		}
		catch (Exception ex)
		{
			Logger.Warn("图标加载失败 " + key + "：" + ex.Message);
			return null;
		}
	}
}
