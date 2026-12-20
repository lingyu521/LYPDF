using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private const long IdleHeapTrimThreshold = 512L * 1024 * 1024;
	private int _idleHeapTrimGeneration;

	private void ScheduleIdleHeapTrim()
	{
		int generation = ++_idleHeapTrimGeneration;
		_ = ObserveReaderWorkAsync(TrimIdleHeapAsync(generation), "IDLE-HEAP");
	}

	private async Task TrimIdleHeapAsync(int generation)
	{
		await Task.Delay(TimeSpan.FromSeconds(1));
		// The last drawing can leave a large managed heap with no further
		// allocation pressure. Compact once on the idle transition only, never
		// under the PDFium gate. Recheck after yielding before trimming native memory.
		if (generation == _idleHeapTrimGeneration && !_shutdownRequested && _book.Count == 0 &&
			!ForegroundRasterWorkPending && _gate.CurrentCount == 1 &&
			GC.GetGCMemoryInfo().TotalCommittedBytes >= IdleHeapTrimThreshold)
		{
			long started = Stopwatch.GetTimestamp();
			long before = GC.GetGCMemoryInfo().TotalCommittedBytes;
			await Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive,
				blocking: true, compacting: true));
			Logger.Info($"[IDLE-MANAGED] committed={before}->{GC.GetGCMemoryInfo().TotalCommittedBytes} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}");
		}
		if (generation != _idleHeapTrimGeneration || _shutdownRequested || _book.Count != 0 ||
			ForegroundRasterWorkPending || !_gate.Wait(0))
		{
			return;
		}

		try
		{
			// PDF pages have been disposed. Let the Windows heap decommit unused blocks
			// while native document operations remain serialized.
			await Task.Run(TrimDefaultProcessHeap);
		}
		finally
		{
			_gate.Release();
		}
	}

	private static void TrimDefaultProcessHeap()
	{
		using Process process = Process.GetCurrentProcess();
		long before = process.PrivateMemorySize64;
		if (before < IdleHeapTrimThreshold)
		{
			return;
		}

		long started = Stopwatch.GetTimestamp();
		var settings = new HeapOptimizeResourcesInformation { Version = 1, Flags = 0 };
		const int optimizeResources = 3;
		nint heap = GetProcessHeap();
		if (heap != 0 && HeapSetInformation(heap, optimizeResources, ref settings, (nuint)Marshal.SizeOf<HeapOptimizeResourcesInformation>()))
		{
			process.Refresh();
			Logger.Info($"[IDLE-HEAP] pid={Environment.ProcessId} private={before}->{process.PrivateMemorySize64} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}");
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct HeapOptimizeResourcesInformation
	{
		public uint Version;
		public uint Flags;
	}

	[DllImport("kernel32.dll")]
	private static extern nint GetProcessHeap();

	[DllImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool HeapSetInformation(nint heap, int informationClass, ref HeapOptimizeResourcesInformation settings, nuint size);
}
