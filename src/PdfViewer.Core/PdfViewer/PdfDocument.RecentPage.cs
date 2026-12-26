// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;

namespace PdfViewer;

public sealed partial class PdfDocument
{
	// All entry points run under PdfiumGate. The global slot identifies the owner,
	// never a borrowed render, text, thumbnail or metadata handle.
	private static readonly WeakReference<PdfDocument> RecentOwner = new(null!);
	private const long RecentBudget = 128L << 20;
	private nint _recentPage;
	private int _previousStep;
	private long _lastSwitch;
	public int RecentPageIndex { get; private set; } = -1;
	public int RecentPageHits { get; private set; }
	public long RecentPageEstimatedBytes { get; private set; }

	private bool CanKeepRecentPage => CanReuseOriginalForReading && !_disableLineWeights &&
		_thinDisplayDocument == null && _readerDisplay == null && _formEnvironment == 0;

	[StructLayout(LayoutKind.Sequential)]
	private struct MemoryStatus
	{
		public uint Size, Load;
		public ulong Physical, FreePhysical, Commit, FreeCommit, Virtual, FreeVirtual, Extended;
	}

	[DllImport("kernel32.dll")]
	private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

	internal static bool HasRecentPageHeadroom(uint load, ulong physical, ulong commit) =>
		load < 85 && physical >= 1024UL * 1024 * 1024 && commit >= 1024UL * 1024 * 1024;

	private static bool HasHeadroom()
	{
		var status = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
		return OperatingSystem.IsWindows() && GlobalMemoryStatusEx(ref status) &&
			HasRecentPageHeadroom(status.Load, status.FreePhysical, status.FreeCommit);
	}

	// Bound inspection cost as well as estimated bytes. Reject anything with
	// unknown resource cost (images, fonts, forms, marks, clips and annotations).
	private long EstimateHeldPage()
	{
		if (PdfiumNative.FPDFPage_GetAnnotCount(_heldPage) != 0) return 0;
		try
		{
			ulong cost = PdfiumNative.FPDF_LYEstimatePageBytes(_heldPage);
			return cost <= RecentBudget ? (long)cost : 0;
		}
		catch (EntryPointNotFoundException) { return EstimateLegacyPage(); }
	}

	private long EstimateLegacyPage()
	{
		long bytes = 8L << 20;
		int count = PdfiumNative.FPDFPage_CountObjects(_heldPage);
		if (count <= 0 || count > (RecentBudget - bytes) / 8192 ||
			PdfiumNative.FPDFPage_GetAnnotCount(_heldPage) != 0) return 0;
		for (int i = 0; i < count; i++)
		{
			nint obj = PdfiumNative.FPDFPage_GetObject(_heldPage, i);
			if (obj == 0 || PdfiumNative.FPDFPageObj_GetType(obj) != 2 ||
				PdfiumNative.FPDFPageObj_CountMarks(obj) != 0 ||
				PdfiumNative.FPDFPageObj_GetDashCount(obj) != 0) return 0;
			nint clip = PdfiumNative.FPDFPageObj_GetClipPath(obj);
			// This runtime returns a non-null wrapper and -1 for an absent clip.
			if (clip == 0 || PdfiumNative.FPDFClipPath_CountPaths(clip) != -1) return 0;
			int segments = PdfiumNative.FPDFPath_CountSegments(obj);
			if (segments <= 0) return 0;
			bytes += 8192 + 256L * segments;
			if (bytes > RecentBudget) return 0;
		}
		return bytes;
	}

	// UI handoff must not depend on the lifetime of a PDFium page. Dense
	// annotation masking can use an entirely different display document.
	// Never invoke a UI method or enter PdfiumGate while holding this lock.
	private static readonly object HistoryLock = new();
	private (object Key, object Bitmap)? _recentBase;
	private int _lastDisplayStep;
	private long _lastDisplayTime;
	public int RecentBaseHits { get; private set; }

	// Publish only the previous, already displayed, complete bitmap. No pixel
	// copy and no reference to a borrowed page. Native history takes priority.
	public void OfferPreviousBase(int page, int next, object key, object bitmap, long bytes)
	{
		lock (HistoryLock)
		{
			if (page == next || !CanReuseOriginalForReading || _disableLineWeights || _formEnvironment != 0) return;
			int step = next - page;
			long now = Environment.TickCount64;
			bool scanning = Math.Abs(step) == 1 && step == _lastDisplayStep && now - _lastDisplayTime < 1500;
			_lastDisplayStep = step;
			_lastDisplayTime = now;
			if (RecentOwner.TryGetTarget(out var owner))
			{
				if (owner._recentPage != 0) return;
				owner.TakeRecentPage();
			}
			if (scanning || bytes <= 0 || bytes > RecentBudget || !HasHeadroom()) return;
			_recentBase = (key, bitmap);
			RecentPageIndex = page;
			RecentPageEstimatedBytes = bytes;
			RecentOwner.SetTarget(this);
		}
	}

	public object? TryReuseReaderBase(int page, object key)
	{
		lock (HistoryLock)
		{
			if (_recentBase is not { } entry) return null;
			if (!CanReuseOriginalForReading || _disableLineWeights || !HasHeadroom())
			{
				TakeRecentPage();
				return null;
			}
			if (page != RecentPageIndex) return null;
			TakeRecentPage();
			if (!entry.Key.Equals(key)) return null;
			RecentBaseHits++;
			return entry.Bitmap;
		}
	}

	private nint TakeRecentPage()
	{
		nint page = _recentPage;
		if (page != 0 || _recentBase != null)
		{
			RecentOwner.SetTarget(null!);
			_recentBase = null;
			_recentPage = 0;
			RecentPageIndex = -1;
			RecentPageEstimatedBytes = 0;
		}
		return page;
	}

	private void ForgetRecentPage(bool navigation = false)
	{
		lock (HistoryLock)
		{
			_previousStep = 0;
			if (navigation && _recentBase != null) return;
			if (!navigation) _lastDisplayStep = 0;
			ReleasePage(TakeRecentPage());
		}
	}

	private bool SwitchReaderPage(int index)
	{
		ReleaseTextLayerCache();
		long now = Environment.TickCount64;
		int step = index - _heldIndex;
		bool scanning = Math.Abs(step) == 1 && step == _previousStep && now - _lastSwitch < 1500;
		_previousStep = step;
		_lastSwitch = now;
		bool room = HasHeadroom();
		long cost = !scanning && room ? EstimateHeldPage() : 0;
		lock (HistoryLock)
		{
			if ((!room || cost > 0) && RecentOwner.TryGetTarget(out var owner) && owner != this)
				owner.ForgetRecentPage();
			// A sharp tile may arrive before the UI requests its exact base.
			// Leave that one slot in place until the UI consumes or replaces it.
			if (room && !scanning && _recentBase != null && (cost == 0 || RecentPageIndex == index))
			{
				ReleasePage(_heldPage);
				_heldPage = 0;
				_heldIndex = -1;
				return false;
			}
			bool hit = room && RecentPageIndex == index && _recentPage != 0;
			nint next = TakeRecentPage();
			if (!hit)
			{
				ReleasePage(next);
				next = 0;
			}
			else RecentPageHits++;
			if (cost > 0)
			{
				_recentPage = _heldPage;
				RecentPageIndex = _heldIndex;
				RecentPageEstimatedBytes = cost;
				RecentOwner.SetTarget(this);
			}
			else ReleasePage(_heldPage);
			_heldPage = next;
			_heldIndex = hit ? index : -1;
			return hit;
		}
	}
}
