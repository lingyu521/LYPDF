// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private ContentDialog? _batchResults;
	private Func<string?>? _batchNewPicker;
	private string _lastBatchReport = "";
	private enum BatchState { Skipped, Saved, Warning, Failed, Cancelled, Review }

	private async Task<bool> SaveDirtyDocumentsAsync(IReadOnlyList<TabSession> dirty, bool forExit = false)
	{
		// Closing a window or a tab set retains its original per-document
		// cancellation boundary. Only the explicit Save All command continues.
		foreach (var session in dirty)
			if (!await SaveDocumentIfDirtyAsync(session)) return ReportUnsavedDocument(session, forExit);
		TabSession? remaining = _book.Sessions.FirstOrDefault(session => session.HasUnsavedChanges);
		return remaining == null || ReportUnsavedDocument(remaining, forExit);
	}

	private async Task<bool> SaveBatchAsync(IReadOnlyList<TabSession> dirty)
	{
		var plan = dirty.Select(s => (Session:s, Doc:s.Doc, Path:s.FilePath, Version:s.DiskVersion)).ToArray();
		var states = new BatchState[plan.Length];
		var details = new string?[plan.Length];
		string Label(BatchState state) => state switch
		{
			BatchState.Saved => UiText.L("已保存"),
			BatchState.Failed => UiText.L("保存失败"),
			BatchState.Warning => UiText.L("已写入，请核对"),
			BatchState.Cancelled => UiText.L("已取消"),
			BatchState.Review => UiText.L("冲突或结果待核对"),
			_ => UiText.L("未处理")
		};
		bool Matches(int index)
		{
			var item = plan[index];
			var s = item.Session;
			return _book.Sessions.Contains(s) && s.HasUnsavedChanges && s.Doc == item.Doc &&
				s.Doc is { IsDisposed:false, HasSignatures:false } && s.FilePath == item.Path &&
				ReferenceEquals(s.DiskVersion, item.Version) && !s.SaveNeedsReview;
		}
		var todo = Enumerable.Range(0, plan.Length).ToArray();
		while (true)
		{
			bool cancelled = false;
			foreach (int i in todo)
			{
				if (_shutdownRequested) return false;
				var item = plan[i];
				var s = item.Session;
				details[i] = null;
				states[i] = BatchState.Review;
				try
				{
					if (!Matches(i))
					{
						if (s.Doc?.HasSignatures == true) states[i] = BatchState.Skipped;
						continue;
					}
					await ActivateSessionAsync(s);
					while (s.BookmarkReadOperations > 0 && s == _book.Active && !_shutdownRequested) await Task.Delay(25);
					if (_shutdownRequested || s != _book.Active || !Matches(i)) continue;
					bool create = s.RequiresSaveAs || string.IsNullOrEmpty(item.Path);
					string? target = item.Path;
					if (create)
					{
						target = _batchNewPicker != null ? _batchNewPicker() : Win32FileDialog.SelectNewPdfPath(
							WinRT.Interop.WindowNative.GetWindowHandle(this), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
							s.DisplayName, UiText.L("另存为 PDF"));
						if (target == null)
						{
							await FlushCheckpointAsync(s);
							states[i] = BatchState.Cancelled;
							cancelled = true;
							break;
						}
						if (!Matches(i)) continue;
					}
					var result = await SaveCurrentPdfAttemptAsync(s, item.Doc!, target!, create);
					states[i] = result switch
					{
						{ Completed:true } when !s.HasUnsavedChanges => BatchState.Saved,
						{ DiskPublished:true } => BatchState.Warning,
						{ State:SaveState.Failed, Error:IOException or UnauthorizedAccessException }
							when result.Error is not AssemblyMergeDestination.VersionConflictException && Matches(i) => BatchState.Failed,
						_ => BatchState.Review
					};
					if (states[i] != BatchState.Saved)
						details[i] = result.Error is AssemblyMergeDestination.HistoryWriteException ? HistoryFailureText() :
							result.Error is UnauthorizedAccessException ? ProtectionFailure(result.Error) : TxtStatus.Text;
					if (result.DiskPublished)
					{
						Title = UiProductCaption + " — " + s.DisplayName;
						TxtTitle.Text = Title;
						SyncTabs();
						RememberOpened(s.FilePath);
					}
				}
				catch (Exception error)
				{
					states[i] = ReferenceEquals(s.DiskVersion, item.Version) ? BatchState.Review : BatchState.Warning;
					details[i] = error.Message;
					Logger.Exception("Save all", error);
				}
			}
			string counts = string.Join(" · ", states.GroupBy(x => x).Select(g => Label(g.Key) + " " + g.Count()));
			_lastBatchReport = UiText.L("保存全部 PDF") + " · " + counts + Environment.NewLine +
				string.Join(Environment.NewLine, plan.Select((p,i) => Label(states[i]) + " · " +
					(p.Path ?? p.Session.DisplayName) + (string.IsNullOrEmpty(details[i]) ? "" : Environment.NewLine + details[i])));
			TxtStatus.Text = counts;
			if (states.All(x => x == BatchState.Saved)) return true;
			todo = Enumerable.Range(0, plan.Length).Where(i => states[i] == BatchState.Failed && Matches(i)).ToArray();
			bool retry = !cancelled && todo.Length > 0;
			var dialog = _batchResults = new ContentDialog
			{
				Title = UiText.L("保存全部结果"),
				Content = new ScrollViewer { MaxHeight = 390, MaxWidth = 450, Content = VersionNote(_lastBatchReport) },
				PrimaryButtonText = retry ? UiText.L("仅重试失败项") : "",
				CloseButtonText = UiText.L("关闭"), DefaultButton = ContentDialogButton.Close
			};
			try
			{
				if (await DialogHost.ShowAsync(dialog, RootGrid) != ContentDialogResult.Primary || !retry) return false;
			}
			finally { _batchResults = null; }
		}
	}
}
