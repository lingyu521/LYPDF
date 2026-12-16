// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record SearchProbeTerm(string Query, int Count, int Shx);

	private async Task RunShxSearchProbeAsync(string directory)
	{
		var report = Path.Combine(directory, "find-proof.json");
		var results = new List<object>();
		int lastFixture = -1;
		try
		{
			var files = JsonSerializer.Deserialize<SearchProbeTerm[][]>(File.ReadAllText(Path.Combine(directory, "queries.json")))!;
			lastFixture = files.Length - 1;
			for (int i = 0; i < files.Length; i++)
			{
				string path = Path.Combine(directory, $"search-{i}.pdf");
				string input = Path.Combine(directory, $"convert-{i}.pdf");
				if (i > 0 && File.Exists(input))
				{
					using (await PdfiumGate.EnterAsync())
					{
						using var work = new PdfDocument(input);
						int helpers = work.ReadExternalAnnotations().Count(PdfShxTextLayer.CanConvert);
						var conversion = PdfShxTextLayer.Convert(work, helpers, default);
						using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
							output.Write(SaveFlattenBytes(work));
						using var check = new PdfDocument(path);
						conversion.Verify(check);
					}
				}
				var before = SHA256.HashData(File.ReadAllBytes(path));
				if (i > 0) RegionCheck(await OpenPdfAsync(path), "open isolated copy");
				RegionCheck(_doc != null && string.Equals(_doc.FilePath, path, StringComparison.OrdinalIgnoreCase), "active search copy");
				var source = _doc!;
				int version = source.ContentVersion;
				GoToFitPage(0);
				await Task.Delay(160);
				foreach (var test in files[i])
				{
					TxtFind.Text = test.Query;
					double startZoom = _zoom;
					var clock = Stopwatch.StartNew();
					await FindDocumentAsync(0);
					clock.Stop();
					int count = _documentFindHits.Count, shx = _documentFindHits.Count(h => h.IsShx);
					results.Add(new { File = i, test.Query, Count = count, Shx = shx, StartZoom = startZoom,
						Zoom = _zoom, ElapsedMs = clock.ElapsedMilliseconds,
						Locations = _documentFindHits.Take(256).Select(h => new { h.Page, h.Rects }).ToArray() });
					RegionCheck(HasDocumentFind && count == test.Count && shx == test.Shx,
						$"file {i}, expected {test.Count}/{test.Shx}, observed {count}/{shx}");
					RegionCheck(_documentFindRows.Count == count && _documentFindRows.Count(row => row.Snippet.StartsWith("SHX · ")) == shx,
						"SHX result labels");
					if (count == 0) continue;
					int initial = _documentFindIndex;
					await VerifyHit();
					if (Array.IndexOf(files[i], test) is 0 or 2)
					{
						if (test == files[i][0]) RegionCheck(_zoom > startZoom, "first search magnifies the drawing label");
						await Task.Delay(250);
						await CaptureDialogAsync(Scroller, Path.Combine(directory, $"result-{i}-{Array.IndexOf(files[i], test)}.png"));
					}
					if (count > 1)
					{
						await NavigateFindAsync(1);
						RegionCheck(_documentFindIndex == (initial + 1) % count, "next match");
						await VerifyHit();
						await NavigateFindAsync(-1);
						RegionCheck(_documentFindIndex == initial, "previous match");
						await VerifyHit();
					}
				}
				TxtFind.Text = "cancel-in-flight";
				var abandoned = FindDocumentAsync(0);
				TxtFind.Text = "";
				await FindDocumentAsync(0);
				await abandoned;
				RegionCheck(!HasDocumentFind && !SelectionLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>()
					.Any(r => Equals(r.Tag, "FIND_ACTIVE")), "cancel clears transient highlights");
				RegionCheck(_doc == source && source.ContentVersion == version && !_s.HasUnsavedChanges &&
					before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "search does not edit the file or session");
			}
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = true, results }));
			Environment.Exit(0);
		}
		catch (Exception ex)
		{
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = false, results, Error = ex.ToString(), Status = TxtStatus.Text }));
			Environment.Exit(1);
		}

		async Task VerifyHit()
		{
			await Task.Delay(90);
			RootGrid.UpdateLayout();
			var hit = _documentFindHits[_documentFindIndex];
			var viewport = ReadingViewportRectangle();
			RegionCheck(hit.Page == _page && hit.Rects.Length > 0 && SelectionLayer.Children
				.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Count(r => Equals(r.Tag, "FIND_ACTIVE")) == hit.Rects.Length,
				$"active result highlighted, page={_page}, expected={hit.Page}, active={_documentFindIndex}, " +
				$"overlays={SelectionLayer.Children.Count}, expected={hit.Rects.Length}, " +
				$"valid={HasDocumentFind}, continuous={_continuousReading}, zoom={_zoom}");
			foreach (var r in hit.Rects)
			{
				var center = ToDip(new PdfPoint(r.X + r.Width / 2, r.Y + r.Height / 2));
				RegionCheck(viewport.Contains(ContentHost.TransformToVisual(Scroller).TransformPoint(center)), "highlight in reading area");
			}
			if (hit.Page == 0 && (TxtFind.Text == "SHX-A1" || TxtFind.Text == "a1") &&
				(Path.GetFileName(_doc!.FilePath) == "search-0.pdf" || Path.GetFileName(_doc.FilePath) == $"search-{lastFixture}.pdf"))
			{
				double expected = hit.Length == 6 ? 40 : 80;
				RegionCheck(Math.Abs(hit.Rects.Min(r => r.X) - expected) < .3 && Math.Abs(hit.Rects.Min(r => r.Y) - 80) < .3,
					"rotated helper uses unrotated crop-relative coordinates");
			}
		}
	}
}
