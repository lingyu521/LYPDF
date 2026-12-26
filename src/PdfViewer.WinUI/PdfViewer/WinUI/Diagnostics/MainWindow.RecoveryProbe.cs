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
			if (mode.StartsWith("full-", StringComparison.Ordinal))
			{
				RecoveryCheck(File.Exists(Path.Combine(directory, "version-test.fixture")), "Isolated recovery fixture required.");
				await ProbeFullDocumentAsync(directory, mode);
				File.WriteAllText(resultPath, "PASS");
				if (mode.StartsWith("full-stage-", StringComparison.Ordinal)) return;
				Environment.Exit(0);
				return;
			}
			if (mode is "stage-rapid" or "stage-save-cancel" or "stage-backup" or "stage-publish"
				or "stage-journal-blocked" or "stage-store-locked" or "stage-tabs" or "stage" or "stage-delete" or "stage-discard" or "stage-save" or "stage-save-as" or "stage-locked-save")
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
				if (mode is "stage-backup" or "stage-publish")
				{
					var step = mode == "stage-backup" ? AssemblyMergeDestination.RenameStep.Backup : AssemblyMergeDestination.RenameStep.Publish;
					_renameAcknowledgementProbe = current =>
					{
						if (step != current) return;
						RecoveryCheck(_recoveryStore.Saves.Inactive().Length == 0, "Live transaction was offered.");
						File.WriteAllText(resultPath, "PASS");
						// Hold both real file leases until the parent terminates only this process.
						System.Threading.Thread.Sleep(TimeSpan.FromSeconds(60));
						throw new IOException("Probe timeout", unchecked((int)0x80070040));
					};
					await SaveCurrentPdfAttemptAsync(session, session.Doc!, source);
					throw new InvalidOperationException("Expected the parent to terminate at the requested rename.");
				}
				if (mode == "stage-journal-blocked")
				{
					Directory.CreateDirectory(Path.Combine(directory, "journal"));
					using (File.Open(Path.Combine(directory, "journal", "Saves"), FileMode.CreateNew, FileAccess.Write))
					{
						var failed = await SaveCurrentPdfAttemptAsync(session, session.Doc!, source);
						RecoveryCheck(failed.Error is AssemblyMergeDestination.JournalWriteException && session.HasUnsavedChanges,
							"Missing local receipt did not stop publication.");
					}
					File.WriteAllText(resultPath, "PASS");
					return;
				}
				if (mode == "stage-store-locked")
				{
					await FlushCheckpointAsync(session);
					string path = Path.Combine(directory, "journal", tracking!.Id.ToString("N") + ".lyrecover");
					byte[] previous = File.ReadAllBytes(path);
					using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
					{
						list.Add(new AnnotSpec { Id = "unsaved-second", Type = "line", Pts = [new(52,44), new(84,112)] });
						session.Undo.Push(new LambdaCommand("Second edit", _ => { }, _ => { }));
						await FlushCheckpointAsync(session);
						RecoveryCheck(tracking.Failed && TxtStatus.Text.Contains(PdfViewer.Localization.UiText.L("无法更新本地恢复记录。请手动保存 PDF。"))
							&& File.ReadAllBytes(path).SequenceEqual(previous), "Failed checkpoint lost last good record or warning.");
						File.WriteAllText(resultPath, "PASS");
						return;
					}
				}
				if (mode == "stage-tabs")
				{
					string second = Path.Combine(directory, "occupied.pdf");
					RecoveryCheck(await OpenPdfAsync(second), "Second tab failed.");
					await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "second tab ready");
					CommitSpec(new AnnotSpec { Type = "rect", Pts = [new(40, 70), new(91, 94)] });
					await FlushCheckpointAsync(session);
					string path = Path.Combine(directory, "journal", tracking!.Id.ToString("N") + ".lyrecover");
					list.Add(new AnnotSpec { Id = "inactive-latest", Type = "rect", Pts = [new(151, 70), new(187, 102)] });
					session.Undo.Push(new LambdaCommand("Inactive edit", _ => { }, _ => { }));
					ScheduleDocumentCheckpoint(session, tracking);
					_pageCommandProgressProbe = step => { if (step == "saveValidated") System.Threading.Thread.Sleep(900); };
					RecoveryCheck((await SaveCurrentPdfAttemptAsync(_s, _s.Doc!, second)).Completed, "Second tab save failed.");
					await RegionWaitAsync(() => File.Exists(path) && File.ReadAllText(path).Contains("inactive-latest"), "inactive tab resumed");
					RecoveryCheck(Directory.GetFiles(Path.Combine(directory, "journal"), "*.lyrecover").Length == 1, "Stale tab wrote after save.");
					File.WriteAllText(resultPath, "PASS");
					return;
				}
				if (mode == "stage-save-cancel")
				{
					RecoveryCheck(!await SaveCurrentPdfAsync(() => null, saveAs: true), "Cancelled picker was accepted.");
					RecoveryCheck(File.Exists(Path.Combine(directory, "journal", tracking!.Id.ToString("N") + ".lyrecover")), "Cancelled save lost edits.");
					File.WriteAllText(resultPath, "PASS");
					return;
				}
				if (mode == "stage-rapid")
				{
					bool delayed = false;
					_pageCommandProgressProbe = step =>
					{
						if (step == "saveValidated")
						{
							System.Threading.Thread.Sleep(900);
							delayed = true;
						}
					};
					using var locked = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read);
					var failed = await SaveCurrentPdfAttemptAsync(session, session.Doc!, source);
					RecoveryCheck(delayed && failed.State == SaveState.Failed, "Expected the delayed, locked save to fail.");
					RecoveryCheck(File.Exists(Path.Combine(directory, "journal", tracking!.Id.ToString("N") + ".lyrecover")),
						"Immediate save lost the latest edit after the 400 ms checkpoint interval.");
					File.WriteAllText(resultPath, "PASS");
					return;
				}
				await RegionWaitAsync(() => File.Exists(Path.Combine(directory, "journal", tracking!.Id.ToString("N") + ".lyrecover")), "recovery checkpoint committed");
				if (mode == "stage-discard")
				{
					await CloseSessionAsync(session, activateAfter: false, force: true);
					RecoveryCheck(!Directory.EnumerateFiles(Path.Combine(directory, "journal"), "*.lyrecover").Any(), "Discard left a checkpoint.");
				}
				else if (mode == "stage-save")
				{
					RecoveryCheck((await SaveCurrentPdfAttemptAsync(session, session.Doc!, source)).State == SaveState.Published, "Normal save failed.");
					RecoveryCheck(!Directory.EnumerateFiles(Path.Combine(directory, "journal"), "*.lyrecover").Any(), "Successful save left a checkpoint.");
				}
				else if (mode == "stage-save-as")
				{
					byte[] original = File.ReadAllBytes(source);
					string selectedPath = Path.Combine(directory, "另存副本.pdf");
					RecoveryCheck(await SaveCurrentPdfAsync(() => selectedPath, saveAs: true), "Save as failed.");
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
					var result = await SaveCurrentPdfAttemptAsync(session, session.Doc!, source);
					RecoveryCheck(result.OfferRecovery && !result.DiskPublished && result.Error is IOException or UnauthorizedAccessException,
						"Saving a file held by another process should fail.");
					RecoveryCheck(Directory.EnumerateFiles(Path.Combine(directory, "journal"), "*.lyrecover").Any(),
						"Failed save discarded the checkpoint.");
				}
				File.WriteAllText(resultPath, "PASS");
				if (mode is "stage" or "stage-delete" or "stage-locked-save") return; // Parent force-terminates this actual editor process.
			}
			else if (mode == "review-fallback")
			{
				Task opening = ShowDocumentRecoveryAsync();
				await RegionWaitAsync(() => _activeRecoveryDialog is { IsLoaded: true, IsSecondaryButtonEnabled: true }, "fallback review");
				var reviewDialog = _activeRecoveryDialog!;
				reviewDialog.Hide();
				await RegionWaitAsync(() => _activeRecoveryDialog is { IsLoaded: true } prompt && prompt != reviewDialog, "fallback edit checkpoint");
				_activeRecoveryDialog!.Hide();
				await opening;
				RecoveryCheck(_recoveryStore.FindAvailable().Length == 1, "Backup fallback removed pending edits.");
				File.WriteAllText(resultPath, "PASS");
			}
			else if (mode is "review-backup" or "review-publish" or "review-conflict" or "review-offline")
			{
				var journal = _recoveryStore.Saves;
				var entry = (await Task.Run(journal.Inactive)).Single();
				var review = await Task.Run(() => AssemblyMergeDestination.Review(journal, entry));
				var expected = mode switch
				{
					"review-publish" => AssemblyMergeDestination.Outcome.Published,
					"review-conflict" => AssemblyMergeDestination.Outcome.Conflict,
					"review-offline" => AssemblyMergeDestination.Outcome.Unconfirmed,
					_ => AssemblyMergeDestination.Outcome.NotPublished
				};
				RecoveryCheck(review.Result == expected, "Wrong result " + review.Result);
				Task opening = ShowDocumentRecoveryAsync();
				await RegionWaitAsync(() => _activeRecoveryDialog is { IsLoaded: true, IsSecondaryButtonEnabled: true }, "save review on restart");
				RecoveryCheck(TypographyVisuals(_activeRecoveryDialog!).OfType<TextBlock>().Any(t => t.Text == ReviewHeading(expected)), "Wrong review status.");
				RecoveryCheck(_activeRecoveryDialog!.IsPrimaryButtonEnabled == (mode != "review-offline"), "Unsafe save-as state.");
				if (mode == "review-offline" && File.Exists(Path.Combine(directory, "version-test.fixture")))
				{
					var reviewDialog = _activeRecoveryDialog;
					_reviewCopyPicker = () => Path.Combine(directory, "prior.pdf");
					await ClickDocumentProbeDialogAsync(() => _activeRecoveryDialog, "SecondaryButton");
					await RegionWaitAsync(() => _activeRecoveryDialog is { IsLoaded: true } confirm && confirm != reviewDialog, "pending history");
					await ClickDocumentProbeDialogAsync(() => _activeRecoveryDialog, "SecondaryButton");
				}
				else _activeRecoveryDialog.Hide();
				await opening;
				RecoveryCheck(journal.IsAvailable(entry), "Closing the dialog lost the record.");
				if (mode != "review-offline")
				{
					_reviewCopyPicker = () => output;
					Task manual = ShowDocumentRecoveryAsync(userRequested: true);
					await RegionWaitAsync(() => _activeRecoveryDialog is { IsLoaded: true, IsPrimaryButtonEnabled: true }, "save review from Help");
					await ClickDocumentProbeDialogAsync(() => _activeRecoveryDialog, "PrimaryButton");
					await manual;
					RecoveryCheck(File.Exists(output) && journal.IsAvailable(entry), "Verified save-as failed.");
					if (mode == "review-publish")
					{
						Task finish = ShowDocumentRecoveryAsync(userRequested: true);
						await RegionWaitAsync(() => _activeRecoveryDialog is { IsLoaded: true, IsSecondaryButtonEnabled: true }, "finish review");
						var first = _activeRecoveryDialog;
						await ClickDocumentProbeDialogAsync(() => _activeRecoveryDialog, "SecondaryButton");
						await RegionWaitAsync(() => _activeRecoveryDialog is { IsLoaded: true } confirm && confirm != first, "confirm review");
						await ClickDocumentProbeDialogAsync(() => _activeRecoveryDialog, "PrimaryButton");
						await finish;
						RecoveryCheck(journal.Inactive().Length == 0 && _recoveryStore.FindAvailable(false).Length == 0,
							"Completed review left an automatic reminder.");
						await ShowDocumentRecoveryAsync();
					}
					using var gate = await PdfiumGate.EnterAsync();
					using var pdf = new PdfDocument(output);
					RecoveryCheck(AnnotPdfReader.Read(pdf).Values.SelectMany(p => p).Any(a => a.Id == annotationId)
						&& pdf.GetBookmarksTree().Any(t => t.Title == parent && t.Children.Any(child => child.Title == title)), "Reviewed copy lost edits.");
				}
				File.WriteAllText(resultPath, "PASS");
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
