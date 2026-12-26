using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.UndoRedo;

namespace PdfViewer.WinUI.Sessions;

public sealed class TabSession
{
	private AnnotationSaveState _savedAnnotations = AnnotationSaveState.Empty;
	private WeakReference<PdfDocument>? _annotationSource;
	private int _annotationSourceVersion;
	private long _annotationPreviewRevision;

	public TabSession()
	{
		Undo.StateChanged += (_, _) => Interlocked.Increment(ref _annotationPreviewRevision);
	}

	private PdfDocument? _doc;
	internal event EventHandler? DocumentReplaced;
	public PdfDocument? Doc
	{
		get => _doc;
		set
		{
			if (ReferenceEquals(value, _doc)) return;
			_doc = value;
			DocumentReplaced?.Invoke(this, EventArgs.Empty);
		}
	}

	public string? FilePath { get; set; }

	// Independent of the mutable working document and its undo/redo snapshots.
	internal Dialogs.AssemblyMergeDestination.Approval? DiskVersion { get; set; }

	internal bool SaveNeedsReview { get; set; }

	// A replacement document can lose the original security handler. Keep the
	// source's recovery restriction for the lifetime of this open session.
	internal bool DisallowLocalSnapshots { get; set; }

	public bool RequiresSaveAs => Doc is { IsDisposed: false } && string.IsNullOrEmpty(FilePath);

	public bool HasUnsavedChanges => RequiresSaveAs || HasUnsavedAnnotations;

	public string DisplayName
	{
		get
		{
			if (!string.IsNullOrEmpty(FilePath))
			{
				return Path.GetFileName(FilePath);
			}
			return UiText.L("未命名");
		}
	}

	public string TabTooltip
	{
		get
		{
			if (!string.IsNullOrEmpty(FilePath))
			{
				return FilePath + ((PageCount > 0) ? UiText.LF($"\n{PageCount} 页") : "");
			}
			return UiText.L("未命名");
		}
	}

	public int PageCount { get; set; }

	internal bool WaitingForFirstPage { get; set; }

	internal long OpeningThumbnailUntil { get; set; }

	public int CurrentPage { get; set; }

	public double Zoom { get; set; } = 1.0;

	public int Rotation { get; set; }

	public bool ContinuousReading { get; set; }

	public bool FacingPages { get; set; }

	public bool UseHandCursor { get; set; } = true;

	public Dictionary<int, List<AnnotSpec>> AnnotsByPage { get; private set; } = new();

	// Called only after the close decision, recovery flush and document disposal.
	// WinUI callbacks may outlive the tab. Detach the page map rather than mutating
	// lists that an already-issued reader or clipboard snapshot can still own.
	internal void ReleaseClosedAnnotationState()
	{
		if (Doc != null) throw new InvalidOperationException("The document is still attached.");
		AnnotsByPage = new();
		_savedAnnotations = AnnotationSaveState.Empty;
		_annotationSource = null;
		Undo.Clear();
	}

	internal AnnotationHistoryValues.Pool HistoryValues { get; } = new();

	public UndoRedoManager Undo { get; } = new UndoRedoManager();
	// Managed edits participate in undo history. Loads and page edits also change the
	// native document identity or content version checked by the preview.
	internal long AnnotationPreviewRevision => Interlocked.Read(ref _annotationPreviewRevision);

	public bool HasManagedAnnotationChanges => !_savedAnnotations.Matches(AnnotsByPage);

	public List<OutlineItem>? PendingBookmarks { get; set; }

	public string? BookmarkLoadError { get; set; }

	public int BookmarkReadOperations { get; set; }

	public string? SavedBookmarks { get; set; }

	public bool HasUnsavedAnnotations
	{
		get
		{
			if ((PendingBookmarks == null || !(JsonSerializer.Serialize(PendingBookmarks) != SavedBookmarks)) && !Undo.IsDirty)
			{
				return HasManagedAnnotationChanges;
			}
			return true;
		}
	}

	public Dictionary<int, (int Start, int Length)> TextSelections { get; } = new Dictionary<int, (int, int)>();

	public PdfTextSnapshot? TextSnap { get; set; }

	public double ScrollX { get; set; }

	public double ScrollY { get; set; }

	public bool HasViewState { get; set; }

	public double ViewCenterX { get; set; }

	public double ViewCenterY { get; set; }

	public double ViewportWidth { get; set; }

	public double ViewportHeight { get; set; }

	public bool AutoFit { get; set; } = true;

	public bool FitWholePage { get; set; } = true;

	public bool TextNoLayerHinted { get; set; }

	public void MarkAnnotationsSaved(Dictionary<int, List<AnnotSpec>>? persisted = null)
	{
		MarkAnnotationsSaved(AnnotationSaveState.Capture(persisted ?? AnnotsByPage));
	}

	internal void MarkAnnotationsSaved(AnnotationSaveState persisted)
	{
		_savedAnnotations = persisted;
		_annotationSource = Doc == null ? null : new(Doc);
		_annotationSourceVersion = Doc?.ContentVersion ?? 0;
		if (PendingBookmarks != null)
		{
			SavedBookmarks = JsonSerializer.Serialize(PendingBookmarks);
		}
		Undo.MarkSavePoint();
	}

	internal AnnotationSaveState? SavedAnnotationsFor(PdfDocument source) =>
		source.ContentVersion == _annotationSourceVersion &&
		_annotationSource?.TryGetTarget(out var known) == true && ReferenceEquals(source, known)
			? _savedAnnotations : null;

	internal (string? Annotations, string? Bookmarks, int Schema) CaptureRecoveryChanges()
	{
		string? annotations = null;
		int schema = 1;
		if (HasManagedAnnotationChanges)
			(annotations, schema) = _savedAnnotations.SerializeRecovery(AnnotsByPage
				.Where(p => p.Value.Count > 0).OrderBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value));
		string? bookmarks = PendingBookmarks == null ? null : JsonSerializer.Serialize(PendingBookmarks);
		return (annotations, bookmarks != SavedBookmarks ? bookmarks : null, schema);
	}
}
