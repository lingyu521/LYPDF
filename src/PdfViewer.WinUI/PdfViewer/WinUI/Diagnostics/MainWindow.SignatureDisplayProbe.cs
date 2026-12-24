// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	// For unrotated test sheets with red signature appearances. No page pixels
	// or signature payloads are exported by this probe.
	private async Task RunSignatureDisplayProbeAsync(string directory, int expected)
	{
		string result = Path.Combine(directory, "signature-display.json");
		var observations = new List<object>();
		try
		{
			var doc = _doc;
			RegionCheck(doc.SignatureCount == expected && SignedDocumentEditingBlocked(doc),
				"signed original protected");
			RegionCheck(MainMenu.Items.Any(group => group.Items.Contains(MenuSaveAsPdf)) &&
				MenuSaveAsPdf.KeyboardAcceleratorTextOverride == "Ctrl+Shift+S" &&
				RootGrid.FindName("SignatureUnsignedCopyButton") == null &&
				RootGrid.FindName("MenuExportUnsignedCopy") == null, "preserve signed PDF only");
			PdfSignatureInventory inventory;
			using (await PdfiumGate.EnterAsync())
			{
				inventory = doc.ReadSignatureInventory();
				RegionCheck(inventory.Signatures.Count == expected, "signature inventory");
				try
				{
					PdfSignatureProtection.RequireUnsignedForRewrite(doc.DocPtr);
					throw new IOException("Signed document permitted rewrite.");
				}
				catch (SignedDocumentProtectedException) { }
			}
			int visible = 0;
			for (int page = 0; page < doc.PageCount; page++)
			{
				if (_page != page)
					GoToPage(page);
				await RegionWaitAsync(() => _page == page && PageImage.Source is WriteableBitmap bitmap &&
					_baseRasterKeys.TryGetValue(bitmap, out var key) && key.Document == doc &&
					key.Version == doc.ContentVersion && key.Page == page, "signed page displayed");
				var image = (WriteableBitmap)PageImage.Source;
				var pixels = image.PixelBuffer.ToArray();
				var (width, height) = doc.GetPageSize(page);
				foreach (var widget in inventory.Widgets.Where(w => w.Page == page && !w.Hidden &&
					w.Right > w.Left && w.Bottom > w.Top))
				{
					int x0 = Math.Clamp((int)Math.Floor(widget.Left * image.PixelWidth / width), 0, image.PixelWidth);
					int x1 = Math.Clamp((int)Math.Ceiling(widget.Right * image.PixelWidth / width), 0, image.PixelWidth);
					int y0 = Math.Clamp((int)Math.Floor(widget.Top * image.PixelHeight / height), 0, image.PixelHeight);
					int y1 = Math.Clamp((int)Math.Ceiling(widget.Bottom * image.PixelHeight / height), 0, image.PixelHeight);
					int red = 0;
					for (int y = y0; y < y1; y++)
					for (int x = x0; x < x1; x++)
					{
						int offset = (y * image.PixelWidth + x) * 4;
						if (pixels[offset + 2] > Math.Max(pixels[offset], pixels[offset + 1]) + 24)
							red++;
					}
					observations.Add(new { page, widget.AnnotationIndex, image.PixelWidth, image.PixelHeight, red });
					RegionCheck(red > 0, "visible signature color");
					visible++;
				}
			}
			RegionCheck(visible > 0, "at least one visible signature");
			using (var stream = File.OpenRead(doc.FilePath))
				RegionCheck(Convert.ToHexString(SHA256.HashData(stream)) == doc.GetOriginalSha256(), "original unchanged");
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = true, doc.SignatureCount, visible, observations }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = false, error = error.ToString(), observations }));
			Environment.Exit(1);
		}
	}
}
