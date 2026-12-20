using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using PdfViewer.Localization;
using PdfViewer.Services.App;
using WinRT;
using WinRT.LYPDF_WinUIVtableClasses;

namespace PdfViewer.WinUI;

[WinRTRuntimeClassName("Microsoft.UI.Xaml.IApplicationOverrides")]
[WinRTExposedType(typeof(PdfViewer_WinUI_AppWinRTTypeDetails))]
public partial class App : Application
{
	private readonly string[] _args;

	private readonly IReadOnlyList<string> _startupFiles;

	private readonly DesktopOpenRouter? _openRouter;
	private readonly StartupPdfRead? _startupRead;
	private readonly UiFonts.StartupHash? _fontHash;

	private Window? _window;

	internal static string UiFontProbeCase = "normal";

	internal App(string[] args, IReadOnlyList<string>? startupFiles, DesktopOpenRouter? openRouter, StartupPdfRead? startupRead, UiFonts.StartupHash? fontHash)
	{
		_args = args;
		_startupFiles = startupFiles ?? Array.Empty<string>();
		_openRouter = openRouter;
		_startupRead = startupRead;
		_fontHash = fontHash;
		ReadingSpeedProbe.Mark("app");
		InitializeComponent();
		InstallCrashGuards();
		ReadingSpeedProbe.Mark("appResources");
	}

	private void InitializeUiFonts(bool useProbe)
	{
		try
		{
			if (useProbe)
			{
				InitializeUiFontsForProbe(_args);
			}
			else
			{
				using (_fontHash) UiFonts.Initialize(Resources, startupHash: _fontHash);
			}
		}
		catch (Exception ex)
		{
			Logger.Exception("UI font initialization", ex);
			Console.Error.WriteLine("UI_FONT_STARTUP " + ex);
		}
	}

	private void InstallCrashGuards()
	{
		UnhandledException += (object _, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e) =>
		{
			Logger.Exception("UI.UnhandledException", e.Exception);
			ReliabilityDiagnostics.Current?.WriteFatal(DiagnosticKind.UiException, e.Exception.HResult);
		};
		AppDomain.CurrentDomain.UnhandledException += (object _, System.UnhandledExceptionEventArgs e) =>
		{
			if (e.ExceptionObject is Exception ex)
			{
				Logger.Exception("AppDomain.UnhandledException", ex);
				ReliabilityDiagnostics.Current?.WriteFatal(DiagnosticKind.ProcessException, ex.HResult);
			}
			else
			{
				Logger.Error($"AppDomain.UnhandledException: {e.ExceptionObject}");
				ReliabilityDiagnostics.Current?.WriteFatal(DiagnosticKind.ProcessException, 0);
			}
		};
		TaskScheduler.UnobservedTaskException += (object? _, UnobservedTaskExceptionEventArgs e) =>
		{
			Logger.Exception("TaskScheduler.UnobservedTaskException", e.Exception);
			ReliabilityDiagnostics.Current?.Write(DiagnosticKind.TaskException, DiagnosticResult.Failed, e.Exception.HResult);
			e.SetObserved();
		};
	}

	protected override void OnLaunched(LaunchActivatedEventArgs args)
	{
		if (Array.IndexOf(_args, "--selftest-e2e") >= 0)
		{
			Environment.Exit(SelfTest.RunEndToEnd(_args));
			return;
		}
		if (Array.IndexOf(_args, "--selftest-ui") >= 0)
		{
			Environment.Exit(SelfTest.RunUiBench(_args));
			return;
		}
		bool flag = Array.IndexOf(_args, "--selftest-ui-layout") >= 0;
		bool flag2 = Array.IndexOf(_args, "--selftest-ui-tiles") >= 0;
		bool flag3 = Array.IndexOf(_args, "--selftest-ui-textsel") >= 0;
		bool flag4 = Array.IndexOf(_args, "--selftest-ui-annot") >= 0;
		bool flag5 = Array.IndexOf(_args, "--selftest-ui-overlay") >= 0;
		bool flag6 = Array.IndexOf(_args, "--selftest-ui-color") >= 0;
		bool flag7 = Array.IndexOf(_args, "--selftest-ui-dialogs") >= 0;
		bool flag8 = Array.IndexOf(_args, "--selftest-ui-themekeys") >= 0;
		bool flag9 = Array.IndexOf(_args, "--selftest-ui-rotpix") >= 0;
		bool flag10 = Array.IndexOf(_args, "--selftest-ui-chrome") >= 0;
		bool flag11 = Array.IndexOf(_args, "--selftest-ui-panels") >= 0;
		bool flag12 = Array.IndexOf(_args, "--selftest-ui-bookmarkobjects") >= 0;
		bool flag13 = Array.IndexOf(_args, "--selftest-ui-regionadaptive") >= 0;
		bool flag14 = Array.IndexOf(_args, "--selftest-ui-ocr") >= 0;
		bool flag15 = Array.IndexOf(_args, "--selftest-ui-drawingocr") >= 0;
		bool flag16 = Array.IndexOf(_args, "--selftest-ui-readerux") >= 0;
		bool flag17 = Array.IndexOf(_args, Program.UiFontsProbeSwitch) >= 0;
		bool flag18 = Array.IndexOf(_args, "--selftest-ui-reader-editing") >= 0;
		bool flag19 = Array.IndexOf(_args, "--selftest-ui-document-tools") >= 0;
		bool flag20 = Array.IndexOf(_args, "--selftest-ui-editing-tools") >= 0;
		bool flag21 = Array.IndexOf(_args, "--selftest-ui-toolbar-docking") >= 0;
		bool flag22 = Array.IndexOf(_args, "--selftest-ui-tabs") >= 0 || Array.IndexOf(_args, Program.RenderLifecycleProbeSwitch) >= 0 || Array.IndexOf(_args, Program.ZoomLatencyProbeSwitch) >= 0 || Array.IndexOf(_args, Program.DocumentCommandsProbeSwitch) >= 0;
		ReadingSpeedProbe.Mark("launched");
		UiText.Initialize(ViewerPreferences.Load().UiLanguage);
#if DEBUG
		if (flag22 && Environment.GetEnvironmentVariable("LYPDF_START_PAGE_PROBE") == "1" &&
			Environment.GetEnvironmentVariable("LYPDF_START_PAGE_LANGUAGE") is "en-US" or "zh-CN")
			UiText.Initialize(Environment.GetEnvironmentVariable("LYPDF_START_PAGE_LANGUAGE"));
		if (flag22 && Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_INTEROP_PROBE") == "1" &&
			Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_TEST_LANGUAGE") is "en-US" or "zh-CN")
			UiText.Initialize(Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_TEST_LANGUAGE"));
#endif
		InitializeUiFonts(flag17);
		ReadingSpeedProbe.Mark("fonts");
		if (Array.IndexOf(_args, "--selftest-foreground-open") >= 0)
		{
			Logger.Info("Foreground-open probe: normal GUI activation path");
		}
		bool safeStartup = ReliabilityDiagnostics.Current?.RecentStartupFailures >= 2 && _startupFiles.Count > 0;
		MainWindow win = new MainWindow(_args, safeStartup ? Array.Empty<string>() : _startupFiles, deferStartupFiles: true);
		ReadingSpeedProbe.Mark("constructed");
		_window = win;
		win.Closed += (object _, WindowEventArgs __) =>
		{
			win.CancelStartupUpdateCheck();
			_openRouter?.Dispose();
			win.DisposeAllSessions();
			Logger.Info("=== App exit ===");
			Logger.ResetMemoryHigh();
		};
		win.BringToFront();
		ReadingSpeedProbe.Mark("activated");
		if (Array.IndexOf(_args, Program.UpdateProbeSwitch) >= 0 &&
			Environment.GetEnvironmentVariable("LYPDF_UPDATE_FIXTURES") is string updateDirectory)
		{
			_ = win.RunUpdateProbeAsync(updateDirectory);
			return;
		}
		if (Array.IndexOf(_args, Program.CadIsolationProbeSwitch) >= 0 &&
			Environment.GetEnvironmentVariable("LYPDF_CAD_ISOLATION_FIXTURES") is string cadFixtures)
		{
			_ = win.RunCadIsolationProbeAsync(cadFixtures);
			return;
		}
		if (Array.IndexOf(_args, Program.RecoveryProbeSwitch) >= 0 &&
			Environment.GetEnvironmentVariable("LYPDF_RECOVERY_FIXTURES") is string recoveryDirectory)
		{
			string mode = Environment.GetEnvironmentVariable("LYPDF_RECOVERY_MODE") ?? "";
			_ = win.RunRecoveryProbeAsync(recoveryDirectory, mode);
			return;
		}
		if (ReliabilityDiagnostics.Current?.FoundUncleanExit == true) win.ReportPreviousUncleanExit();
		ReliabilityDiagnostics? diagnostics = ReliabilityDiagnostics.Current;
		if (diagnostics != null)
		{
			_ = MarkSessionReadyAsync();
		}
		async Task MarkSessionReadyAsync()
		{
			await Task.Delay(TimeSpan.FromSeconds(12));
			if (ReliabilityDiagnostics.Current == diagnostics) diagnostics?.MarkReady();
		}
		if (flag | flag2 | flag3 | flag4 | flag5 | flag6 | flag7 | flag8 | flag9 | flag10 | flag11 | flag12 | flag13 | flag16 | flag14 | flag15 | flag17 | flag18 | flag19 | flag20 | flag21 | flag22)
		{
			_ = win.OpenStartupFiles(_startupRead);
			MainWindow mainWindow = win;
			string mode;
			if (flag2)
			{
				mode = "tiles";
			}
			else if (flag3)
			{
				mode = "textsel";
			}
			else if (flag4)
			{
				mode = "annot";
			}
			else if (flag5)
			{
				mode = "overlay";
			}
			else if (flag6)
			{
				mode = "color";
			}
			else if (flag7)
			{
				mode = "dialogs";
			}
			else if (flag8)
			{
				mode = "themekeys";
			}
			else if (flag9)
			{
				mode = "rotpix";
			}
			else if (flag10)
			{
				mode = "chrome";
			}
			else if (flag21)
			{
				mode = "toolbardocking";
			}
			else if (flag20)
			{
				mode = "editingtools";
			}
			else if (flag19)
			{
				mode = "documenttools";
			}
			else if (flag18)
			{
				mode = "readerediting";
			}
			else if (flag17)
			{
				mode = "uifonts";
			}
			else if (flag15)
			{
				mode = "drawingocr";
			}
			else if (flag14)
			{
				mode = "ocr";
			}
			else if (flag16)
			{
				mode = "readerux";
			}
			else if (flag13)
			{
				mode = "regionadaptive";
			}
			else if (flag12)
			{
				mode = "bookmarkobjects";
			}
			else if (flag11)
			{
				mode = "panels";
			}
			else
			{
				mode = (flag22 ? "tabs" : "layout");
			}
			mainWindow.BeginLayoutSelfTest(mode);
		}
		else
		{
			AppShellGuard.Acquire();
			Task startup = win.OpenStartupFiles(_startupRead);
			_openRouter?.Attach(win, startup);
			if (safeStartup) win.ReportSafeStartup();
			_ = win.ShowDocumentRecoveryAsync();
			if (!_args.Any(argument => argument.StartsWith("--selftest", StringComparison.Ordinal)))
			{
				win.ScheduleDiagnosticCleanup();
				_ = win.CheckForUpdatesAtStartupAsync();
			}
		}
	}

	private void InitializeUiFontsForProbe(string[] args)
	{
		string? fontArgument = args.FirstOrDefault(argument => argument.StartsWith("--ui-font-case=", StringComparison.Ordinal));
		UiFontProbeCase = fontArgument?.Split('=', 2)[1] ?? "normal";

		string qaDirectory = Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(qaDirectory);
		string assetDirectory = Path.Combine(AppContext.BaseDirectory, "Resources", "Fonts");
		if (UiFontProbeCase is "missing" or "missing-font" or "corrupt")
		{
			string fontFixture = Path.Combine(qaDirectory, "font-case-" + UiFontProbeCase);
			Directory.CreateDirectory(fontFixture);
			if (UiFontProbeCase != "missing")
			{
				File.Copy(Path.Combine(assetDirectory, "font-package.json"), Path.Combine(fontFixture, "font-package.json"), overwrite: true);
			}
			if (UiFontProbeCase == "corrupt")
			{
				File.WriteAllBytes(Path.Combine(fontFixture, UiFonts.AssetName), new byte[] { 0, 1, 2, 3 });
			}
			assetDirectory = fontFixture;
		}

		string preferencePath = Path.Combine(qaDirectory, "font-preference-" + UiFontProbeCase + ".json");
		bool? forceSystem = UiFontProbeCase == "system";
		if (UiFontProbeCase is "legacy-maple" or "legacy-maple-system")
		{
			string systemFlag = UiFontProbeCase == "legacy-maple-system" ? "true" : "false";
			File.WriteAllText(preferencePath, "{\"UseSystemFont\":" + systemFlag + ",\"FamilyId\":\"maple\"}");
			forceSystem = null;
		}

		UiFonts.Initialize(Resources, preferencePath, assetDirectory, forceSystem,
			UiFontProbeCase == "unsupported" ? _ => false : null,
			UiFontProbeCase == "missing-styles" ? Path.Combine(qaDirectory, "missing-typography.xml") : null);
	}
}
