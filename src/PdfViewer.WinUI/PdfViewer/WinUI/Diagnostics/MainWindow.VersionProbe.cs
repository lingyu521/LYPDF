// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private FileStream? _oldRecordTestLock;

	private async Task ProbeFullDocumentAsync(string directory, string mode)
	{
		string source = Path.Combine(directory, "source.pdf");
		string other = Path.Combine(directory, "occupied.pdf");
		string recovered = Path.Combine(directory, "recovered.pdf");
		string area = Path.Combine(directory, "journal");
		string snapshots = Path.Combine(area, "Snapshots");
		var vault = _recoveryStore.Protected;
		static byte[] Hash(string path) => SHA256.HashData(File.ReadAllBytes(path));
		var testDisk = new ProtectedPdfStore(area, (_, _) => false);
		bool FullSaved() => Directory.Exists(snapshots) && Directory.EnumerateFiles(snapshots, "*.lyfull").Any();
		async Task Ready()
		{
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0 && PageImage.Source != null, "version test ready");
		}
		void CheckEditCommands(string phase)
		{
			RecoveryCheck(BtnDocRotateLeft.IsEnabled && BtnDocRotateRight.IsEnabled &&
				MenuDocRotateLeft.IsEnabled && MenuDocRotateRight.IsEnabled &&
				TglFormatPainter.IsEnabled && MenuFormatPainter.IsEnabled, "Disabled edit commands " + phase);
		}
		void AddEdits(string name)
		{
			RecoveryCheck(CommitSpec(new AnnotSpec { Type = "rect", Note = name, Pts = [new(98,98),new(158,150)] }), "Rectangle");
			RecoveryCheck(ApplyBookmarkEdit(() =>
			{
				var node = new OutlineItem { Title = "Parent " + name, Page = 0 };
				node.Children.Add(new OutlineItem { Title = "Child " + name, Page = 1 });
				_bookmarks.Add(BmItem.FromOutline(node));
				return true;
			}, "Recovery bookmarks"), "Bookmark edit");
		}
		async Task Preview()
		{
			await RegionWaitAsync(() => _localPdfDialog is { IsLoaded:true, IsPrimaryButtonEnabled:true }, "version preview " + TxtStatus.Text);
			RecoveryCheck(TypographyVisuals(_localPdfDialog!).OfType<Image>().Any(i => i.Tag as string == "versionPreview" && i.Source != null),
				"Missing version preview");
			var next = TypographyVisuals(_localPdfDialog!).OfType<Button>().Single(b => b.Tag as string == "versionNext");
			RecoveryCheck(next.IsEnabled, "Cannot browse page two");
			InvokeRegionButton(next);
			await RegionWaitAsync(() => TypographyVisuals(_localPdfDialog!).OfType<TextBlock>()
				.Any(t => t.Text.StartsWith("2 / ", StringComparison.Ordinal)), "second version page");
		}
		async Task ConfirmAfterAsync(ContentDialog parent, string action)
		{
			await ClickDocumentProbeDialogAsync(() => parent, action);
			await RegionWaitAsync(() => _localPdfDialog is { IsLoaded:true } confirm && parent != confirm, "local confirm");
			await ClickDocumentProbeDialogAsync(() => _localPdfDialog, "PrimaryButton");
		}

		if (mode is "full-review-paired" or "full-review-older")
		{
			var entry = _recoveryStore.FindAvailable().Single();
			var latest = vault.List(LocalPdfKind.Snapshot).Files.Single();
			RecoveryCheck(entry.Id == latest.Id && latest.Written >= entry.Updated, "Mismatched recovery generations");
			var startup = ShowDocumentRecoveryAsync();
			await Preview();
			_localPdfDialog!.Hide();
			await startup.WaitAsync(TimeSpan.FromSeconds(5)); // no duplicate prompt for the older edits
			if (mode == "full-review-older")
				await SaveRecoveredCopyAsync(entry, Path.Combine(directory, "earlier.pdf"));
			else
				RecoveryCheck(_recoveryStore.DiscardInactive(entry), "Cannot discard stale record.");
			RecoveryCheck(!_recoveryStore.FindAvailable(true).Any() && vault.Original(entry.Id) == null &&
				vault.List(LocalPdfKind.Snapshot).Files.Single() == latest, "Older record removed the current snapshot.");
			SaveVersionCopy(vault, latest, recovered);
			RecoveryCheck(Convert.ToHexString(Hash(recovered)) == latest.Sha256, "Current snapshot is unusable.");
			return;
		}
		if (mode == "full-stage-shift")
		{
			RecoveryCheck(await CreateAndOpenBlankPdfAsync(PageSizePresets.Find("A4"), PageOrientation.Landscape, 2), "New blank document");
			await Ready();
			AddEdits("Shift");
			RecoveryCheck(await InsertBlankPagesAsync(1, 380, 470, 1, "test"), "Insert before pending child bookmark");
			await Ready();
			await _gate.WaitAsync();
			try
			{
				RecoveryCheck(_s.PendingBookmarks == null && _doc.GetBookmarksTree().Single().Children.Single().Page == 2,
					"Bookmark still targets the inserted page");
			}
			finally { _gate.Release(); }
			await FlushCheckpointAsync(_s);
			RecoveryCheck(FullSaved() && !_recoverable[_s].Failed, "Missing rebased snapshot");
			return;
		}
		if (mode == "full-restore")
		{
			var files = vault.List(LocalPdfKind.Snapshot).Files;
			RecoveryCheck(files.Length >= 1, "Restart did not recover snapshot.");
			var first = files[0];
			var occupiedHash = Hash(other);
			try { SaveVersionCopy(vault, first, other); throw new IOException("Overwrote an existing copy."); }
			catch (RecoveryTargetException) { }
			RecoveryCheck(occupiedHash.SequenceEqual(Hash(other)), "Changed existing destination");
			if (first.Source.Length > 0)
			{
				try { SaveVersionCopy(vault, first, first.Source); throw new IOException("Wrote to original path."); }
				catch (RecoveryTargetException) { }
			}
			_localCopyPicker = () => recovered;
			var display = ShowDocumentRecoveryAsync();
			await Preview();
			await ClickDocumentProbeDialogAsync(() => _localPdfDialog, "PrimaryButton");
			await display;
			RecoveryCheck(vault.Dismissed(first) && File.Exists(recovered) &&
				Convert.ToHexString(Hash(recovered)) == first.Sha256, "Snapshot copy mismatch");
			if (files.Length > 1)
			{
				_localCopyPicker = () => Path.Combine(directory, "other-tab.pdf");
				var more = ShowDocumentRecoveryAsync();
				await Preview();
				await ClickDocumentProbeDialogAsync(() => _localPdfDialog, "PrimaryButton");
				await more;
				RecoveryCheck(vault.Dismissed(files[1]), "Missed other tab.");
			}
			await ShowDocumentRecoveryAsync();
			Task manual = ShowDocumentRecoveryAsync(true);
			await Preview();
			_localPdfDialog!.Hide();
			await manual;
			return;
		}
		if (mode == "full-local")
		{
			var entry = _recoveryStore.FindAvailable().Single();
			var local = vault.Original(entry.Id)!;
			RecoveryCheck(local != null, "No paired original.");
			await SaveRecoveredCopyAsync(entry, recovered, local);
			RecoveryCheck(vault.Original(entry.Id) == null, "Unpaired cache after recovery.");
			return;
		}
		if (mode is "full-stage-new" or "full-stage-locked" or "full-stage-tabs" or "full-save-new")
		{
			RecoveryCheck(await CreateAndOpenBlankPdfAsync(PageSizePresets.Find("A4"), PageOrientation.Landscape, 2), "New blank document");
			await Ready();
			RecoveryCheck(await InsertBlankPagesAsync(1, 380, 470, 1, "test"), "Insert in unsaved document");
			await Ready();
			AddEdits("New");
			RecoveryCheck(!await SaveCurrentPdfAsync(() => null, true), "Cancel initial Save As");
			RecoveryCheck(FullSaved() && vault.List(LocalPdfKind.Snapshot).Files.Length == 0, "Snapshot inactive too early");
			if (mode == "full-stage-locked")
			{
				string file = Directory.EnumerateFiles(snapshots, "*.lyfull").Single();
				byte[] digest = Hash(file);
				using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
				{
					AddEdits("Unwritten");
					await FlushCheckpointAsync(_s);
					RecoveryCheck(_recoverable[_s].Failed && digest.SequenceEqual(Hash(file)), "Lost the last valid copy");
				}
			}
			if (mode == "full-save-new")
			{
				RecoveryCheck(await SaveCurrentPdfAsync(() => recovered, true), "First save");
				RecoveryCheck(!FullSaved() && vault.List(LocalPdfKind.History).Files.Length == 0, "New file saved as existing");
			}
			if (mode != "full-stage-tabs") return;
		}
		RecoveryCheck(await OpenPdfAsync(source), "Source open");
		await Ready();
		var initial = Hash(source);
		if (mode == "full-stage-retry")
		{
			AddEdits("First");
			await FlushCheckpointAsync(_s);
			var tracking = _recoverable[_s];
			string record = Directory.EnumerateFiles(area, "*.lyrecover").Single();
			var old = Hash(record);
			using (File.Open(record, FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				AddEdits("Latest");
				await FlushCheckpointAsync(_s);
				RecoveryCheck(tracking.Failed && tracking.LastSuccess.HasValue, "No initial failure");
				RecoveryCheck(await OpenPdfAsync(other), "Open background peer");
				await Ready();
				await RegionWaitAsync(() => tracking.Failures >= 2, "Retry while locked");
				RecoveryCheck(old.SequenceEqual(Hash(record)) && _protectionLabel!.Contains("source.pdf"), "Background protection");
				InvokeRegionButton(BtnProtection);
				await RegionWaitAsync(() => _protectionDetails is { IsLoaded:true }, "Protection status");
				RecoveryCheck(TypographyVisuals(_protectionDetails!).OfType<TextBlock>().Any(t => t.Text.Contains("source.pdf")), "Missing failed tab");
				_protectionDetails!.Hide();
			}
			await RegionWaitAsync(() => !tracking.Failed && !tracking.Writing && tracking.SavedRevision == tracking.Revision, "No idle repair");
			RecoveryCheck(!old.SequenceEqual(Hash(record)) && initial.SequenceEqual(Hash(source)), "Unexpected original change");
			return;
		}
		if (mode == "full-warning")
		{
			AddEdits("A");
			RecoveryCheck(await OpenPdfAsync(other), "Open C");
			await Ready();
			AddEdits("C");
			_saveAfterWriteProbe = stage =>
			{
				if (stage != "presentation") return;
				_saveAfterWriteProbe = null;
				throw new IOException("Test post-commit warning");
			};
			var batch = SaveAllDocumentsAsync();
			await RegionWaitAsync(() => _batchResults is { IsLoaded:true }, "Warning not shown");
			RecoveryCheck(string.IsNullOrEmpty(_batchResults!.PrimaryButtonText) &&
				_lastBatchReport.Contains(PdfViewer.Localization.UiText.L("已写入，请核对")) &&
				vault.List(LocalPdfKind.History).Files.Length == 2, "Warning retried or later document skipped");
			await ClickDocumentProbeDialogAsync(() => _batchResults, "CloseButton");
			RecoveryCheck(!await batch && _book.Count == 2, "Warning closed documents");
			return;
		}
		if (mode is "full-cancel" or "full-newfail")
		{
			RecoveryCheck(await CreateAndOpenBlankPdfAsync(PageSizePresets.Find("A4"), PageOrientation.Landscape, 2), "Blank B");
			await Ready();
			var blank = _s;
			AddEdits("New B");
			RecoveryCheck(await OpenPdfAsync(other), "Open C");
			await Ready();
			AddEdits("C");
			bool cancel = mode == "full-cancel";
			_batchNewPicker = () => cancel ? null : other;
			var batch = SaveAllDocumentsAsync();
			await RegionWaitAsync(() => _batchResults is { IsLoaded:true }, "Batch cancelled or occupied");
			RecoveryCheck(blank.HasUnsavedChanges && initial.SequenceEqual(Hash(other)) == cancel &&
				string.IsNullOrEmpty(_batchResults!.PrimaryButtonText), "Cancelled batch or unsafe overwrite");
			await ClickDocumentProbeDialogAsync(() => _batchResults, "CloseButton");
			RecoveryCheck(!await batch && _book.Count == 3, "Unexpected close");
			return;
		}
		if (mode is "full-batch" or "full-conflict")
		{
			string middle = Path.Combine(directory, "middle.pdf");
			File.Copy(source, middle);
			AddEdits("A");
			RecoveryCheck(await OpenPdfAsync(middle), "Open B");
			await Ready();
			AddEdits("B");
			var second = _s;
			RecoveryCheck(await OpenPdfAsync(other), "Open C");
			await Ready();
			AddEdits("C");
			bool conflict = mode == "full-conflict";
			if (conflict) File.AppendAllText(middle, "\n% external revision");
			else File.SetAttributes(middle, File.GetAttributes(middle) | FileAttributes.ReadOnly);
			var expected = Hash(middle);
			var batch = SaveAllDocumentsAsync();
			try
			{
				await RegionWaitAsync(() => _batchResults is { IsLoaded:true }, "Batch summary " + TxtStatus.Text);
				RecoveryCheck(second.HasUnsavedChanges && expected.SequenceEqual(Hash(middle)) &&
					!initial.SequenceEqual(Hash(source)) && !initial.SequenceEqual(Hash(other)), "Stop or overwrite on B");
				RecoveryCheck(vault.List(LocalPdfKind.History).Files.Length == 2, "Wrong initial history");
				RecoveryCheck(string.IsNullOrEmpty(_batchResults!.PrimaryButtonText) == conflict, "Unsafe retry availability");
			}
			finally { if (!conflict) File.SetAttributes(middle, FileAttributes.Normal); }
			await ClickDocumentProbeDialogAsync(() => _batchResults, conflict ? "CloseButton" : "PrimaryButton");
			RecoveryCheck(await batch != conflict && second.HasUnsavedChanges == conflict, "Batch outcome");
			var entries = vault.List(LocalPdfKind.History).Files;
			RecoveryCheck(entries.Length == (conflict ? 2 : 3) && entries.Select(e => e.Source).Distinct().Count() == entries.Length &&
				expected.SequenceEqual(Hash(middle)) == conflict, "Repeated successful save or conflict overwrite");
			return;
		}
		if (mode == "full-rotate")
		{
			CheckEditCommands("after open");
			for (int i = 1; i <= 4; i++)
			{
				var prior = Hash(source);
				InvokeRegionButton(BtnDocRotateRight);
				await RegionWaitAsync(() => !_pageEditInFlight && _s.HasUnsavedChanges, "rotate with toolbar");
				CheckEditCommands("after rotation " + i);
				RecoveryCheck(await SaveCurrentPdfAsync(), "Save rotated document " + i);
				CheckEditCommands("after save " + i);
				var versions = vault.List(LocalPdfKind.History).Files;
				RecoveryCheck(versions.Length == Math.Min(i, 3) && prior.SequenceEqual(SHA256.HashData(vault.Read(versions[0]))),
					"Rotation backup does not match previous disk version " + i);
				await Ready();
			}
			var history = vault.List(LocalPdfKind.History).Files;
			for (int index = 0; index < history.Length; index++)
				SaveVersionCopy(vault, history[index], Path.Combine(directory, $"previous-{index}.pdf"));
			File.Copy(source, recovered);
			return;
		}
		if (mode == "full-stage-preblank")
		{
			Directory.CreateDirectory(area);
			using (File.Open(Path.Combine(area, "Versions"), FileMode.CreateNew, FileAccess.Write))
			{
				AddEdits("Before");
				RecoveryCheck(!await InsertBlankPagesAsync(1, 380, 470, 1, "test"), "Unprotected insertion");
				RecoveryCheck(Directory.EnumerateFiles(area, "*.lyrecover").Any() && testDisk.Original(_recoverable[_s].Id) != null &&
					initial.SequenceEqual(Hash(source)), "Insertion left previous edits unprotected");
			}
			return;
		}
		if (mode is "full-stage-paired" or "full-stage-older")
		{
			AddEdits("Earlier");
			await FlushCheckpointAsync(_s);
			string record = Directory.EnumerateFiles(area, "*.lyrecover").Single();
			// Hold the earlier record open until this dedicated test process is terminated.
			_oldRecordTestLock = File.Open(record, FileMode.Open, FileAccess.Read, FileShare.Read);
			RecoveryCheck(await RotateThumbnailPageAsync(0, 1), "Cannot rotate after editing");
			await Ready();
			await FlushCheckpointAsync(_s);
			RecoveryCheck(FullSaved() && File.Exists(record) && _oldRecordTestLock.CanRead, "Expected both generations");
			return;
		}
		if (mode is "full-stage-pages" or "full-stage-tabs")
		{
			RecoveryCheck(await DeleteThumbnailPagesAsync(_doc, [1]), "Page removal");
			RecoveryCheck(await MutateThumbnailPagesAsync("Insert", 1, other, "1", 0), "Insert page");
			RecoveryCheck(await MoveThumbnailPagesAsync([2], 0), "Reorder");
			RecoveryCheck(await RotateThumbnailPageAsync(0, 1), "Document rotation");
			await _s.Undo.UndoAsync();
			await _s.Undo.RedoAsync();
			await Ready();
			AddEdits("Structure");
			var tr = _recoverable[_s];
			await RegionWaitAsync(() => tr.SavedRevision == tr.Revision && tr.Write.IsCompleted && FullSaved(), "Page checkpoint " + TxtStatus.Text);
			RecoveryCheck(!tr.Failed && initial.SequenceEqual(Hash(source)), "Premature structural write");
			RecoveryCheck(testDisk.List(LocalPdfKind.Snapshot).Files.Length == (mode == "full-stage-tabs" ? 2 : 1), "Lost session snapshot");
			return;
		}
		if (mode == "full-stage-image")
		{
			// Two supported 4 MP stamps exceed the 32 MiB lightweight limit as base64.
			const int w = 2048, h = 2048;
			for (int k = 0; k < 2; k++)
			{
				byte[] pixels = new byte[w * h * 4];
				for (int i = 0; i < pixels.Length; i += 4) { pixels[i + k] = 200; pixels[i + 3] = 255; }
				int y = 180 + k * 145;
				RecoveryCheck(CommitSpec(new AnnotSpec { Type="stamp", IsImageAnnotation=true, ImageOutline=true,
					Pts=[new(100,y),new(260,y+120)], StampBox=new(100,y,160,120), RasterBgra=pixels, RasterW=w, RasterH=h }), "Image edit");
			}
			AddEdits("Large");
			await FlushCheckpointAsync(_s);
			RecoveryCheck(FullSaved() && !Directory.EnumerateFiles(area, "*.lyrecover").Any(), "Large image not stored");
			return;
		}
		if (mode == "full-undo")
		{
			RecoveryCheck(await RotateThumbnailPageAsync(0, 1), "Rotate before undo");
			await FlushCheckpointAsync(_s);
			RecoveryCheck(FullSaved(), "No page snapshot before undo");
			await _s.Undo.UndoAsync();
			await FlushCheckpointAsync(_s);
			RecoveryCheck(!FullSaved(), "Undo to a clean revision kept a snapshot.");
			await _s.Undo.RedoAsync();
			await FlushCheckpointAsync(_s);
			RecoveryCheck(FullSaved(), "Redo did not recreate a snapshot");
			RecoveryCheck(await SaveCurrentPdfAsync() && !FullSaved(), "Page publication did not retire the record");
			await _s.Undo.UndoAsync();
			await FlushCheckpointAsync(_s);
			RecoveryCheck(FullSaved(), "Undo after save did not create a new snapshot.");
			var firstId = _recoverable[_s].Id;
			RecoveryCheck(await CreateAndOpenBlankPdfAsync(PageSizePresets.Find("A4"), PageOrientation.Portrait, 1), "Another untitled PDF");
			await Ready();
			await RegionWaitAsync(() => testDisk.List(LocalPdfKind.Snapshot).Files.Length == 2, "Initial empty document snapshot");
			var close = CloseCurrentFileAsync();
			await ClickDocumentProbeDialogAsync(() => Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
				.Select(p => p.Child).OfType<Microsoft.UI.Xaml.UIElement>().SelectMany(TypographyVisuals)
				.OfType<ContentDialog>().FirstOrDefault(dialog => Equals(dialog.Content,
					PdfViewer.Localization.UiText.L("此 PDF 尚未保存。是否保存后关闭？"))), "SecondaryButton");
			await close;
			RecoveryCheck(testDisk.List(LocalPdfKind.Snapshot).Files.Single().Id == firstId, "Wrong session discarded");
			return;
		}
		if (mode == "full-policy")
		{
			var task = ShowProtectionSettingsAsync();
			await RegionWaitAsync(() => _localPdfDialog is { IsLoaded:true }, "settings dialog");
			var list = TypographyVisuals(_localPdfDialog!).ToArray();
			list.OfType<TextBox>().Single(b => b.Tag as string == "protectVersions").Text = "2";
			list.OfType<CheckBox>().Single(b => b.Tag as string == "protectShared").IsChecked = false;
			InvokeRegionButton(list.OfType<Button>().Single(b => b.Tag as string == "protectExclude"));
			await RegionWaitAsync(() => list.OfType<TextBox>().Any(b => b.Text == source), "excluded path");
			await ClickDocumentProbeDialogAsync(() => _localPdfDialog, "PrimaryButton");
			await task;
			var opted = vault.Options();
			RecoveryCheck(!opted.Includes(source) && !opted.SharedHistory && opted.Versions == 2, "Excluded path");
			AddEdits("Excluded");
			await FlushCheckpointAsync(_s);
			RecoveryCheck(await SaveCurrentPdfAsync(), "Excluded file save");
			vault.Configure(new(false, false));
			AddEdits("Disabled");
			await FlushCheckpointAsync(_s);
			RecoveryCheck(await SaveCurrentPdfAsync(), "Disabled file save");
			RecoveryCheck(!FullSaved() && !Directory.EnumerateFiles(area, "*.lyrecover").Any() &&
				vault.List(LocalPdfKind.History).Files.Length == 0, "Exclusion leaked data");
			return;
		}
		if (mode == "full-blocked")
		{
			Directory.CreateDirectory(area);
			AddEdits("Protected");
			using (File.Open(Path.Combine(area, "Versions"), FileMode.CreateNew, FileAccess.Write))
			{
				var fail = await SaveCurrentPdfAttemptAsync(_s, _doc, source);
				RecoveryCheck(fail.Error is AssemblyMergeDestination.HistoryWriteException && !fail.DiskPublished &&
					_s.HasUnsavedChanges && initial.SequenceEqual(Hash(source)), "Backup failure changed source.");
				CheckEditCommands("after failed backup");
				RecoveryCheck(await SaveCurrentPdfAsync(() => recovered, true), "Cannot save to separate file after history failure");
				CheckEditCommands("after save as");
			}
			return;
		}
		RecoveryCheck(mode == "full-history", "Unexpected mode");
		RecoveryCheck(await InsertBlankPagesAsync(1, 380, 470, 1, "test"), "Immediate page save");
		CheckEditCommands("after immediate blank page save");
		var original = vault.List(LocalPdfKind.History).Files.Single();
		RecoveryCheck(initial.SequenceEqual(SHA256.HashData(vault.Read(original))), "Wrong version for immediate page save");
		_localCopyPicker = () => recovered;
		var preview = ShowHistoryAsync();
		await Preview();
		await ClickDocumentProbeDialogAsync(() => _localPdfDialog, "PrimaryButton");
		await preview;
		RecoveryCheck(initial.SequenceEqual(Hash(recovered)), "History preview copy changed bytes");
		for (int i = 0; i < 4; i++)
		{
			await Ready();
			var expected = Hash(source);
			AddEdits("Version " + i);
			RecoveryCheck(await SaveCurrentPdfAsync(), "Save history");
			var versions = vault.List(LocalPdfKind.History).Files;
			RecoveryCheck(versions.Length == Math.Min(i + 2, 3) && expected.SequenceEqual(SHA256.HashData(vault.Read(versions[0]))), "Rotation");
		}
		var dialog = ShowHistoryAsync();
		await Preview();
		await ConfirmAfterAsync(_localPdfDialog!, "SecondaryButton");
		await RegionWaitAsync(() => _localPdfDialog is { IsLoaded:true, IsPrimaryButtonEnabled:true } &&
			vault.List(LocalPdfKind.History).Files.Length == 2, "Delete a single historical version");
		var last = _localPdfDialog!;
		InvokeRegionButton(TypographyVisuals(last).OfType<Button>().Single(b => b.Tag as string == "versionClear"));
		await RegionWaitAsync(() => _localPdfDialog is { IsLoaded:true } confirm && confirm != last, "clear history confirmation");
		await ClickDocumentProbeDialogAsync(() => _localPdfDialog, "PrimaryButton");
		await RegionWaitAsync(() => vault.List(LocalPdfKind.History).Files.Length == 0, "Clear history");
		await RegionWaitAsync(() => _localPdfDialog is { IsLoaded:true }, "empty history");
		_localPdfDialog!.Hide();
		await dialog;
	}
}
