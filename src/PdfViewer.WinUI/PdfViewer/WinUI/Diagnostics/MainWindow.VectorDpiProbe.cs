using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using PdfViewer.Localization;
using PdfViewer.WinUI.Sessions;
using Windows.Foundation;
using Windows.Graphics;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunVectorDpiProbeAsync(string directory)
	{
		string proof = Path.Combine(directory, "vector-dpi.json");
		List<object> results = [];
		try
		{
			(string Name, int? Dpi, string Size)[] fixtures =
			[
				("drawing-a.pdf", 2400, "A0"), ("drawing-b.pdf", 600, "A0"),
				("drawing-c.pdf", 4800, "A0"), ("drawing-d.pdf", 1200, "A0"),
				("image.pdf", null, "A4"), ("ordinary-vector.pdf", null, "A4")
			];
			var hashes = fixtures.ToDictionary(item => item.Name, item => Hash(item.Name));
			var singlePageSessions = new List<TabSession>();
			foreach (var (name, dpi, size) in fixtures)
			{
				RegionCheck(await OpenPdfAsync(Path.Combine(directory, name)), "open " + name);
				singlePageSessions.Add(_s);
				await CheckStatusAsync(0, dpi, size, name);
			}
			await ActivateSessionAsync(singlePageSessions[1]);
			await CheckStatusAsync(0, 600, "A0", "return to a known drawing tab");

			string mixed = Path.Combine(directory, "mixed.pdf");
			using (await PdfiumGate.EnterAsync())
			{
				byte[] output = await Task.Run(() => PdfAssembly.Combine(singlePageSessions.Select((session, index) =>
					new PdfAssemblyInput(session.Doc!, [0], $"Source {index + 1}", index % 4)).ToArray(),
					keepBookmarks: false, sourceBookmarks: false));
				await File.WriteAllBytesAsync(mixed, output);
			}
			RegionCheck(await OpenPdfAsync(mixed) && _doc!.PageCount == fixtures.Length, "open LYPDF merge with six pages");
			RegionCheck(_continuousReading, "mixed PDF opens in continuous reading");
			var mixedSession = _s;
			SelectPanelTab(0);
			foreach (int page in new[] { 0, 4, 1, 5, 2, 3 })
			{
				var thumb = _thumbs[page];
				ThumbList.ScrollIntoView(thumb);
				await RegionWaitAsync(() => !_thumbSuppress && ThumbList.ContainerFromItem(thumb) != null, "thumbnail is ready");
				ThumbList.SelectedItem = thumb;
				await CheckStatusAsync(page, fixtures[page].Dpi, fixtures[page].Size, $"mixed thumbnail {page + 1}");
			}

			// Repeat with a fresh document and no cached DPI for the skipped pages.
			string rapid = Path.Combine(directory, "rapid.pdf");
			File.Copy(mixed, rapid);
			RegionCheck(await OpenPdfAsync(rapid), "open fresh copy for rapid navigation");
			SetContinuousReading(false);
			GoToFitPage(1);
			GoToFitPage(2);
			GoToFitPage(4);
			await CheckStatusAsync(4, null, "A4", "rapid page changes settle on the final page");
			GoToFitPage(3);
			await CloseSessionAsync(_s, activateAfter: true);
			await ActivateSessionAsync(mixedSession);
			await CheckStatusAsync(3, 1200, "A0", "closing a reading tab preserves the active tab's result");
			SetContinuousReading(false);

			foreach (var (theme, name, elementTheme) in new[]
				{ (1, "light", ElementTheme.Light), (2, "dark", ElementTheme.Dark), (3, "cool-gray", ElementTheme.Dark) })
			{
				ApplyThemeSelection(theme);
				int width = theme == 2 ? 760 : 1760;
				double scale = RootGrid.XamlRoot.RasterizationScale;
				AppWindow.Resize(new SizeInt32((int)(width * scale), (int)(780 * scale)));
				await RegionWaitAsync(() => RootGrid.ActualTheme == elementTheme && CmbTheme.SelectedIndex == theme &&
					Math.Abs(StatusBarArea.ActualWidth - width) < 40, name + " status bar layout");
				if (theme == 2)
				{
					GoToFitPage(4);
					await CheckStatusAsync(4, null, "A4", "unknown DPI fits in the narrow window");
				}
				GoToFitPage(3);
				await CheckStatusAsync(3, 1200, "A0", name + " theme at " + width);
				await CaptureDialogAsync(StatusBarArea, Path.Combine(directory, $"status-{name}.png"));
			}

			UiText.Initialize("en-US");
			RegionCheck(VectorDpiText(1200) == "Vector DPI 1200" && VectorDpiText(null) == "Vector DPI Unknown",
				"English localization includes the value and unknown status");
			UiText.Initialize("zh-CN");

			foreach (var session in _book.Sessions.ToArray())
				await CloseSessionAsync(session, activateAfter: true);
			await RegionWaitAsync(() => !_readingPlotDpi && _doc == null && _statusPlotPage == null && StVectorDpi.Text == "" &&
				StVectorDpi.Visibility == Visibility.Collapsed, "the home screen has no stale page DPI");
			RegionCheck(hashes.All(item => item.Value == Hash(item.Key)), "all probe inputs are unchanged");
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = true, Results = results, MixedPages = fixtures.Length,
				RapidNavigation = true, HomeCleared = true, English = true, InputsUnchanged = true }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString(), Results = results,
				Actual = new { Page = _page + 1, Paper = StPaperType.Text, Display = StVectorDpi.Text, Width = StatusBarArea.ActualWidth } }));
			Environment.Exit(1);
		}

		async Task CheckStatusAsync(int page, int? expected, string paper, string step)
		{
			string label = VectorDpiText(expected);
			await RegionWaitAsync(() => _page == page && PageJumpBox.Text == (page + 1).ToString() &&
				StVectorDpi.Text == label && StPaperType.Text == paper,
				$"{step}: page {page + 1} should show {paper} {label}");
			StatusBarArea.UpdateLayout();
			double start = StVectorDpi.TransformToVisual(StatusBarArea).TransformPoint(new Point()).X;
			double paperEnd = StPaperType.TransformToVisual(StatusBarArea).TransformPoint(new Point(StPaperType.ActualWidth, 0)).X;
			double toolsStart = StatusAidButtons.TransformToVisual(StatusBarArea).TransformPoint(new Point()).X;
			double dpiEnd = start + StVectorDpi.ActualWidth;
			double toolsEnd = toolsStart + StatusAidButtons.ActualWidth;
			RegionCheck(StVectorDpi.Visibility == Visibility.Visible && StVectorDpi.ActualWidth >= 50 &&
				start >= paperEnd - 1 && dpiEnd <= toolsStart + 1 && toolsEnd <= StatusBarArea.ActualWidth + 1,
				$"{step}: DPI {start:F1}–{dpiEnd:F1}, paper end {paperEnd:F1}, tools {toolsStart:F1}–{toolsEnd:F1}, status width {StatusBarArea.ActualWidth:F1}");
			results.Add(new { Step = step, Page = page + 1, Dpi = expected, Paper = paper, Display = StVectorDpi.Text,
				Rotation = _doc!.GetPageRotation(page) * 90, Width = StatusBarArea.ActualWidth, Scale = RootGrid.XamlRoot.RasterizationScale });
		}

		string Hash(string name) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, name))));
	}
}
