using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using PdfViewer.Annotations;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	internal async Task RunRecoveryProbeAsync(string directory, string mode)
	{
		_recoveryStore = new DocumentRecoveryStore(Path.Combine(directory, "journal"));
		string source = Path.Combine(directory, "source.pdf");
		string resultPath = Path.Combine(directory, mode + ".result");
		string output = Path.Combine(directory, mode == "restore-delete" ? "deleted-recovered.pdf" : "recovered.pdf");
		const string title = "LYPDF Recovery Probe";
		const string parent = "LYPDF Recovery Parent";
		const string annotationId = "lypdf-recovery-spec";
		try
		{
			if (mode is "stage" or "stage-delete" or "stage-discard" or "stage-save" or "stage-save-as" or "stage-locked-save")
			{
				RecoveryCheck(await OpenPdfAsync(source), "Opening the fixture failed.");
				await RegionWaitAsync(() => _s.BookmarkReadOperations == 0 && PageImage.Source != null, "recovery fixture ready");
				TabSession session = _s;
				RecoveryCheck(_recoverable.TryGetValue(session, out RecoveryTracking? tracking), "Fixture is not eligible for recovery.");
				bool remove = mode == "stage-delete";
				if (!session.AnnotsByPage.TryGetValue(0, out List<AnnotSpec>? list))
				{
					list = new List<AnnotSpec>();
					session.AnnotsByPage[0] = list;
				}
				var annotation = new AnnotSpec
				{
					Id = annotationId,
					Type = "rect",
					Pts = new List<PdfPoint> { new PdfPoint(100, 100), new PdfPoint(145, 138) }
				};
				if (remove) RecoveryCheck(list.RemoveAll(item => item.Id == annotationId) == 1, "Fixture annotation to delete is absent.");
				else list.Add(annotation);
				session.Undo.Push(new LambdaCommand("Recovery probe annotation", _ => { }, _ => { }));
				RecoveryCheck(ApplyBookmarkEdit(() =>
				{
					if (remove) return _bookmarks.RemoveAll(item => item.Title == parent) == 1;
					var node = new OutlineItem { Title = parent, Page = 0 };
					node.Children.Add(new OutlineItem { Title = title, Page = 0 });
					_bookmarks.Add(BmItem.FromOutline(node));
					return true;
				}, "Recovery probe bookmark"), "Bookmark editing failed.");
				await RegionWaitAsync(() => File.Exists(Path.Combine(directory, "journal", tracking!.Id.ToString("N") + ".lyrecover")), "recovery checkpoint committed");
				if (mode == "stage-discard")
				{
					await CloseSessionAsync(session, activateAfter: false, force: true);
					RecoveryCheck(!Directory.EnumerateFiles(Path.Combine(directory, "journal"), "*.lyrecover").Any(), "Discard left a checkpoint.");
				}
				else if (mode == "stage-save")
				{
					RecoveryCheck(await SaveCurrentPdfAttemptAsync(session, session.Doc!, source, error => throw error), "Normal save failed.");
					RecoveryCheck(!Directory.EnumerateFiles(Path.Combine(directory, "journal"), "*.lyrecover").Any(), "Successful save left a checkpoint.");
				}
				else if (mode == "stage-save-as")
				{
					byte[] original = File.ReadAllBytes(source);
					string selectedPath = Path.Combine(directory, "另存副本.pdf");
					RecoveryCheck(await SaveCurrentPdfAttemptAsync(session, session.Doc!, selectedPath, error => throw error), "Save as failed.");
					RecoveryCheck(session.FilePath == selectedPath && original.AsSpan().SequenceEqual(File.ReadAllBytes(source)), "Save as changed the original or kept the original tab path.");
					RecoveryCheck(!Directory.EnumerateFiles(Path.Combine(directory, "journal"), "*.lyrecover").Any(), "Save as left a checkpoint.");
					using var gate = await PdfiumGate.EnterAsync();
					using var reopened = new PdfDocument(selectedPath);
					RecoveryCheck(reopened.PageCount == session.Doc!.PageCount &&
						AnnotPdfReader.Read(reopened).Values.SelectMany(page => page).Any(item => item.Id == annotationId) &&
						reopened.GetBookmarksTree().Any(item => item.Title == parent && item.Children.Any(child => child.Title == title)),
						"Save as could not reopen the written pages, annotation and bookmark.");
				}
				else if (mode == "stage-locked-save")
				{
					Exception? failure = null;
					RecoveryCheck(!await SaveCurrentPdfAttemptAsync(session, session.Doc!, source, error => failure = error) && (failure is IOException or UnauthorizedAccessException),
						"Saving a file held by another process should fail.");
					RecoveryCheck(Directory.EnumerateFiles(Path.Combine(directory, "journal"), "*.lyrecover").Any(),
						"Failed save discarded the checkpoint.");
				}
				File.WriteAllText(resultPath, "PASS");
				if (mode is "stage" or "stage-delete" or "stage-locked-save") return; // Parent force-terminates this actual editor process.
			}
			else
			{
				DocumentCheckpoint checkpoint = (await Task.Run(_recoveryStore.FindAvailable)).Single();
				if (mode == "offer")
				{
					Task opened = ShowDocumentRecoveryAsync();
					await RegionWaitAsync(() => _activeRecoveryDialog?.IsLoaded == true && DialogHost.IsOpen, "recovery choice is shown");
					_activeRecoveryDialog!.Hide();
					await opened;
					RecoveryCheck(_recoveryStore.FindAvailable().Length == 1, "Dismissing the recovery dialog deleted the record.");
				}
				else if (mode == "dismiss-startup")
				{
					Task opened = ShowDocumentRecoveryAsync();
					await RegionWaitAsync(() => _activeRecoveryDialog?.IsLoaded == true, "startup reminder is shown");
					await RegionWaitAsync(() => Visuals(_activeRecoveryDialog!).OfType<Button>().Any(button => button.Name == "SecondaryButton" && button.IsLoaded),
						"dismiss startup reminder command is displayed");
					var dismiss = Visuals(_activeRecoveryDialog!).OfType<Button>().Single(button => button.Name == "SecondaryButton");
					((IInvokeProvider)new ButtonAutomationPeer(dismiss).GetPattern(PatternInterface.Invoke)).Invoke();
					await opened;
					RecoveryCheck(_recoveryStore.FindAvailable(false).Length == 0, "Dismissed record still appears at startup.");
					RecoveryCheck(_recoveryStore.FindAvailable().Single() == (checkpoint with { StartupReminderDismissed = true }),
						"Dismissing an automatic reminder altered recovered edits.");
				}
				else if (mode == "offer-dismissed")
				{
					await ShowDocumentRecoveryAsync();
					RecoveryCheck(_activeRecoveryDialog == null && _recoveryStore.FindAvailable(false).Length == 0,
						"Restart automatically reopened the dismissed reminder.");
					Task manual = ShowDocumentRecoveryAsync(userRequested: true);
					await RegionWaitAsync(() => _activeRecoveryDialog?.IsLoaded == true, "dismissed record remains recoverable from Help");
					_activeRecoveryDialog!.Hide();
					await manual;
					RecoveryCheck(_recoveryStore.FindAvailable().Single() == checkpoint, "Manual dialog altered the stored record.");
				}
				else if (mode == "offer-save")
				{
					await ShowDocumentRecoveryAsync(userRequested: true);
					string selectedCopy = Path.Combine(directory, "reviewed.recovery.pdf");
					RecoveryCheck(File.Exists(selectedCopy) && _recoveryStore.FindAvailable().Length == 0,
						"The interactive recovery did not commit the selected copy.");
					using var gate = await PdfiumGate.EnterAsync();
					using var restored = new PdfDocument(selectedCopy);
					RecoveryCheck(AnnotPdfReader.Read(restored).Values.SelectMany(page => page).Any(item => item.Id == annotationId) &&
						restored.GetBookmarksTree().Any(item => item.Title == parent && item.Children.Any(child => child.Title == title)),
						"The interactively recovered PDF lost an edit.");
				}
				else if (mode == "conflict")
				{
					try
					{
						await SaveRecoveredCopyAsync(checkpoint, output);
						throw new InvalidOperationException("Recovery accepted a changed original.");
					}
					catch (RecoverySourceChangedException) { }
					RecoveryCheck(!File.Exists(output) && _recoveryStore.FindAvailable().Length == 1, "Conflict did not retain the checkpoint.");
				}
				else
				{
					await RejectTarget(checkpoint.Source, RecoveryTargetProblem.SourceFile);
					string occupied = Path.Combine(directory, "occupied.pdf");
					byte[] originalOccupied = File.ReadAllBytes(occupied);
					await RejectTarget(occupied, RecoveryTargetProblem.Occupied);
					await RejectTarget(Path.Combine(directory, "missing", "recovered.pdf"), RecoveryTargetProblem.Unwritable);
					await RejectTarget(Path.Combine(directory, "invalid?.pdf"), RecoveryTargetProblem.InvalidName);
					RecoveryCheck(File.ReadAllBytes(occupied).SequenceEqual(originalOccupied), "Existing target changed.");
					RecoveryCheck(DocumentRecoveryStore.SuggestPdfName(checkpoint.Source, directory, "") == "source (2).pdf",
						"The suggested copy name did not avoid an existing target.");
					string saved = await SaveRecoveredCopyAsync(checkpoint, Path.ChangeExtension(output, null));
					RecoveryCheck(string.Equals(saved, output, StringComparison.OrdinalIgnoreCase),
						"A filename without an extension did not produce a PDF.");
					RecoveryCheck(_recoveryStore.FindAvailable().Length == 0, "Completed recovery left a pending record.");
					using var gate = await PdfiumGate.EnterAsync();
					using var sourceDoc = new PdfDocument(source);
					using var restored = new PdfDocument(output);
					RecoveryCheck(restored.PageCount == sourceDoc.PageCount, "Page count changed.");
					bool hasAnnot = AnnotPdfReader.Read(restored).Values.SelectMany(page => page).Any(item => item.Id == annotationId);
					bool hasTree = restored.GetBookmarksTree().Any(item => item.Title == parent && item.Children.Any(child => child.Title == title && child.Page == 0));
					bool verifyDeletion = mode == "restore-delete";
					RecoveryCheck(hasAnnot != verifyDeletion && hasTree != verifyDeletion, "Annotation or nested bookmark did not round-trip.");
					async Task RejectTarget(string target, RecoveryTargetProblem expected)
					{
						try
						{
							await SaveRecoveredCopyAsync(checkpoint, target);
							throw new InvalidOperationException("An invalid recovery target was accepted.");
						}
						catch (RecoveryTargetException error) when (error.Problem == expected) { }
						RecoveryCheck(_recoveryStore.FindAvailable().Length == 1, "Rejected output removed the checkpoint.");
					}
				}
				File.WriteAllText(resultPath, "PASS");
			}
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(resultPath, error.ToString());
			Environment.Exit(1);
		}
	}

	private static void RecoveryCheck(bool condition, string failure)
	{
		if (!condition) throw new InvalidOperationException(failure);
	}
}
