#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private static readonly FillStyles[] StandardHatchMatrixStyles =
	[
		FillStyles.StandardBrick, FillStyles.DiagonalBrick, FillStyles.Horizontal, FillStyles.Vertical,
		FillStyles.Diag135, FillStyles.Hatch, FillStyles.Grid, FillStyles.Weave,
		FillStyles.StandardDots10, FillStyles.StandardDots20, FillStyles.StandardDots30
	];

	private async Task VerifyStandardHatchMatrixAsync(string directory, string log)
	{
		string previous = Path.Combine(directory, "matrix-input.pdf");
		bool editFill = Environment.GetEnvironmentVariable("LYPDF_HATCH_SCALE_PROBE") == "1";
		string[] shapes = ["rect", "ellipse", "polygon"];
		double[] percentages = [50, 137, 100, 200];
		var report = new List<object>();
		for (int round = 1; round <= 2; round++)
		{
			string copy = Path.Combine(directory, $"matrix-round-{round}.pdf");
			File.Copy(previous, copy);
			RegionCheck(await OpenPdfAsync(copy), $"open standard hatch matrix round {round}");
			SetContinuousReading(false);
			SetCursorMode(CursorMode.Select);
			SetAnnotTool(null);
			await SetContentSnapEnabledAsync(enabled: false);
			_gridSnapEnabled = false;
			uint newColor = round == 1 ? 0xff00ff00u : 0xffff00ffu;
			var edited = new Dictionary<string, (int Page, FillStyles Style, string Shape, double Scale, double Percent,
				double InputPercent, uint Foreground, uint Background, double Opacity, bool Highlight, PdfPoint[] Points)>();
			for (int page = 0; page < shapes.Length; page++)
			{
				GoToFitPage(page);
				await RegionWaitAsync(() => _page == page && AnnotsHere.Count == StandardHatchMatrixStyles.Length &&
					InContentBox(ToDip(AnnotsHere[^1].Pts[0])), $"show {shapes[page]} hatch page");
				foreach (var style in StandardHatchMatrixStyles)
				{
					var mark = AnnotsHere.Single(item => item.FillStyle == style && item.Type == shapes[page]);
					RegionCheck(!mark.Locked && (editFill || mark.HatchColor != newColor && mark.HasFillContent && mark.FillColor == 0),
						$"recognize editable {mark.Type} {style} and its fill settings");
					SelectAnnot(mark);
					RegionCheck(Equals((PropHatch.SelectedItem as ComboBoxItem)?.Tag, (int)style),
						$"select the {style} pattern in properties");
					RegionCheck(PropFillScale.Visibility == Microsoft.UI.Xaml.Visibility.Visible &&
						PropFillScale.Value == Math.Round(100 * mark.FillScaleRatio, 2), $"read the {style} percentage in properties");
					double inputPercent = PropFillScale.Value;
					uint foreground = editFill && style is (FillStyles.Horizontal or FillStyles.StandardDots20) ? mark.HatchColor : newColor;
					var from = mark.Type == "polygon"
						? mark.Pts.OrderByDescending(point => point.X + point.Y).First()
						: GetHandlePoints(mark)[4];
					var target = from.Offset(round == 1 ? 10 : -4, round == 1 ? 9 : -4);
					var moved = mark.Type == "polygon" ? GeomDrag.Vertex : GeomDrag.Resize;
					RegionCheck(TryBeginGeomDrag(ToDip(from)) && _geomDrag == moved && UpdateGeomDrag(ToDip(target)),
						$"resize {mark.Type} {style} with its control point");
					EndGeomDrag(ToDip(target));
					RegionCheck(mark.Pts.Any(point => Distance(point, target) < 0.01), $"apply the {style} geometry");
					if (mark.HatchColor != foreground)
						PropHatchColor.SelectedItem = PropHatchColor.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, foreground));
					RegionCheck(mark.HatchColor == foreground && mark.FillStyle == style, $"apply {style} foreground color in properties");
					if (editFill)
					{
						int index = Array.IndexOf(StandardHatchMatrixStyles, style);
						double percent = percentages[(index + page + round - 1) % percentages.Length];
						double opacity = index % 4 == 0 && round == 1 ? 0 : round == 1 ? 65 : 42;
						uint background = index % 2 == 0 ? 0xffffff00u : 0u;
						bool highlight = (index + round) % 2 == 0;
						PropFillScale.Value = percent == 137 ? 137.25 : percent;
						PropFillOpacity.Value = opacity;
						uint backgroundTag = background == 0 ? NoFillSentinel : background;
						PropFillColor.SelectedItem = PropFillColor.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, backgroundTag));
						PropFillHighlight.IsChecked = highlight;
						RegionCheck(Math.Abs(mark.FillScaleRatio * 100 - percent) < 1E-6 &&
							Math.Abs(mark.FillOpacity * 100 - opacity) < 1E-6 && mark.FillColor == background && mark.IsFillHighlight == highlight,
							$"apply percentage, background, opacity and highlighting to {style}");
						if (round == 1 && page == 0 && style == FillStyles.Horizontal)
						{
							foreach (FillStyles pattern in new[] { FillStyles.Vertical, FillStyles.Horizontal })
							{
								PropHatch.SelectedItem = PropHatch.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, (int)pattern));
								RegionCheck(mark.FillStyle == pattern && Math.Abs(mark.FillScaleRatio * 100 - percent) < 1E-6 &&
									mark.DefaultFillScale == 1, $"changing to {pattern} retains the percentage and uses its 100% spacing");
							}
						}
					}
					edited.Add(mark.Id, (page, style, mark.Type, mark.EffectiveFillScale, mark.FillScaleRatio * 100,
						inputPercent, foreground, mark.FillColor, mark.FillOpacity, mark.IsFillHighlight, mark.Pts.ToArray()));
				}
			}
			SelectAnnot(null);
			RegionCheck(await SaveCurrentPdfAsync(), $"save all standard hatches for round {round}");
			await CloseCurrentFileAsync();
			RegionCheck(await OpenPdfAsync(copy), $"reopen standard hatch matrix round {round}");
			RegionCheck(edited.Count == 33 && edited.All(entry =>
			{
				var expected = entry.Value;
				var mark = _s.AnnotsByPage[expected.Page].SingleOrDefault(item => item.Id == entry.Key);
				return mark != null && mark.Type == expected.Shape && mark.FillStyle == expected.Style &&
					mark.FillColor == expected.Background && mark.HatchColor == expected.Foreground && mark.IsFillHighlight == expected.Highlight &&
					Math.Abs(mark.FillOpacity - expected.Opacity) < 1E-5 && Math.Abs(mark.EffectiveFillScale - expected.Scale) < 1E-5 &&
					Math.Abs(mark.FillScaleRatio * 100 - expected.Percent) < 1E-4 &&
					mark.Pts.Count == expected.Points.Length && mark.Pts.Zip(expected.Points).All(pair => Distance(pair.First, pair.Second) < 0.02);
			}), "reopen 33 markups with their IDs, geometry, pattern, colors and scale intact");
			report.Add(new { Round = round, File = copy, Markups = edited.Count, Color = newColor.ToString("X8"), FillControls = editFill,
				Styles = edited.Select(entry => new { Id = entry.Key, entry.Value.Page, entry.Value.Style,
					entry.Value.Shape, entry.Value.Percent, entry.Value.InputPercent, entry.Value.Foreground,
					entry.Value.Background, entry.Value.Opacity, entry.Value.Highlight }) });
			await CloseCurrentFileAsync();
			previous = copy;
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, ProductInfo.Version, Rounds = report }));
	}
}
#endif
