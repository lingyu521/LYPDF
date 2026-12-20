// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using PdfViewer.Annotations;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunEditPressureAsync(string folder)
	{
		string report = Path.Combine(folder,"edit-pressure.json");
		var samples = new List<object>();
		var sessions = new List<WeakReference<TabSession>>();
		int switches=0, edits=0, undos=0, redos=0, saved=0, closed=0;
		int imageCopies=0, imageReadbacks=0, cancelledCloses=0;
		bool large = Environment.GetEnvironmentVariable("LYPDF_LARGE_EDIT_IMAGES") == "1";
		int rasterWidth = large ? 2048 : 512, rasterHeight = large ? 2048 : 256;
		int historySteps = 0;
		using var process = Process.GetCurrentProcess();
		void Sample(int round)
		{
			process.Refresh();
			var sample = new { round, bytes=process.PrivateMemorySize64, managed=GC.GetTotalMemory(false),
				handles=process.HandleCount, tabs=_book.Count, tiles=_tileCache.Count, alive=sessions.Count(s=>s.TryGetTarget(out _)) };
			samples.Add(sample);
			File.AppendAllText(Path.Combine(folder,"edit-samples.jsonl"),JsonSerializer.Serialize(sample)+Environment.NewLine);
		}
		try
		{
			int rounds = int.Parse(Environment.GetEnvironmentVariable("LYPDF_EDIT_ROUNDS")!);
			RegionCheck(rounds is >= 3 and <= 30,"bounded rounds");
			for (int round=0; round<rounds; round++)
			{
				await Exercise(round);
				await Task.Delay(1600);
				Sample(round);
			}
			await ShutdownDocumentsAsync().WaitAsync(TimeSpan.FromSeconds(30));
			GC.Collect();
			GC.WaitForPendingFinalizers();
			GC.Collect();
			Sample(rounds);
			RegionCheck(_gate.CurrentCount==1 && _tilesInFlight==0 && _tileRasterReservations.Count==0 &&
				!_pendingRender && _pageRenderTask.IsCompleted && _sharpRenderTask.IsCompleted,"no outstanding render work");
			RegionCheck(!large || historySteps == 64, "complete deep undo and redo sequence");
			File.WriteAllText(report,JsonSerializer.Serialize(new { Passed=true, switches, edits, undos, redos, saved,
				rasterWidth, rasterHeight, historySteps, peakWorkingSet=process.PeakWorkingSet64,
				closed, rounds, imageCopies, imageReadbacks, cancelledCloses, samples, retainedSessions=sessions.Count(s=>s.TryGetTarget(out _)) }));
			Environment.Exit(0);
		}
		catch(Exception e)
		{
			File.WriteAllText(report,JsonSerializer.Serialize(new { Passed=false, Error=e.ToString(), switches, edits,
				undos, redos, saved, closed, imageCopies, imageReadbacks, samples, status=TxtStatus.Text }));
			Environment.Exit(1);
		}

		async Task Exercise(int round)
		{
			string id = Guid.NewGuid().ToString("N");
			var state = new List<(TabSession Session, AnnotSpec Mark, string File, bool Initial)>();
			// Exercise the production clipboard format and insertion command without
			// replacing the user's Windows clipboard during a background pressure run.
			string payload = "";
			AnnotationPageFrame? sourceFrame = null;
			var images = new Dictionary<TabSession,string>();
			byte[] pixels = MakeTestBgra(rasterWidth, rasterHeight);
			if (large)
			{
				for (int i=0; i<pixels.Length; i+=4)
				{
					pixels[i]=(byte)((i/4)%rasterWidth);
					pixels[i+1]=(byte)(i/4/rasterWidth);
				}
			}
			pixels[0] = (byte)round;
			for (int index=0; index<3; index++)
			{
				string file=Path.Combine(folder,$"edit-{round}-{index}.pdf");
				if (round>0) File.Copy(Path.Combine(folder,$"seed-{index}.pdf"),file);
				RegionCheck(await OpenPdfAsync(file),"load pressure document");
				switches++;
				GoToFitPage(0);
				bool initial = index==1;
				var mark = new AnnotSpec { Id=id, Type="rect", FillColor=0xffcc7744,
					Pts=[new(80,120),new(145+index,168)], IsFillHighlight=initial };
				CommitSpec(mark);
				state.Add((_s,mark,file,initial));
				sessions.Add(new(_s));
				var frame = await ReadAnnotationClipboardFrameAsync(_doc!, _page, _doc!.ContentVersion)
					?? throw new InvalidOperationException("Missing destination frame");
				if (index == 0)
				{
					var image = new AnnotSpec { Type="stamp", IsImageAnnotation=true, ImageOutline=true,
						Pts=[new(150,210),new(278,274)], StampBox=new(150,210,128,64),
						RasterBgra=pixels, RasterW=rasterWidth, RasterH=rasterHeight };
					CommitSpec(image);
					images.Add(_s,image.Id);
					sourceFrame = frame;
					payload = AnnotationClipboard.Encode([image], frame);
				}
				else
				{
					// Original position preserves the offset from the lower-right corner.
					// For different paper sizes, exercise pointer placement on the target.
					var copies = AnnotationClipboard.PlaceCopies(payload, frame, sourceFrame == frame,
						new PdfPoint(150,210), 0, DateTime.Now, out bool outside);
					var copy = copies.Single();
					RegionCheck(!outside && copy.IsImageAnnotation && !images.ContainsValue(copy.Id) &&
						copy.RasterBgra != pixels && copy.RasterBgra!.SequenceEqual(pixels), "independent image payload");
					int depth = _undo.UndoCount;
					CommitPastedAnnotations(_s, _page, copies);
					RegionCheck(_undo.UndoCount == depth+1 && AnnotsHere.Any(a=>a.Id==copy.Id), "paste one image");
					await _undo.UndoAsync();
					RegionCheck(AnnotsHere.All(a=>a.Id!=copy.Id) && state[0].Session.AnnotsByPage[0]
						.Any(a=>a.Id==images[state[0].Session]), "undo leaves the source image intact");
					await _undo.RedoAsync();
					RegionCheck(AnnotsHere.Single(a=>a.Id==copy.Id).RasterBgra!.SequenceEqual(pixels), "redo restores the image");
					images.Add(_s,copy.Id);
					imageCopies++;
				}
			}
			RegionCheck(_book.Count==3 && state.Select(s=>s.Session.Undo).Distinct().Count()==3,"independent session histories");
			if (round==0)
			{
				var active = _book.Active;
				var depths = state.Select(row=>row.Session.Undo.UndoCount).ToArray();
				var closing = CloseAllAsync();
				await ClickDocumentProbeDialogAsync(() => _closeAllDocumentsDialog, "CloseButton");
				await closing;
				RegionCheck(_book.Count==3 && _book.Active==active &&
					depths.SequenceEqual(state.Select(row=>row.Session.Undo.UndoCount)) &&
					state.All(row=>row.Session.Doc is {IsDisposed:false} &&
						row.Session.AnnotsByPage[0].Single(a=>a.Id==images[row.Session]).RasterBgra!.SequenceEqual(pixels)),
					"cancel close all preserves each edited tab, image and history");
				cancelledCloses++;
				if (large)
				{
					var mark = state.Single(row => row.Session == active).Mark;
					bool initial = mark.IsFillHighlight;
					SelectAnnot(mark);
					int depth = _undo.UndoCount;
					RegionCheck(depth+64 <= _undo.MaxDepth, "history fits without changing user limits");
					for (int i=0; i<64; i++)
					{
						ApplyFillHighlight(!mark.IsFillHighlight);
						RegionCheck(_undo.UndoCount==depth+i+1, "independent undo entry");
					}
					for (int i=0; i<64; i++)
					{
						await _undo.UndoAsync();
						RegionCheck(mark.IsFillHighlight==(i%2==0 ? !initial : initial), "undo through past edits");
					}
					RegionCheck(_undo.UndoCount==depth && _undo.RedoCount==64, "undo exactly to initial state");
					for (int i=0; i<64; i++)
					{
						await _undo.RedoAsync();
						RegionCheck(mark.IsFillHighlight==(i%2==0 ? !initial : initial), "redo in order");
						historySteps++;
					}
					RegionCheck(_undo.UndoCount==depth+64 && _undo.RedoCount==0 &&
						AnnotsHere.Single(a=>a.Id==images[active]).RasterBgra!.SequenceEqual(pixels),
						"large image survives deep history");
					await RegionWaitAsync(()=>!_stylePresentationQueued,"settle deep history");
				}
			}
			foreach(int pass in Enumerable.Range(0,5))
			foreach(var entry in state)
			{
				await ActivateSessionAsync(entry.Session);
				switches++;
				var mark=entry.Mark;
				RegionCheck(_s==entry.Session && AnnotsHere.Contains(mark) && _page==0,"switch owns the right page");
				SelectAnnot(mark);
				int depth = _undo.UndoCount;
				bool was = mark.IsFillHighlight;
				var others=state.Where(s=>s.Session!=_s).Select(s=>s.Mark.IsFillHighlight).ToArray();
				ApplyFillHighlight(!was);
				edits++;
				RegionCheck(_undo.UndoCount==depth+1 && mark.IsFillHighlight!=was,"one edit");
				await _undo.UndoAsync();
				undos++;
				RegionCheck(mark.IsFillHighlight==was,"undo on correct page");
				await _undo.RedoAsync();
				redos++;
				RegionCheck(mark.IsFillHighlight!=was && others.SequenceEqual(state.Where(s=>s.Session!=_s)
					.Select(s=>s.Mark.IsFillHighlight)),"redo leaves other tabs intact");
				await RegionWaitAsync(()=>!_stylePresentationQueued,"settle edits");
			}
			foreach(var entry in state)
			{
				await ActivateSessionAsync(entry.Session);
				switches++;
				await RegionWaitAsync(()=>_s.BookmarkReadOperations==0,"settle before save");
				RegionCheck(await SaveCurrentPdfAsync() && !_s.HasUnsavedChanges,"save each edited tab");
				using (await PdfiumGate.EnterAsync())
				using (var pdf = new PdfDocument(entry.File))
				{
					var restored=AnnotPdfReader.Read(pdf)[0];
					var mark=restored.Single(a=>a.Id==id);
					RegionCheck(mark.IsFillHighlight!=entry.Initial && mark.Pts.SequenceEqual(entry.Mark.Pts),"independent saved annotation");
					var image=restored.Single(a=>a.Id==images[entry.Session]);
					RegionCheck(image.IsImageAnnotation && image.ImageOutline && image.RasterW==rasterWidth && image.RasterH==rasterHeight &&
						image.RasterBgra!.SequenceEqual(pixels), "image pixels and outline survive save and reopen");
					imageReadbacks++;
				}
				saved++;
			}
			var docs = state.Select(e=>e.Session.Doc!).ToArray();
			await CloseAllAsync().WaitAsync(TimeSpan.FromSeconds(45));
			await Task.WhenAll(_pageRenderTask,_sharpRenderTask).WaitAsync(TimeSpan.FromSeconds(30));
			RegionCheck(_book.Count==0 && docs.All(doc=>doc.IsDisposed) && _viewSession==null && _tileCache.Count==0,
				"closed tabs disposed");
			RegionCheck(state.All(row=>row.Session.AnnotsByPage.Count==0 && row.Session.Undo.UndoCount==0) &&
				_snapshotRasterCache.Count==0,"retired image sessions release all page maps and history");
			closed+=docs.Length;
		}
	}
}
