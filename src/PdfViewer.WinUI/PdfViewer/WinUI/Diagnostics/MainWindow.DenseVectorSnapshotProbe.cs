using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunDenseVectorSnapshotProbeAsync(string directory)
	{
		string source = Path.Combine(directory, "vocational-floor.pdf");
		string proof = Path.Combine(directory, "dense-vector-snapshot.json");
		try
		{
			byte[] hash = SHA256.HashData(File.ReadAllBytes(source));
			RegionCheck(await OpenPdfAsync(source), "open the heavy floor plan fixture");
			GoToFitPage(0);
			var original = _doc!;
			int objectCount;
			using (await PdfiumGate.EnterAsync())
				objectCount = PdfiumNative.FPDFPage_CountObjects(original.AcquirePage(0));
			RegionCheck(objectCount > 500_000, "the fixture reaches the former paper background limit");

			var measurements = new List<object>();
			AnnotSpec? last = null;
			foreach (PdfRect region in new PdfRect[] { new(500, 450, 700, 500), new(1350, 950, 440, 360) })
			{
				var spec = new AnnotSpec
				{
					Type = "stamp",
					Pts = [new(region.X, region.Y), new(region.X + region.Width, region.Y + region.Height)]
				};
				Stopwatch timer = Stopwatch.StartNew();
				RegionCheck(await CaptureForSnapshotAsync(spec) && spec.VectorPdf is { Length: > 0 } &&
					spec.RasterBgra is { Length: > 0 }, "the regular capture handler retains vector and bitmap clipboard payloads");
				timer.Stop();
				string file = Path.Combine(directory, $"crop-{measurements.Count + 1}.pdf");
				File.WriteAllBytes(file, spec.VectorPdf!);
				int colored = 0;
				int different = 0;
				using (await PdfiumGate.EnterAsync())
				{
					using var captured = new PdfDocument(spec.VectorPdf!);
					RegionCheck(captured.GetPageSize(0) == (region.Width, region.Height), "vector payload uses precisely the requested crop");
					double bottom = original.GetPageSize(0).Height - region.Y - region.Height;
					var expected = original.RenderRegion(0, 72, region.X, bottom, region.Width, region.Height);
					var actual = captured.RenderRegion(0, 72, 0, 0, region.Width, region.Height);
					RegionCheck(actual.Pixels?.Length == expected.Pixels?.Length && actual.Pixels != null, "source and crop are rendered at the same size");
					for (int pixel = 0; pixel < actual.Pixels!.Length; pixel += 4)
					{
						if (actual.Pixels[pixel] < 200 || actual.Pixels[pixel + 1] < 200 || actual.Pixels[pixel + 2] < 200)
							colored++;
						if (Math.Abs(actual.Pixels[pixel] - expected.Pixels[pixel]) > 16 ||
							Math.Abs(actual.Pixels[pixel + 1] - expected.Pixels[pixel + 1]) > 16 ||
							Math.Abs(actual.Pixels[pixel + 2] - expected.Pixels[pixel + 2]) > 16)
							different++;
					}
				}
				RegionCheck(colored > 100 && different < region.Width * region.Height * 0.005,
					$"crop matches the source at 72 DPI (ink={colored}, differing pixels={different})");
				last = AnnotationClipboard.Decode(AnnotationClipboard.Encode([spec])).Items.Single();
				RegionCheck(last.VectorPdf!.SequenceEqual(spec.VectorPdf!), "the clipboard payload keeps the original vector data");
				CompleteSnapshotCopy(region);
				UpdateSelectionGeometry();
				RootGrid.UpdateLayout();
				double left = Canvas.GetLeft(CopiedSnapshotOutline);
				double top = Canvas.GetTop(CopiedSnapshotOutline);
				int dashes = CopiedSnapshotOutline.StrokeDashArray.Count;
				RegionCheck(CopiedSnapshotOutline.Visibility == Visibility.Visible && dashes == 2 &&
					Math.Abs(left - ViewportZoomMath.PtToDip(region.X)) < 0.01 &&
					Math.Abs(CopiedSnapshotOutline.Width - ViewportZoomMath.PtToDip(region.Width)) < 0.01,
					$"successful copy outlines the page-space snapshot region ({CopiedSnapshotOutline.Visibility}, {dashes} dashes, x={left}, width={CopiedSnapshotOutline.Width})");
				var point = new Windows.Foundation.Point(left, top);
				var boxScreen = CopiedSnapshotLayer.TransformToVisual(ContentHost).TransformPoint(point);
				var selectionScreen = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(point);
				RegionCheck(Math.Abs(boxScreen.X - selectionScreen.X) < 0.01 && Math.Abs(boxScreen.Y - selectionScreen.Y) < 0.01,
					"the frame uses the same physical viewport mapping as page selection");
				if (measurements.Count == 0)
				{
					CommitPastedAnnotations(_s, _page, [last]);
					RegionCheck(CopiedSnapshotOutline.Visibility == Visibility.Collapsed, "a committed paste clears the copy frame");
					await _s.Undo.UndoAsync();
				}
				else
				{
					InvokeRegionButton(BtnZoomIn);
					await RegionWaitAsync(() => CopiedSnapshotOutline.Visibility == Visibility.Collapsed,
						"executing another toolbar command clears the copy frame");
					CompleteSnapshotCopy(region);
				}
				measurements.Add(new { File = file, region.X, region.Y, region.Width, region.Height, Bytes = spec.VectorPdf!.Length,
					CaptureMs = timer.Elapsed.TotalMilliseconds, ColoredPixels = colored, DifferingPixels = different });
			}

			string canvas = Path.Combine(directory, "pasted-vector.pdf");
			PdfBlankDocument.WriteNew(canvas, 2400, 1800, 1);
			RegionCheck(await OpenPdfAsync(canvas), "open a second document as the paste target");
			RegionCheck(CopiedSnapshotOutline.Visibility == Visibility.Collapsed, "switching tabs clears the copy frame");
			CommitSpec(last!);
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare the paste target for saving");
			RegionCheck(await SaveCurrentPdfAsync(), "save the pasted vector payload");
			using (await PdfiumGate.EnterAsync())
			{
				using var saved = new PdfDocument(canvas);
				RegionCheck(AnnotPdfReader.Read(saved).Values.SelectMany(items => items).Single(mark => mark.Id == last!.Id)
					.VectorPdf!.SequenceEqual(last!.VectorPdf!), "pasted annotation keeps its vector data after reopening");
			}
			RegionCheck(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))), "the original floor plan was not modified");
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = true, SourceObjects = objectCount, Crops = measurements,
				ClipboardVectorPreserved = true, SavedVectorPreserved = true, OriginalUnchanged = true,
				CopyFrame = true, PasteClearsFrame = true, CommandClearsFrame = true, TabClearsFrame = true }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}
	}
}
