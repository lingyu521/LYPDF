using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunSaveAsProbeAsync(string directory)
	{
		string proof = Path.Combine(directory, "save-as.json");
		try
		{
			var menu = MainMenu.Items.Single(item => item.Items.Contains(MenuSave));
			RegionCheck(menu.Items.Contains(MenuSaveAsPdf) && MenuSaveAsPdf.KeyboardAcceleratorTextOverride == "Ctrl+Shift+S" &&
				RootGrid.KeyboardAccelerators.Count(item => item.Key == VirtualKey.S &&
					item.Modifiers == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift)) == 1 &&
				!MainMenu.Items.SelectMany(group => group.Items).OfType<MenuFlyoutItem>()
					.Any(item => item.Text.Contains("Revu", StringComparison.OrdinalIgnoreCase) &&
						(item.Text.Contains("填充") || item.Text.Contains("hatch", StringComparison.OrdinalIgnoreCase))), "file and annotation menus");
			var tab = _s;
			var source = tab.FilePath!;
			var original = File.ReadAllBytes(source);
			var copy = Path.Combine(directory, "另存 副本.pdf");
			var existing = Path.Combine(directory, "已存在.pdf");
			File.Copy(source, existing);
			await RegionWaitAsync(() => tab.BookmarkReadOperations == 0, "initial bookmarks");
			var note = new AnnotSpec { Type = "rect", Pts = [new(60, 60), new(160, 140)] };
			CommitSpec(note);
			tab.PendingBookmarks = [new OutlineItem { Title = "保存测试", Page = 0 }];
			RegionCheck(await OpenPdfAsync(source.Replace('\\', '/')) && _book.Count == 1 && _s == tab && tab.HasUnsavedChanges,
				"path alias keeps existing edited tab");
			RegionCheck(!await SaveCurrentPdfAsync(() => null, saveAs: true) && tab.FilePath == source && tab.HasUnsavedChanges, "picker cancel");
			foreach (string occupied in new[] { source, existing })
			{
				Task<bool> duplicate = SaveCurrentPdfAsync(() => occupied, saveAs: true);
				await ClickDocumentProbeDialogAsync(() => _saveFailureDialog, "CloseButton");
				RegionCheck(!await duplicate && original.SequenceEqual(File.ReadAllBytes(occupied)) && tab.HasUnsavedChanges,
					"cannot replace existing files through Save As");
			}
			RegionCheck(await SaveCurrentPdfAsync(() => copy, saveAs: true) && _doc.FilePath == copy && tab.FilePath == copy &&
				!tab.HasUnsavedChanges && original.SequenceEqual(File.ReadAllBytes(source)), "save as keeps source intact and switches tab");
			using (await PdfiumGate.EnterAsync())
			using (var saved = new PdfDocument(copy))
				RegionCheck(saved.PageCount == tab.PageCount && saved.GetBookmarksTree().Any(node => node.Title == "保存测试") &&
					AnnotPdfReader.Read(saved).Values.SelectMany(items => items).Any(item => item.Id == note.Id), "reopen saved edits");
			CommitSpec(new AnnotSpec { Type = "line", Pts = [new(60, 90), new(80, 120)] });
			RegionCheck(await SaveCurrentPdfAsync() && original.SequenceEqual(File.ReadAllBytes(source)), "save only changes new document");
			bool? reused = null;
			_saveSnapshotProbe = value => reused = value;
			try
			{
				RegionCheck(await SaveCurrentPdfAsync() && reused == true, "reuse untouched serialized snapshot");
				using (await PdfiumGate.EnterAsync())
				using (var reopened = new PdfDocument(copy))
					RegionCheck(reopened.GetBookmarksTree().Any(node => node.Title == "保存测试") &&
						AnnotPdfReader.Read(reopened).Values.SelectMany(page => page).Any(a => a.Id == note.Id),
						"unchanged save preserves edited content");
			}
			finally { _saveSnapshotProbe = null; }
			byte[] current = File.ReadAllBytes(copy);
			File.Move(copy, copy + ".previous");
			File.WriteAllBytes(copy, current);
			CommitSpec(new AnnotSpec { Type = "rect", Pts = [new(10, 12), new(65, 85)] });
			var latest = Path.Combine(directory, "恢复另存.pdf");
			Task<bool> recover = SaveCurrentPdfAsync(() => latest);
			await ClickDocumentProbeDialogAsync(() => _saveFailureDialog, "PrimaryButton");
			RegionCheck(await recover && tab.FilePath == latest && File.ReadAllBytes(copy).SequenceEqual(current),
				"same-content replacement detected by identity, recovery uses a new path");

			int warnings = 0;
			foreach (var point in new[] { "history", "bookmarks", "release", "presentation" })
			{
				var target = Path.Combine(directory, point + ".pdf");
				var marker = new AnnotSpec { Type = "line", Pts = [new(12, 13), new(130, 131)] };
				CommitSpec(marker);
				_saveAfterWriteProbe = stage => { if (point == stage) throw new InvalidOperationException("test-" + stage); };
				bool ok;
				int attempts = 0;
				try { ok = await SaveCurrentPdfAsync(() => { attempts++; return target; }, saveAs: true); }
				finally { _saveAfterWriteProbe = null; }
				warnings++;
				RegionCheck(!ok && attempts == 1 && _saveFailureDialog == null && tab.FilePath == target &&
					TxtStatus.Text == UiText.L("文件已写入，但窗口未完成更新。请核对文件并重新打开。"), "committed warning at " + point);
				using (await PdfiumGate.EnterAsync())
				using (var saved = new PdfDocument(target))
					RegionCheck(AnnotPdfReader.Read(saved).Values.SelectMany(items => items).Any(item => item.Id == marker.Id),
						"committed file reopens at " + point);
			}
			int signatures = 0;
			foreach (string signed in Directory.EnumerateFiles(directory, "*-signed.pdf").ToArray())
			{
				byte[] payload = File.ReadAllBytes(signed);
				var destination = signed + ".copy.pdf";
				RegionCheck(await OpenPdfAsync(signed) && _doc.HasSignatures, "open signed source");
				int count = _doc.SignatureCount;
				RegionCheck(await SaveCurrentPdfAsync(() => destination, saveAs: true) && _doc.FilePath == destination &&
					_doc.SignatureCount == count && payload.SequenceEqual(File.ReadAllBytes(signed)) &&
					payload.SequenceEqual(File.ReadAllBytes(destination)), "Save As retains signed payload");
				signatures++;
			}
			var countBefore = _book.Count;
			for (int index = 0; index < 12; index++)
			{
				string other = Path.Combine(directory, $"alias{index}.pdf");
				File.Copy(source, other);
				RegionCheck(await OpenPdfAsync(other), "open canonical path");
				var opened = _s;
				RegionCheck(await OpenPdfAsync(other.Replace('\\', '/')) && _s == opened &&
					await OpenPdfAsync(Path.Combine(directory, ".", Path.GetFileName(other))) && _s == opened,
					"slash and dot aliases retain original tab");
			}
			RegionCheck(_book.Count == countBefore + 12 &&
				RecentStore.Items.Count(item => Path.GetFileName(item.Path).StartsWith("alias", StringComparison.Ordinal)) == 12,
				"twelve distinct tabs and recent items");
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = true, Menu = true, Cancel = true, Original = true,
				SignedCopies = signatures, PathAliases = 12,
				Duplicate = true, Reopened = true, IdentityConflict = true, PostCommitWarnings = warnings, ReusedSnapshot = reused }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}
	}
}
