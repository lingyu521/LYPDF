using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.Services.Cad;
using PdfViewer.Services.Diagnostics;
using PdfViewer.WinUI.Sessions;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	internal async Task RunCadIsolationProbeAsync(string directory)
	{
		string evidence = Path.Combine(directory, "cad-isolation-ui.result");
		try
		{
			_isDiagnosticsProbe = true;
			string onlineHint = Path.Combine(directory, "online-probe-directory.txt");
			string? online = File.Exists(onlineHint) ? File.ReadAllText(onlineHint).Trim() : null;
			using var authority = online == null ? null : X509CertificateLoader.LoadCertificateFromFile(Path.Combine(online, "authority.cer"));
			if (online != null)
			{
				var endpoint = new Uri(File.ReadAllText(Path.Combine(online, "endpoint.txt")).Trim());
				_probeOnlineDiagnostics = OnlineDiagnosticReports.OpenPublishedReader(AppContext.BaseDirectory,
					Path.Combine(online, "ui-reports"), endpoint, authority);
				RegionCheck(_probeOnlineDiagnostics != null, "online diagnostic fixture opened the Release identity");
			}
			string source = Path.Combine(directory, "source.pdf");
			string other = Path.Combine(directory, "other.pdf");
			string worker = Path.Combine(directory, "worker", "CadIsolationFixture.exe");
			string output = Path.Combine(directory, "cad-isolation-ui.dxf");
			_cadWorkerProbeClient = new CadConversionWorkerClient(worker,
				new CadWorkerLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(14), TimeSpan.FromSeconds(2)));
			foreach (string mode in new[] { "ui-idle", "ui-crash" })
			{
				string workerDirectory = Path.GetDirectoryName(worker)!;
				string ready = Path.Combine(workerDirectory, "ready.txt");
				string release = Path.Combine(workerDirectory, "release.txt");
				File.Delete(ready);
				File.Delete(release);
				File.WriteAllText(Path.Combine(workerDirectory, "mode.txt"), mode);
				RegionCheck(await OpenPdfAsync(other), "CAD fixture second tab");
				TabSession second = _s;
				RegionCheck(await OpenPdfAsync(source), "CAD fixture source tab");
				TabSession first = _s;
				await RegionWaitAsync(() => RootGrid.XamlRoot != null && PageImage.Source != null, "CAD fixture WinUI is ready");
				Task showing = ShowCadExportAsync();
				await RegionWaitAsync(() => _cadExportDialog?.IsLoaded == true && _cadExportDialog.IsPrimaryButtonEnabled,
					"modeless CAD export became ready");
				ContentDialog dialog = _cadExportDialog!;
				RegionCheck(_cadExportWindow?.Handle is nint handle && handle != 0 && handle != WindowNative.GetWindowHandle(this)
					&& SaveWindowIsEnabled(WindowNative.GetWindowHandle(this)), "reader enabled while CAD window is shown");
				CadControl<ComboBox>("cadFormat").SelectedIndex = 1;
				CadControl<TextBox>("cadOutputName").Text = "cad-isolation-ui";
				Button go = TypographyVisuals(dialog).OfType<Button>().Single(button => button.Name == "PrimaryButton");
				await RegionWaitAsync(() => go.IsEnabled, "CAD export action is enabled");
				InvokeRegionButton(go);
				await RegionWaitAsync(() => _cadExportBusy && File.Exists(ready), "CAD job running with private snapshot");

				await ActivateSessionAsync(second);
				GoToPage(1);
				await RegionWaitAsync(() => _s == second && _page == 1 && PageImage.Source != null, "reader switched document and page while CAD worker was active");
				bool closeSource = mode == "ui-idle";
				if (closeSource)
				{
					await CloseSessionAsync(first, activateAfter: false, force: true);
					RegionCheck(!_book.Sessions.Contains(first) && _s == second, "source PDF closed while worker retained its snapshot");
				}
				File.WriteAllText(release, "continue");
				await RegionWaitAsync(() => !_cadExportBusy, "CAD failed worker returned control");
				string expected = mode == "ui-idle"
					? UiText.L("CAD 转换长时间没有进度，已停止。请尝试分批导出。")
					: UiText.L("CAD 转换进程未能正常完成，原 PDF 未修改。");
				string statusText = CadControl<TextBlock>("cadStatus").Text;
				RegionCheck(statusText.Contains(expected, StringComparison.Ordinal)
					&& dialog.IsPrimaryButtonEnabled != closeSource, $"{mode}: CAD error shown and retry matches source availability. Actual: {statusText}");
				RegionCheck(!File.Exists(output) && !File.Exists(Path.ChangeExtension(output, ".cad-report.json")), "no incomplete output published");
				dialog.Hide();
				await showing;
				if (_probeOnlineDiagnostics != null)
					RegionCheck(_probeOnlineDiagnostics.Read().Reports.Count == (closeSource ? 0 : 1),
						"desktop captures only the unexpected exit and excludes timeout");
				if (!closeSource) await CloseSessionAsync(first, activateAfter: false, force: true);
				await CloseSessionAsync(second, activateAfter: false, force: true);

				T CadControl<T>(string tag) where T : FrameworkElement =>
					TypographyVisuals(dialog).OfType<T>().Single(control => Equals(control.Tag, tag));
			}
			if (online != null && _probeOnlineDiagnostics != null) await ExerciseOnlineDiagnosticsProbeAsync(online, _probeOnlineDiagnostics);
			File.WriteAllText(evidence, "PASS");
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(evidence, error.ToString());
			Environment.Exit(1);
		}
	}

	private async Task ExerciseOnlineDiagnosticsProbeAsync(string directory, OnlineDiagnosticReports reports)
	{
		var expected = reports.Read().Reports.Single();
		RegionCheck(!expected.Delivered, "report begins pending");
		string previewHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expected.Body)));
		File.WriteAllText(Path.Combine(directory, "ui-preview-sha256.txt"), previewHash);
		for (int pass = 0; pass < 3; pass++)
		{
			Task showing = ShowDiagnosticsAsync();
			var local = await WaitForDialogAsync("openOnlineDiagnostics");
			InvokeRegionButton(TypographyVisuals(local).OfType<Button>().Single(button => Equals(button.Tag, "openOnlineDiagnostics")));
			var online = await WaitForDialogAsync("onlineDiagnosticPreview");
			var preview = TypographyVisuals(online).OfType<TextBlock>().Single(box => Equals(box.Tag, "onlineDiagnosticPreview"));
			RegionCheck(preview.IsTextSelectionEnabled && preview.Text == expected.Body, "WinUI displays the exact submitted bytes");
			RegionCheck(!TypographyVisuals(online).OfType<TextBlock>().Any(box => box.Text.Contains("https://", StringComparison.OrdinalIgnoreCase)),
				"the diagnostic dialog does not display server URLs");
			RegionCheck(TypographyVisuals(online).OfType<HyperlinkButton>().Any(button => button.NavigateUri == OnlineDiagnosticReports.DeletionPage),
				"the report removal link remains available");
			RegionCheck(online.DefaultButton == ContentDialogButton.Close, "the default action does not send");
			string buttonName = pass == 0 ? "CloseButton" : "PrimaryButton";
			InvokeRegionButton(TypographyVisuals(online).OfType<Button>().Single(button => button.Name == buttonName));
			await showing;
			string countFile = Path.Combine(directory, "requests.txt");
			int count = File.Exists(countFile) ? int.Parse(File.ReadAllText(countFile)) : 0;
			RegionCheck(count == pass, "close sends zero requests and each confirmation sends exactly one");
			var current = reports.Read().Reports.Single();
			RegionCheck(current.Delivered == (pass == 2) && current.EventId == expected.EventId
				&& current.GetDeletionKey() == expected.GetDeletionKey(), "receipt validation preserves the original report and key");
		}
		File.WriteAllText(Path.Combine(directory, "online-winui-proof.txt"), "PASS preview, close, exact payload, rejected receipt, confirmed retry, key recovery");

		async Task<ContentDialog> WaitForDialogAsync(string controlTag)
		{
			ContentDialog? active = null;
			await RegionWaitAsync(() =>
			{
				active = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
					.SelectMany(popup => TypographyVisuals(popup.Child)).OfType<ContentDialog>()
					.FirstOrDefault(item => item.IsLoaded && TypographyVisuals(item).OfType<FrameworkElement>()
						.Any(control => Equals(control.Tag, controlTag)));
				return active != null;
			}, "diagnostics dialog is visible");
			return active!;
		}
	}

}
