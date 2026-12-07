using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using PdfViewer.Annotations;
using Windows.Storage;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunEmbeddedImageCopyProbeAsync(string directory)
	{
		string source = Path.Combine(directory, "embedded-image-copy.pdf");
		string proof = Path.Combine(directory, "embedded-image-copy.json");
		try
		{
			var sourceHash = SHA256.HashData(File.ReadAllBytes(source));
			RegionCheck(await OpenPdfAsync(source), "open the local embedded-image fixture");
			var drawing = _doc!;
			var images = await EnsureEmbeddedImageIndexAsync();
			RegionCheck(images.Count == 3, "the drawing contains the expected three embedded images");
			var copies = new List<(PdfEmbeddedImage Source, string Png, int Transparent)>();
			foreach (var image in images)
			{
				SelectEmbeddedImage(image);
				var pixels = await ReadSelectedEmbeddedImageAsync() ?? throw new InvalidOperationException("Cannot read the selected image.");
				int transparent = TransparentPixels(pixels.Bgra);
				RegionCheck(transparent > 0, "PDFium decodes the original color-key transparency");
				var (dpiX, dpiY) = EmbeddedImageClipboardDpi(image);
				byte[] png = await NativeAnnotationClipboard.EncodePngAsync(pixels.Bgra, pixels.Width, pixels.Height, dpiX, dpiY);
				string pngPath = Path.Combine(directory, $"clipboard-image-{copies.Count + 1}.png");
				File.WriteAllBytes(pngPath, png);
				copies.Add((image, pngPath, transparent));
			}

			string target = Path.Combine(directory, "pasted-images.pdf");
			PdfBlankDocument.WriteNew(target, 600, 800, 1);
			RegionCheck(await OpenPdfAsync(target), "open a dedicated paste target");
			var pasted = new List<object>();
			foreach (var copy in copies)
			{
				var file = await StorageFile.GetFileFromPathAsync(copy.Png);
				using var stream = await file.OpenReadAsync();
				RegionCheck(await PasteImageStreamAsync(_doc!, _s, _page, _doc!.ContentVersion, stream,
					new PdfPoint(300, 150 + pasted.Count * 230)), "paste the original PNG with the production image command");
				AnnotSpec annotation = AnnotsHere.Last();
				double expectedWidth = MeasurementGeometry.Distance(copy.Source.Corners[0], copy.Source.Corners[1]);
				double expectedHeight = MeasurementGeometry.Distance(copy.Source.Corners[0], copy.Source.Corners[3]);
				var dimensions = annotation.StampBox;
				RegionCheck(Math.Abs(dimensions.Width - expectedWidth) < 0.025 && Math.Abs(dimensions.Height - expectedHeight) < 0.025,
					"pasted dimensions match the size of the image on the source PDF page");
				RegionCheck(TransparentPixels(annotation.RasterBgra!) == copy.Transparent, "paste preserves all transparent pixels");
				pasted.Add(new { annotation.Id, dimensions.Width, dimensions.Height, copy.Transparent, expectedWidth, expectedHeight });
			}
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare the paste target for saving");
			RegionCheck(await SaveCurrentPdfAsync(), "save the three pasted images");
			using (await PdfiumGate.EnterAsync())
			{
				using var saved = new PdfDocument(target);
				var annotations = AnnotPdfReader.Read(saved).Values.SelectMany(page => page).ToArray();
				RegionCheck(annotations.Length == 3 && annotations.Zip(copies).All(pair =>
					TransparentPixels(pair.First.RasterBgra!) == pair.Second.Transparent), "all pasted image masks survive saving and reopening");
			}
			RegionCheck(drawing != _doc && sourceHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))), "the source PDF is unchanged");
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = true, Images = pasted, OriginalUnchanged = true }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		static int TransparentPixels(byte[] pixels)
		{
			int count = 0;
			for (int i = 3; i < pixels.Length; i += 4)
				if (pixels[i] == 0)
					count++;
			return count;
		}
	}
}
