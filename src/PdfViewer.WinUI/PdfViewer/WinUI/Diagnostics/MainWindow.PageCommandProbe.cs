// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Action<string>? _pageCommandProgressProbe;

	// Run only against a disposable copy prepared by test-page-commands.ps1.
	private async Task RunPageCommandProbeAsync(string directory)
	{
		string result = Path.Combine(directory, "page-command.json");
		string mode = Environment.GetEnvironmentVariable("LYPDF_PAGE_COMMAND_PROBE")!;
		var phases = new Dictionary<string, long>();
		try
		{
			string path = Path.Combine(directory, "working.pdf");
			RegionCheck(string.Equals(Path.GetFullPath(path), _doc.FilePath, StringComparison.OrdinalIgnoreCase)
				&& File.Exists(Path.Combine(directory, "disposable.fixture")), "isolated working copy");
			var session = _s;
			int initial = _doc.PageCount;
			int target = initial / 2;
			int final = initial + (mode == "delete" ? -1 : 1);
			RegionCheck(initial >= 2, "multi-page fixture");
			byte[] hash = FileHash();
			if (mode == "widget")
			{
				// The fixture has a dangling reference followed by a real widget.
				var original = _doc;
				int undo = session.Undo.UndoCount;
				using (await PdfiumGate.EnterAsync())
					RegionCheck(_doc.HasWidgetOnPage(0), "widget on retained page");
				RegionCheck(!await DeleteThumbnailPagesAsync(_doc, [target]), "retained widget prevents deletion");
				RegionCheck(!await MutateThumbnailPagesAsync("Insert", target, path, "1", 0), "widget prevents import");
				RegionCheck(original == _doc && undo == session.Undo.UndoCount && hash.SequenceEqual(FileHash()), "blocked command atomic");
				File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = true, mode }));
				Environment.Exit(0);
				return;
			}
			byte[] FileHash()
			{
				using var file = File.OpenRead(path);
				return SHA256.HashData(file);
			}
			string imported = Path.Combine(directory, "import.pdf");
			double width = 421;
			if (mode == "insert")
			{
				using (await PdfiumGate.EnterAsync())
				using (var one = new PdfDocument(imported))
					width = one.GetPageSize(0).Width;
			}
			bool atTarget = Environment.GetEnvironmentVariable("LYPDF_PAGE_COMMAND_CURRENT") == "1";
			if (Environment.GetEnvironmentVariable("LYPDF_PAGE_COMMAND_DIRTY") == "1")
				CommitSpec(new AnnotSpec { Type = "rect", Pts = [new(55, 55), new(105, 85)], Note = "page test" });
			bool Presented() =>
				(PageImage.Source is Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap image &&
					_baseRasterKeys.TryGetValue(image, out var key) && key.Page == _page && key.Document == _doc &&
					key.Version == _doc.ContentVersion && key.Rotation == _rotation) ||
				(_sharpPresentedKey != null && _sharpPresentedKey == CurrentSharpPageKey() &&
					SharpBoundsCover(_sharpPresentedBounds, VisiblePageRectangle()));
			if (mode == "return-base")
			{
				RegionCheck(initial >= 3, "three pages required");
				var observations = new List<object>();
				foreach (int page in new[] { 0, 2, 0, 2, 0 })
				{
					GoToPage(page);
					await RegionWaitAsync(() => _page == page && Presented(), "page presented");
					await Task.Delay(450);
					observations.Add(new { page, _doc.RecentPageIndex, _doc.RecentPageEstimatedBytes,
						_doc.RecentBaseHits, _doc.CanReuseOriginalForReading, _doc.ContentVersion,
						held = _doc.IsPageHandleHeld(page), _denseRasterBaseFromSharp, _pageRasterGeneration,
						owned = _ownedBaseRaster?.Key.Page });
				}
				RegionCheck(hash.SequenceEqual(FileHash()), "read-only");
				File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = _doc.RecentBaseHits > 0, mode, observations, Error = _doc.RecentBaseHits > 0 ? "" : "No exact return base reuse",
					_doc.RecentBaseHits, _doc.RecentPageHits, _doc.RecentPageEstimatedBytes }));
				Environment.Exit(0);
				return;
			}
			if (mode == "history")
			{
				RegionCheck(initial == 6, "six-page fixture");
				var steps = new List<object>();
				async Task<string> Observe(string label, int count)
				{
					using var gate = await PdfiumGate.EnterAsync();
					var current = session.Doc!;
					RegionCheck(current.PageCount == count && hash.SequenceEqual(FileHash()), label);
					string state = string.Join(",", Enumerable.Range(0, count).Select(i =>
						Convert.ToHexString(SHA256.HashData(current.Render(i, 0.2, 0).Pixels))));
					steps.Add(new { label, count, state, current.UsesMappedInput, current.OriginalMaterializations,
						session.Undo.UndoCount, session.Undo.RedoCount });
					return state;
				}
				string start = await Observe("start", 6);
				RegionCheck(await MoveThumbnailPagesAsync([1], 6), "move");
				string moved = await Observe("move", 6);
				RegionCheck(await DeleteThumbnailPagesAsync(_doc, [2]), "delete");
				string deleted = await Observe("delete", 5);
				RegionCheck(await MutateThumbnailPagesAsync("Insert", 3, imported, "1", 0), "insert");
				string inserted = await Observe("insert", 6);
				await session.Undo.UndoAsync();
				RegionCheck(await Observe("undo insert", 5) == deleted, "undo insertion");
				await session.Undo.UndoAsync();
				RegionCheck(await Observe("undo delete", 6) == moved, "undo deletion");
				await session.Undo.UndoAsync();
				RegionCheck(await Observe("undo move", 6) == start, "undo move");
				await session.Undo.RedoAsync();
				RegionCheck(await Observe("redo move", 6) == moved, "redo move");
				await session.Undo.RedoAsync();
				RegionCheck(await Observe("redo delete", 5) == deleted, "redo deletion");
				await session.Undo.RedoAsync();
				RegionCheck(await Observe("redo insert", 6) == inserted, "redo insertion");
				bool checkReuse = Environment.GetEnvironmentVariable("LYPDF_HISTORY_CHECKPOINT_REUSE") == "1";
				LocalPdf? published = null;
				if (checkReuse)
				{
					await FlushCheckpointAsync(session);
					published = _recoverable[session].PublishedSnapshot;
					RegionCheck(published != null, "initial full recovery generation");
				}
				RegionCheck(await MutateThumbnailPagesAsync("Rotate", 0, null, null, 1, null, [0]), "rotate");
				await session.Undo.UndoAsync();
				RegionCheck(await Observe("undo rotation", 6) == inserted, "undo rotation");
				if (checkReuse)
				{
					await FlushCheckpointAsync(session, forSave: true);
					RegionCheck(_recoverable[session].PublishedSnapshot == published && !_recoverable[session].Failed,
						"authenticated immutable snapshot reused across rotation and undo");
				}
				RegionCheck(await SaveCurrentPdfAsync(), "save");
				using (await PdfiumGate.EnterAsync())
				using (var saved = new PdfDocument(path))
					RegionCheck(saved.PageCount == 6 && inserted == string.Join(",", Enumerable.Range(0, 6).Select(i =>
						Convert.ToHexString(SHA256.HashData(saved.Render(i, 0.2, 0).Pixels)))), "saved pixels");
				File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = true, mode, steps }));
				Environment.Exit(0);
				return;
			}
			if (atTarget)
			{
				await Task.Delay(450);
				GoToPage(target);
				await RegionWaitAsync(() => _page == target && Presented(), "navigate to target");
			}
			await Task.Delay(450);
			long copyMs = 0;
			if (mode == "paste")
			{
				width = _doc.GetPageSize(0).Width;
				var copy = Stopwatch.StartNew();
				RegionCheck(await CopyThumbnailPagesAsync(session, [0]), "copy first page");
				copyMs = copy.ElapsedMilliseconds;
			}
			var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
			var watch = new Stopwatch();
			long last = 0, maxInterval = 0;
			void Tick()
			{
				long now = watch.ElapsedMilliseconds;
				maxInterval = Math.Max(maxInterval, now - last);
				last = now;
			}
			timer.Tick += (_, _) => Tick();
			_pageCommandProgressProbe = name => phases[name] = watch.ElapsedMilliseconds;
			timer.Start();
			watch.Start();
			bool ok = mode switch
			{
				"delete" => await DeleteThumbnailPagesAsync(_doc, [target]),
				"insert" => await MutateThumbnailPagesAsync("Insert", target, imported, "1", 0),
				"paste" => await PasteThumbnailPagesAsync(session, target),
				_ => await InsertBlankPagesAsync(target, 421, 538, 1, "test")
			};
			Tick();
			timer.Stop();
			long ms = watch.ElapsedMilliseconds;
			_pageCommandProgressProbe = null;
			RegionCheck(ok && _doc.PageCount == final && session == _s, "page command " + mode + " " + TxtStatus.Text);
			if (mode != "delete")
				RegionCheck(Math.Abs(_doc.GetPageSize(target).Width - width) < 0.1, "inserted size");
			if (atTarget) RegionCheck(_page == target, "edited page selected");
			await RegionWaitAsync(Presented, "edited page displayed");
			long displayed = watch.ElapsedMilliseconds;
			long? saveMs = null;
			if (mode != "blank")
			{
				RegionCheck(hash.SequenceEqual(FileHash()), "no write before Save");
				await session.Undo.UndoAsync();
				RegionCheck(_doc.PageCount == initial, "undo page count");
				await session.Undo.RedoAsync();
				RegionCheck(_doc.PageCount == final, "redo page count");
				var save = Stopwatch.StartNew();
				RegionCheck(await SaveCurrentPdfAsync(), "save page edit " + TxtStatus.Text);
				saveMs = save.ElapsedMilliseconds;
			}
			using (await PdfiumGate.EnterAsync())
			using (var reopened = new PdfDocument(path))
			{
				RegionCheck(reopened.PageCount == final, "reopen saved page count");
				if (Environment.GetEnvironmentVariable("LYPDF_PAGE_COMMAND_DIRTY") == "1")
					RegionCheck(AnnotPdfReader.Read(reopened).Values.SelectMany(v => v).Any(a => a.Note == "page test"),
						"unsaved annotation survived the page edit");
			}
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = true, mode, initial, final, target, atTarget, copyMs, ms, displayed, saveMs, maxInterval, phases }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = false, mode, Error = error.ToString(), phases, Page = _page, Settled, _pendingRender }));
			Environment.Exit(1);
		}
	}
}
