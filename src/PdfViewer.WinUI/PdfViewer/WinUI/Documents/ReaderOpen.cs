// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PdfViewer.Annotations;
using PdfViewer.Drawings;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

internal sealed record ReaderOpen(PdfDocument Document, bool UseHandCursor,
	Dictionary<int, List<AnnotSpec>> Annotations, AnnotationSaveState Saved,
	AssemblyMergeDestination.Approval? DiskVersion)
{
	// Caller owns the PDFium gate. Keep the identity, digest and save baseline
	// tied to the same input even when preparation starts before the shell.
	internal static ReaderOpen Read(string? path, Func<PdfDocument> load, SafeFileHandle? held = null)
	{
		using var lease = path == null || held != null ? null :
			File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		var document = load();
		try
		{
			AssemblyMergeDestination.Approval? diskVersion = path == null ? null :
				new(path, AssemblyMergeDestination.ExistingIdentity(path), document.GetOriginalSha256(),
					RandomAccess.GetLength(held ?? lease!));
			try { document.PreparePhysicalGeometry(); }
			catch (Exception error) when (error is IOException or NotSupportedException or OverflowException or ArgumentException)
			{
				Logger.Info("[PAGE] Paper metadata unavailable: " + error.Message);
			}
			bool handCursor = document.PageCount > 1 && !DrawingPdfClassifier.IsDrawing(document);
			var annotations = AnnotPdfReader.Read(document);
			return new(document, handCursor, annotations, AnnotationSaveState.Capture(annotations), diskVersion);
		}
		catch
		{
			document.Dispose();
			throw;
		}
	}
}

// One admitted startup file only. The task retains no result after handoff.
// No window, document list or preferences are accessed from this worker.
internal sealed class StartupPdfRead : IAsyncDisposable
{
	private SafeFileHandle? _lease;
	private ReaderOpen? _result;
	internal Task Ready { get; }

	internal StartupPdfRead(string file)
	{
		Ready = Task.Run(() =>
		{
			string path = Path.GetFullPath(file);
			using var gate = PdfiumGate.Enter();
			_lease = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			_result = ReaderOpen.Read(path, () => PdfDocument.OpenReaderFile(path), _lease);
			try { _result.Document.PrepareFirstReaderPage(); }
			catch (Exception error) when (error is IOException or NotSupportedException or InvalidOperationException or EntryPointNotFoundException)
			{
				Logger.Info("[PAGE] First page preparation unavailable: " + error.Message);
			}
		});
	}

	// Await Ready before entering the gate. Never wait for the worker from inside it.
	internal ReaderOpen? Take(string? path)
	{
		if (path == null || _result?.DiskVersion?.Path != path) return null;
		_lease?.Dispose();
		_lease = null;
		var result = _result;
		_result = null;
		return result;
	}

	public async ValueTask DisposeAsync()
	{
		try { await Ready.ConfigureAwait(false); }
		catch { /* The open command reports failures. A skipped file has no view to update. */ }
		_lease?.Dispose();
		_lease = null;
		if (_result != null)
		{
			using var gate = await PdfiumGate.EnterAsync().ConfigureAwait(false);
			_result.Document.Dispose();
			_result = null;
		}
	}
}
