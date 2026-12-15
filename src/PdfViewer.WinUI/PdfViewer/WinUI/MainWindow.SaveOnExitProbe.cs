using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunSaveOnExitProbeAsync(string directory)
	{
		string proof = System.IO.Path.Combine(directory, "save-on-exit.json");
		string first = System.IO.Path.Combine(directory, "退出测试-只读.pdf");
		string second = System.IO.Path.Combine(directory, "退出测试-后台.pdf");
		string unchanged = _s.FilePath!;
		FileAttributes? originalAttributes = null;
		try
		{
			byte[] unchangedBytes = File.ReadAllBytes(unchanged);
			int originalPages = _s.PageCount;
			RegionCheck(originalPages > 0, "exit fixture contains pages");
			bool expectConflict = Environment.GetEnvironmentVariable("LYPDF_EXIT_CONFLICT_PROBE") == "1";

			void CheckSavedFile(string path, string note, bool bookmarks)
			{
				using var reopened = new PdfDocument(path);
				RegionCheck(reopened.PageCount == originalPages &&
					AnnotPdfReader.Read(reopened).TryGetValue(0, out var marks) && marks.Any(item => item.Note == note),
					"reopened exit save retains all pages and the expected first-page annotation: " + note);
				if (bookmarks)
					RegionCheck(reopened.GetBookmarksTree().Any(node => node.Title == "exit-bookmark" && node.Page == 0),
						"reopened bookmark targets the first page");
			}
			File.Copy(unchanged, first);
			File.Copy(unchanged, second);

			RegionCheck(await OpenPdfAsync(first), "open first exit fixture");
			var firstTab = _s;
			CommitSpec(new AnnotSpec { Type = "rect", Note = "exit-first", Pts = [new(30, 40), new(80, 90)] });
			RegionCheck(await OpenPdfAsync(second), "open background exit fixture");
			var secondTab = _s;
			CommitSpec(new AnnotSpec { Type = "line", Note = "exit-second", Pts = [new(50, 90), new(120, 130)] });
			secondTab.PendingBookmarks = [new OutlineItem { Title = "exit-bookmark", Page = 0 }];
			await ActivateSessionAsync(_book.FindByPath(unchanged));
			RegionCheck(_book.Count == 3 && _s != firstTab && _s != secondTab, "unchanged document is active");

			originalAttributes = File.GetAttributes(first);
			File.SetAttributes(first, originalAttributes.Value | FileAttributes.ReadOnly);
			Task exit = RequestWindowCloseAsync();
			await ClickAsync(() => _windowCloseDialog, "PrimaryButton");
			await ClickAsync(() => _saveFailureDialog, "CloseButton");
			await exit.WaitAsync(TimeSpan.FromSeconds(15));
			RegionCheck(!_shutdownRequested && _book.Count == 3 && firstTab.HasUnsavedAnnotations && secondTab.HasUnsavedAnnotations,
				"cancelling read-only recovery keeps all three tabs and edits");
			RegionCheck(unchangedBytes.SequenceEqual(File.ReadAllBytes(first)) && unchangedBytes.SequenceEqual(File.ReadAllBytes(second)),
				"cancel did not write either dirty file");

			Closed += (_, _) =>
			{
				try
				{
					RegionCheck(!expectConflict && _shutdownComplete && firstTab.Doc == null && secondTab.Doc == null,
						"the reader closed through its orderly document shutdown");
					RegionCheck(!unchangedBytes.SequenceEqual(File.ReadAllBytes(first)) &&
						!unchangedBytes.SequenceEqual(File.ReadAllBytes(second)) &&
						unchangedBytes.SequenceEqual(File.ReadAllBytes(unchanged)),
						"both modified files were written and the clean file was untouched");
					using (PdfiumGate.Enter())
					{
						CheckSavedFile(first, "exit-first", false);
						CheckSavedFile(second, "exit-second", true);
					}
					File.WriteAllText(proof, JsonSerializer.Serialize(new
					{
						PagesPerSavedDocument = originalPages, ReopenedEdits = true,
						Passed = true, CancelledSaveKeepsAllTabs = true, RetriedReadOnlySave = true,
						InactiveFilesSaved = 2, UneditedFileUnchanged = true, WindowClosed = true
					}));
				}
				catch (Exception error)
				{
					RecordFailure(error);
				}
			};

			await ActivateSessionAsync(_book.FindByPath(unchanged));
			exit = RequestWindowCloseAsync();
			await ClickAsync(() => _windowCloseDialog, "PrimaryButton");
			await RegionWaitAsync(() => _saveFailureDialog?.IsLoaded == true, "read-only save recovery appeared again");
			File.SetAttributes(first, originalAttributes.Value);
			byte[]? external = null;
			if (expectConflict)
			{
				external = File.ReadAllBytes(Path.Combine(directory, "external-revision.pdf"));
				File.WriteAllBytes(second, external);
			}
			await ClickAsync(() => _saveFailureDialog, "SecondaryButton");
			if (external != null)
			{
				bool ConflictShown() => _saveFailureDialog?.IsLoaded == true &&
					string.IsNullOrEmpty(_saveFailureDialog.SecondaryButtonText);
				if (LargeDrawing())
				{
					var wait = System.Diagnostics.Stopwatch.StartNew();
					while (!ConflictShown() && !exit.IsCompleted && wait.Elapsed < ExitDeadline()) await Task.Delay(25);
					RegionCheck(ConflictShown(), "version conflict without overwrite/retry");
				}
				else await RegionWaitAsync(ConflictShown, "version conflict without overwrite/retry");
				await ClickAsync(() => _saveFailureDialog, "CloseButton");
				await exit.WaitAsync(ExitDeadline());
				RegionCheck(!_shutdownRequested && _book.Count == 3 && secondTab.HasUnsavedAnnotations &&
					secondTab.PendingBookmarks?.Any(node => node.Title == "exit-bookmark") == true &&
					external.SequenceEqual(File.ReadAllBytes(second)), "conflict kept revised disk and unsaved edits");
				await ActivateSessionAsync(secondTab);
				var copy = Path.Combine(directory, "冲突工作副本.pdf");
				RegionCheck(await SaveCurrentPdfAsync(() => copy, saveAs: true) && external.SequenceEqual(File.ReadAllBytes(second)),
					"save edits to a separate PDF");
				using (await PdfiumGate.EnterAsync())
				{
					CheckSavedFile(first, "exit-first", false);
					CheckSavedFile(copy, "exit-second", true);
				}
				File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = true, Conflict = true, ExternalPreserved = true,
					ExitCancelled = true, PagesPerSavedDocument = originalPages, ReopenedEdits = true }));
				Environment.Exit(0);
				return;
			}
			await exit.WaitAsync(ExitDeadline());
			RegionCheck(_shutdownComplete, "save retry succeeded and continues to save the remaining open PDFs");
		}
		catch (Exception error)
		{
			if (originalAttributes is { } attributes)
			{
				File.SetAttributes(first, attributes);
			}
			RecordFailure(error);
			Environment.Exit(1);
		}

		// A full-size drawing can need two native saves and two complete readbacks.
		// Long-running acceptance uses explicit opt-in. The normal CI budget stays unchanged.
		static bool LargeDrawing() => Environment.GetEnvironmentVariable("LYPDF_LARGE_DRAWING_PROBE") == "1";
		static TimeSpan ExitDeadline() => TimeSpan.FromSeconds(LargeDrawing() ? 120 : 25);

		void RecordFailure(Exception error) =>
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));

		async Task ClickAsync(Func<ContentDialog?> getDialog, string buttonName)
		{
			Button? button = null;
			await RegionWaitAsync(() =>
			{
				if (getDialog() is { IsLoaded: true } dialog)
				{
					button = TypographyVisuals(dialog).OfType<Button>().FirstOrDefault(control => control.Name == buttonName);
				}
				return button != null;
			}, "find exit test button " + buttonName);
			InvokeRegionButton(button!);
		}
	}
}
