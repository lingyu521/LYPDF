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
		string[] shapes = ["rect", "ellipse", "polygon"];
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
			var edited = new Dictionary<string, (int Page, FillStyles Style, string Shape, double Scale, PdfPoint[] Points)>();
			for (int page = 0; page < shapes.Length; page++)
			{
				GoToFitPage(page);
				await RegionWaitAsync(() => _page == page && AnnotsHere.Count == StandardHatchMatrixStyles.Length &&
					InContentBox(ToDip(AnnotsHere[^1].Pts[0])), $"show {shapes[page]} hatch page");
				foreach (var style in StandardHatchMatrixStyles)
				{
					var mark = AnnotsHere.Single(item => item.FillStyle == style && item.Type == shapes[page]);
					RegionCheck(!mark.Locked && mark.HasFillContent && mark.FillColor == 0 && mark.HatchColor != newColor,
						$"recognize editable {mark.Type} {style} and its transparent background");
					SelectAnnot(mark);
					RegionCheck(Equals((PropHatch.SelectedItem as ComboBoxItem)?.Tag, (int)style),
						$"select the {style} pattern in properties");
					var from = mark.Type == "polygon"
						? mark.Pts.OrderByDescending(point => point.X + point.Y).First()
						: GetHandlePoints(mark)[4];
					var target = from.Offset(round == 1 ? 10 : -4, round == 1 ? 9 : -4);
					var moved = mark.Type == "polygon" ? GeomDrag.Vertex : GeomDrag.Resize;
					RegionCheck(TryBeginGeomDrag(ToDip(from)) && _geomDrag == moved && UpdateGeomDrag(ToDip(target)),
						$"resize {mark.Type} {style} with its control point");
					EndGeomDrag(ToDip(target));
					RegionCheck(mark.Pts.Any(point => Distance(point, target) < 0.01), $"apply the {style} geometry");
					PropHatchColor.SelectedItem = PropHatchColor.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, newColor));
					RegionCheck(mark.HatchColor == newColor && mark.FillStyle == style, $"apply {style} foreground color in properties");
					edited.Add(mark.Id, (page, style, mark.Type, mark.EffectiveFillScale, mark.Pts.ToArray()));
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
					mark.FillColor == 0 && mark.HatchColor == newColor && Math.Abs(mark.EffectiveFillScale - expected.Scale) < 1E-5 &&
					mark.Pts.Count == expected.Points.Length && mark.Pts.Zip(expected.Points).All(pair => Distance(pair.First, pair.Second) < 0.02);
			}), "reopen 33 markups with their IDs, geometry, pattern, colors and scale intact");
			report.Add(new { Round = round, File = copy, Markups = edited.Count, Color = newColor.ToString("X8") });
			await CloseCurrentFileAsync();
			previous = copy;
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, ProductInfo.Version, Rounds = report }));
	}
}
#endif
