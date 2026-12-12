using System;
using System.Collections.Generic;
using System.IO;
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
		bool foregroundOpenProbe = Array.IndexOf(args, "--selftest-foreground-open") >= 0;
		bool flag2 = false;
		string[] array = args;
		foreach (string text in array)
		{
			if (text.StartsWith("--selftest-ui-", StringComparison.Ordinal) || text.StartsWith("--ui-bench", StringComparison.Ordinal) || text.StartsWith("--e2e", StringComparison.Ordinal))
			{
				flag2 = true;
				break;
			}
		}
		if (Array.IndexOf(args, "--selftest") >= 0)
		{
			PdfiumNative.FPDF_InitLibrary();
			return SelfTest.RunCoreBench(args);
		}
		using var openRouter = !flag2 && automationConfiguration == null && !StartupArgs.IsCliMode(args)
			? new DesktopOpenRouter()
			: null;
		if (openRouter != null && !openRouter.TryHost() && startupFiles.Count > 0 && !newWindow &&
			SingleInstanceGate.TryForward(startupFiles))
		{
			return 0;
		}
		bool uiBench = Array.IndexOf(args, "--selftest-ui") >= 0;
		bool e2e = Array.IndexOf(args, "--selftest-e2e") >= 0;
		bool layoutTest = Array.IndexOf(args, "--selftest-ui-layout") >= 0;
		bool tileTest = Array.IndexOf(args, "--selftest-ui-tiles") >= 0;
		bool textSelTest = Array.IndexOf(args, "--selftest-ui-textsel") >= 0;
		bool annotTest = Array.IndexOf(args, "--selftest-ui-annot") >= 0;
		bool overlayTest = Array.IndexOf(args, "--selftest-ui-overlay") >= 0;
		bool colorTest = Array.IndexOf(args, "--selftest-ui-color") >= 0;
		bool dialogsTest = Array.IndexOf(args, "--selftest-ui-dialogs") >= 0;
		bool themeKeysTest = Array.IndexOf(args, "--selftest-ui-themekeys") >= 0;
		bool rotPixTest = Array.IndexOf(args, "--selftest-ui-rotpix") >= 0;
		bool chromeTest = Array.IndexOf(args, "--selftest-ui-chrome") >= 0;
		bool panelsTest = Array.IndexOf(args, "--selftest-ui-panels") >= 0;
		bool bookmarkObjectsTest = Array.IndexOf(args, "--selftest-ui-bookmarkobjects") >= 0;
		bool regionAdaptiveTest = Array.IndexOf(args, "--selftest-ui-regionadaptive") >= 0;
		bool ocrTest = Array.IndexOf(args, "--selftest-ui-ocr") >= 0;
		bool drawingOcrTest = Array.IndexOf(args, "--selftest-ui-drawingocr") >= 0;
		bool readerUxTest = Array.IndexOf(args, "--selftest-ui-readerux") >= 0;
		bool uiFontsTest = Array.IndexOf(args, UiFontsProbeSwitch) >= 0;
		bool readerEditingTest = Array.IndexOf(args, "--selftest-ui-reader-editing") >= 0;
		bool documentToolsTest = Array.IndexOf(args, "--selftest-ui-document-tools") >= 0;
		bool editingToolsTest = Array.IndexOf(args, "--selftest-ui-editing-tools") >= 0;
		bool toolbarDockingTest = Array.IndexOf(args, "--selftest-ui-toolbar-docking") >= 0;
		bool tabsTest = Array.IndexOf(args, "--selftest-ui-tabs") >= 0 || Array.IndexOf(args, RenderLifecycleProbeSwitch) >= 0 || Array.IndexOf(args, ZoomLatencyProbeSwitch) >= 0 || Array.IndexOf(args, DocumentCommandsProbeSwitch) >= 0;
		Logger.Init();
		using ReliabilityDiagnostics? diagnostics = flag2 ? null : ReliabilityDiagnostics.Start();
		try
		{
			PdfiumNative.FPDF_InitLibrary();
			if (diagnostics != null)
			{
				try { diagnostics.SetEngine(PdfiumNative.EngineIdentity()); }
				catch (EntryPointNotFoundException) { }
			}
			ComWrappersSupport.InitializeComWrappers();
		Application.Start((ApplicationInitializationCallbackParams _param) =>
		{
			SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
			new App(((uiBench | e2e | layoutTest | tileTest | textSelTest | annotTest | overlayTest | colorTest | dialogsTest | themeKeysTest | rotPixTest | chromeTest | panelsTest | bookmarkObjectsTest | regionAdaptiveTest | readerUxTest | ocrTest | drawingOcrTest | uiFontsTest | readerEditingTest | documentToolsTest | editingToolsTest | toolbarDockingTest | tabsTest | foregroundOpenProbe | (Array.IndexOf(args, RecoveryProbeSwitch) >= 0) | (Array.IndexOf(args, CadIsolationProbeSwitch) >= 0)) || automationConfiguration != null) ? args : Array.Empty<string>(), startupFiles, openRouter);
			});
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
}
