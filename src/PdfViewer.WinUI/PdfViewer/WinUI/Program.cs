using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using PdfViewer.Automation;
using WinRT;

namespace PdfViewer.WinUI;

public static class Program
{
	internal const string ForegroundOpenProbeSwitch = "--selftest-foreground-open";
	internal const string ZoomLatencyProbeSwitch = "--selftest-ui-zoom-latency";
	internal const string RenderLifecycleProbeSwitch = "--selftest-ui-render-lifecycle";
	internal const string CadIsolationProbeSwitch = "--selftest-ui-cad-isolation";
	internal const string RecoveryProbeSwitch = "--selftest-ui-recovery";
	internal const string DocumentCommandsProbeSwitch = "--selftest-ui-document-commands";
	internal const string UiFontsProbeSwitch = "--selftest-ui-fonts";
	internal const string UpdateProbeSwitch = "--selftest-ui-update";

	[STAThread]
	public static int Main(string[] args)
	{
		bool allowRenderLifecycleProbe = Directory.Exists(Environment.GetEnvironmentVariable("LYPDF_RENDER_LIFECYCLE_FIXTURES"));
		bool allowZoomLatencyProbe = Directory.Exists(Environment.GetEnvironmentVariable("LYPDF_ZOOM_LATENCY_FIXTURES"));
		bool allowDocumentCommandsProbe = Directory.Exists(Environment.GetEnvironmentVariable("LYPDF_DOCUMENT_COMMANDS_FIXTURES"));
		bool allowRecoveryProbe = Directory.Exists(Environment.GetEnvironmentVariable("LYPDF_RECOVERY_FIXTURES"));
		bool allowCadIsolationProbe = Directory.Exists(Environment.GetEnvironmentVariable("LYPDF_CAD_ISOLATION_FIXTURES"));
		bool allowUiFontsProbe = Directory.Exists(Environment.GetEnvironmentVariable("LYPDF_UI_FONT_FIXTURES"));
		bool allowUpdateProbe = Directory.Exists(Environment.GetEnvironmentVariable("LYPDF_UPDATE_FIXTURES"));
		args = Array.FindAll(args, a => a == ForegroundOpenProbeSwitch
			|| (allowZoomLatencyProbe && a == ZoomLatencyProbeSwitch)
			|| (allowRenderLifecycleProbe && a == RenderLifecycleProbeSwitch)
			|| (allowDocumentCommandsProbe && a == DocumentCommandsProbeSwitch)
			|| (allowRecoveryProbe && a == RecoveryProbeSwitch)
			|| (allowCadIsolationProbe && a == CadIsolationProbeSwitch)
			|| (allowUiFontsProbe && a == UiFontsProbeSwitch)
			|| (allowUpdateProbe && a == UpdateProbeSwitch)
			|| !a.StartsWith("--selftest", StringComparison.Ordinal));
		if (Array.IndexOf(args, ZoomLatencyProbeSwitch) >= 0) ReadingSpeedProbe.Start();
		string automationConfiguration;
		try
		{
			automationConfiguration = AutomationLaunchOptions.ConfigurationPath(args);
		}
		catch (ArgumentException ex)
		{
			Console.Error.WriteLine(ex.Message);
			return 64;
		}
		if (args.Length == 2 && args[0] == "--overlay-export-worker")
		{
			PdfiumNative.FPDF_InitLibrary();
			return OverlayExportWorker.Run(args[1]);
		}
		if (AssocCli.TryRun(args))
		{
			return 0;
		}
		List<string> startupFiles = StartupArgs.CollectPdfFiles(args);
		bool newWindow = Array.IndexOf(args, StartupArgs.NewWindowSwitch) >= 0;
		// Only probes already admitted by the fixture checks above can reach the app.
		// Keep this single decision in sync for startup routing and for App.OnLaunched.
		bool uiProbe = Array.Exists(args, a => a.StartsWith("--selftest-ui-", StringComparison.Ordinal));
		bool isolatedRun = uiProbe || Array.Exists(args, a =>
			a.StartsWith("--ui-bench", StringComparison.Ordinal) || a.StartsWith("--e2e", StringComparison.Ordinal));
		if (Array.IndexOf(args, "--selftest") >= 0)
		{
			PdfiumNative.FPDF_InitLibrary();
			return SelfTest.RunCoreBench(args);
		}
		using var openRouter = !isolatedRun && automationConfiguration == null && !StartupArgs.IsCliMode(args)
			? new DesktopOpenRouter()
			: null;
		if (openRouter != null && !openRouter.TryHost() && startupFiles.Count > 0 && !newWindow &&
			SingleInstanceGate.TryForward(startupFiles))
		{
			return 0;
		}
		bool passLaunchArgs = uiProbe || Array.IndexOf(args, ForegroundOpenProbeSwitch) >= 0 || automationConfiguration != null;
		Logger.Init();
		using ReliabilityDiagnostics? diagnostics = isolatedRun ? null : ReliabilityDiagnostics.Start();
		try
		{
			bool prepareFile = startupFiles.Count == 1 && (diagnostics?.RecentStartupFailures ?? 0) < 2 &&
				automationConfiguration == null && (!isolatedRun || Array.IndexOf(args, ZoomLatencyProbeSwitch) >= 0);
			using var fontHash = prepareFile ? new UiFonts.StartupHash() : null;
			ReadingSpeedProbe.Mark("engineStart");
			PdfiumNative.FPDF_InitLibrary();
			ReadingSpeedProbe.Mark("engineReady");
			if (diagnostics != null)
			{
				try { diagnostics.SetEngine(PdfiumNative.EngineIdentity()); }
				catch (EntryPointNotFoundException) { }
			}
			// Only the admitted reader may read the file, after engine initialization.
			var preparation = prepareFile ? new StartupPdfRead(startupFiles[0]) : null;
			ReadingSpeedProbe.Mark("uiRequested");
			StartUi(passLaunchArgs ? args : Array.Empty<string>(), startupFiles, openRouter, preparation, fontHash);
			return 0;
		}
		catch (Exception error)
		{
			diagnostics?.WriteFatal(DiagnosticKind.ProcessException, error.HResult);
			throw;
		}
		finally
		{
			Logger.Disable();
		}
	}

	// Keep the XAML projection out of Main's JIT dependencies. The native engine
	// and single-file read can start before resolving the window's types.
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static void StartUi(string[] args, List<string> startupFiles, DesktopOpenRouter? openRouter, StartupPdfRead? preparation, UiFonts.StartupHash? fontHash)
	{
		ReadingSpeedProbe.Mark("uiStart");
		ComWrappersSupport.InitializeComWrappers();
		Application.Start(_ =>
		{
			SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
			new App(args, startupFiles, openRouter, preparation, fontHash);
		});
	}
}
