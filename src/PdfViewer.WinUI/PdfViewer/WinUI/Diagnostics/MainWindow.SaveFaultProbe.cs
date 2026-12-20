// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunSaveFaultProbeAsync(string directory)
	{
		string result = Path.Combine(directory, "save-faults.json");
		string phase = "prepare";
		try
		{
			string seed = Path.GetFullPath(Path.Combine(directory, "seed.pdf"));
			RegionCheck(string.Equals(_s.FilePath, seed, StringComparison.OrdinalIgnoreCase), "use isolated seed");
			string ticket = Guid.ParseExact(Environment.GetEnvironmentVariable("LYPDF_SAVE_FAULT_TICKET")!, "N").ToString("N");
			string live = Path.GetFullPath(Path.Combine(directory, "online-" + ticket));
			string hidden = Path.GetFullPath(Path.Combine(directory, "offline-" + ticket));
			string target = Path.Combine(live, "shared.pdf");
			string alternate = Path.Combine(directory, "preserved.pdf");
			RegionCheck(!Directory.Exists(live) && !Directory.Exists(hidden) && !File.Exists(alternate), "new fixture paths");
			Directory.CreateDirectory(live);
			File.Copy(seed, target);
			var digest = Hash(seed);
			RegionCheck(await OpenPdfAsync(target), "open disposable document");
			var tab = _s;
			await RegionWaitAsync(() => tab.BookmarkReadOperations == 0, "initial bookmarks");
			var original = tab.DiskVersion;
			var marker = new AnnotSpec { Type="rect", Pts=[new(73,102),new(182,171)] };
			CommitSpec(marker);
			int undo = tab.Undo.UndoCount;
			CheckPending();

			phase = "read-only";
			var attributes = File.GetAttributes(target);
			try
			{
				File.SetAttributes(target, attributes | FileAttributes.ReadOnly);
				Task<bool> readOnly = SaveCurrentPdfAsync();
				await Respond(readOnly, "目标文件只读或没有写入权限。当前编辑已保留。", true, "CloseButton");
				RegionCheck(!await readOnly && Hash(target)==digest, "read-only rejection");
				CheckPending();
			}
			finally { File.SetAttributes(target, attributes); }

			phase = "locked";
			using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				Task<bool> locked = SaveCurrentPdfAsync();
				await Respond(locked, "文件正被其他程序占用。当前编辑已保留。", true, "CloseButton");
				RegionCheck(!await locked && Hash(target)==digest, "sharing violation");
				CheckPending();
			}

			phase = "offline";
			// Only the unique folder created above is made unavailable. Never unmount
			// a disk or interrupt the user's network connection.
			RegionCheck(Directory.GetFileSystemEntries(live).SequenceEqual([target], StringComparer.OrdinalIgnoreCase) &&
				(File.GetAttributes(live) & FileAttributes.ReparsePoint)==0, "test folder is private");
			Directory.Move(live, hidden);
			Task<bool> recover;
			try
			{
				recover = SaveCurrentPdfAsync();
				await Expect(recover, "目标位置暂时无法访问。当前编辑已保留。", true);
				RegionCheck(!Directory.Exists(live) && Hash(Path.Combine(hidden, "shared.pdf"))==digest, "no recreation");
				CheckPending();
			}
			finally { Directory.Move(hidden, live); }
			phase = "retry";
			await ClickDocumentProbeDialogAsync(() => _saveFailureDialog, "SecondaryButton");
			await RequireSuccess(recover);
			RegionCheck(!tab.HasUnsavedChanges && Hash(target)!=digest, "committed after reconnect");
			await ReadBack(target, marker.Id);
			string saved = Hash(target);

			phase = "quota";
			var approval = tab.DiskVersion!;
			try
			{
				AssemblyMergeDestination.PublishCore(approval, output =>
				{
					output.Write("%PDF-"u8);
					output.Flush();
					throw new IOException("Injected disk full", unchecked((int)0x80070070));
				}, default);
				throw new InvalidOperationException("Quota error missing.");
			}
			catch (IOException error) when (SaveIoErrors.Classify(error)==SaveIoFailure.NoSpace)
			{
				var dialog = BuildSaveFailureDialog(SaveResult.Failure(error), error, target, false, out var retry, out _);
				RegionCheck(retry && dialog.SecondaryButtonText == UiText.L("继续保存") &&
					Hash(target)==saved && Directory.GetFiles(live).Length==1, "quota UI and staged bytes");
			}

			phase = "lost acknowledgement";
			string pending = Path.Combine(directory, "unconfirmed.pdf");
			File.Copy(target, pending);
			var interrupted = AssemblyMergeDestination.Capture(pending, []);
			try
			{
				AssemblyMergeDestination.PublishCore(interrupted, output =>
				{
					using var input = File.OpenRead(seed);
					input.CopyTo(output);
				}, default, beforeAcknowledgement: step =>
				{
					if (step==AssemblyMergeDestination.RenameStep.Publish)
						throw new IOException("Injected lost response", unchecked((int)0x80070040));
				});
				throw new InvalidOperationException("Missing interrupted response.");
			}
			catch (AssemblyMergeDestination.UnconfirmedSaveException error)
			{
				var failure = SaveResult.Failure(error);
				var dialog = BuildSaveFailureDialog(failure, error, pending, false, out var retry, out var local);
				RegionCheck(!failure.Completed && !failure.DiskPublished && failure.OfferRecovery &&
					!retry && local && string.IsNullOrEmpty(dialog.SecondaryButtonText) &&
					Hash(error.PossibleBackup!)==saved && Hash(pending)==digest, "both versions retained without retry");
			}

			phase = "external writer";
			bool peer = Environment.GetEnvironmentVariable("LYPDF_SAVE_FAULT_PEER") == "1";
			var extra = new AnnotSpec { Type="line", Pts=[new(89,57),new(280,165)] };
			CommitSpec(extra);
			if (peer)
			{
				File.WriteAllText(Path.Combine(directory, "peer.ready"), saved);
				var watch = Stopwatch.StartNew();
				while (!File.Exists(Path.Combine(directory, "peer.done")) && watch.Elapsed.TotalSeconds<100)
					await Task.Delay(100);
				RegionCheck(File.Exists(Path.Combine(directory, "peer.done")), "peer completion");
			}
			else File.Copy(seed, target, overwrite:true);
			string external = Hash(target);
			RegionCheck(saved!=external, "peer changed disk version");
			phase = "conflict";
			var fork=SaveCurrentPdfAsync(() => alternate);
			await Respond(fork, "原文件已更改、移走或无法核对版本。没有覆盖磁盘文件，当前编辑仍然保留。", false, "PrimaryButton");
			await RequireSuccess(fork);
			RegionCheck(Hash(target)==external && Hash(seed)==digest && !tab.HasUnsavedChanges &&
				string.Equals(tab.FilePath,alternate,StringComparison.OrdinalIgnoreCase), "peer and original intact");
			await ReadBack(alternate, marker.Id, extra.Id);
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed=true, HashBefore=digest,
				AfterReconnect=saved, External=external, Preserved=Hash(alternate), Peer=peer,
				Unc=Path.GetFullPath(target).StartsWith(@"\\",StringComparison.Ordinal),
				ReadOnly=true, Locked=true, DisconnectedFolder=true, Retry=true, SameTabHistory=true,
				InjectedFullDisk=true, InjectedLostResponse=true, ConflictSaveAs=true, Reopened=true }));

			void CheckPending() => RegionCheck(_s==tab && tab.HasUnsavedChanges && tab.Undo.UndoCount==undo &&
				ReferenceEquals(original,tab.DiskVersion) && AnnotsHere.Any(a=>a.Id==marker.Id), "edits and approval retained");

			async Task RequireSuccess(Task<bool> save)
			{
				var previous = _saveFailureDialog;
				while (!save.IsCompleted && (_saveFailureDialog==null || _saveFailureDialog==previous)) await Task.Delay(40);
				RegionCheck(save.IsCompleted && await save, "unexpected save failure " + TxtStatus.Text);
			}

			async Task Expect(Task<bool> save, string message, bool canRetry)
			{
				while (!save.IsCompleted && _saveFailureDialog?.IsLoaded!=true) await Task.Delay(40);
				RegionCheck(!save.IsCompleted && _saveFailureDialog is { } dialog &&
					!string.IsNullOrEmpty(dialog.SecondaryButtonText)==canRetry &&
					TypographyVisuals(dialog).OfType<TextBlock>().Any(t=>t.Text==UiText.L(message)),
					"recovery options " + TxtStatus.Text);
			}

			async Task Respond(Task<bool> save, string message, bool canRetry, string button)
			{
				await Expect(save, message, canRetry);
				await ClickDocumentProbeDialogAsync(() => _saveFailureDialog, button);
			}

			async Task ReadBack(string path, params string[] ids)
			{
				using var gate = await PdfiumGate.EnterAsync();
				using var reopened = new PdfDocument(path);
				var notes = AnnotPdfReader.Read(reopened)[0];
				RegionCheck(reopened.PageCount==tab.PageCount && ids.All(id=>notes.Any(a=>a.Id==id)), "reopen edits");
			}
		}
		catch (Exception error)
		{
			File.WriteAllText(result,JsonSerializer.Serialize(new { Passed=false, phase, Error=error.ToString(), Status=TxtStatus.Text }));
			Environment.Exit(1);
		}
		Environment.Exit(0);

		static string Hash(string path)
		{
			using var file=File.OpenRead(path);
			return Convert.ToHexString(SHA256.HashData(file));
		}
	}
}
