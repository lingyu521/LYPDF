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
	private async Task VerifyCustomHatchMatrixAsync(string directory, string log)
	{
		string previous = Path.Combine(directory, "custom-input.pdf");
		int expectedCount = int.Parse(File.ReadAllText(Path.Combine(directory, "count.txt")));
		bool editScale = Environment.GetEnvironmentVariable("LYPDF_HATCH_SCALE_PROBE") == "1";
		var report = new List<object>();
		for (int round = 1; round <= 2; round++)
		{
			string copy = Path.Combine(directory, $"custom-round-{round}.pdf");
			File.Copy(previous, copy);
			RegionCheck(await OpenPdfAsync(copy), $"open custom hatches round {round}");
			SetContinuousReading(false);
			SetCursorMode(CursorMode.Select);
			SetAnnotTool(null);
			await SetContentSnapEnabledAsync(enabled: false);
			_gridSnapEnabled = false;
			uint newColor = round == 1 ? 0xff00ff00u : 0xffff00ffu;
			var edited = new Dictionary<string, (int Page, string Shape, string Pattern, double Scale, double Percent, PdfPoint[] Points)>();
			int[] pages = _s.AnnotsByPage.Keys.Order().ToArray();
			RegionCheck(_s.AnnotsByPage.Values.Sum(items => items.Count) == expectedCount,
				$"recognize {expectedCount} editable marks, got {_s.AnnotsByPage.Values.Sum(items => items.Count)}");
			foreach (int page in pages)
			{
				GoToFitPage(page);
				await RegionWaitAsync(() => _page == page && AnnotsHere.Count > 0 &&
					InContentBox(ToDip(AnnotsHere[^1].Pts[0])), $"show custom hatch page {page + 1}");
				foreach (var mark in AnnotsHere.ToArray())
				{
					string pattern = PatternKey(mark);
					RegionCheck(!mark.Locked && mark.HasFillContent && mark.HatchColor != newColor &&
						(mark.ExternalPattern?.PdfCell != null || mark.FillStyle is FillStyles.Cross or FillStyles.Concrete or
							FillStyles.Reinforced or FillStyles.Earth or FillStyles.Sand),
						$"recognize editable {mark.Type} {pattern}");
					SelectAnnot(mark);
					object? displayedPattern = (PropHatch.SelectedItem as ComboBoxItem)?.Tag;
					RegionCheck(Equals(displayedPattern, (object?)mark.ExternalPattern ?? (int)mark.FillStyle),
						$"show the {pattern} pattern in properties");
					RegionCheck(PropFillScale.Visibility == Microsoft.UI.Xaml.Visibility.Visible &&
						PropFillScale.Value == Math.Round(100 * mark.FillScaleRatio, 2), $"read the {pattern} percentage in properties");
					var from = mark.Type == "polygon"
						? mark.Pts.OrderByDescending(point => point.X + point.Y).First()
						: GetHandlePoints(mark)[4];
					var target = from.Offset(round == 1 ? 10 : -4, round == 1 ? 9 : -4);
					var moved = mark.Type == "polygon" ? GeomDrag.Vertex : GeomDrag.Resize;
					RegionCheck(TryBeginGeomDrag(ToDip(from)) && _geomDrag == moved && UpdateGeomDrag(ToDip(target)),
						$"move the control point of {mark.Type} {pattern}");
					EndGeomDrag(ToDip(target));
					RegionCheck(mark.Pts.Any(point => Distance(point, target) < 0.02), $"resize {pattern}");
					PropHatchColor.SelectedItem = PropHatchColor.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, newColor));
					RegionCheck(mark.HatchColor == newColor && PatternKey(mark) == pattern, $"recolor {pattern}");
					if (editScale)
					{
						double percent = round == 1 ? 137 : 175;
						PropFillScale.Value = percent;
						RegionCheck(Math.Abs(mark.FillScaleRatio * 100 - percent) < 1E-6, $"scale {pattern} to {percent}%");
					}
					edited.Add(mark.Id, (page, mark.Type, pattern, mark.EffectiveFillScale, mark.FillScaleRatio * 100, mark.Pts.ToArray()));
				}
			}
			SelectAnnot(null);
			RegionCheck(await SaveCurrentPdfAsync(), $"save custom tiles round {round}");
			await CloseCurrentFileAsync();
			RegionCheck(await OpenPdfAsync(copy), $"reopen custom tiles round {round}");
			RegionCheck(edited.Count == expectedCount && edited.All(entry =>
			{
				var expected = entry.Value;
				return _s.AnnotsByPage[expected.Page].SingleOrDefault(item => item.Id == entry.Key) is { } mark &&
					mark.Type == expected.Shape && PatternKey(mark) == expected.Pattern &&
					mark.HatchColor == newColor && Math.Abs(mark.EffectiveFillScale - expected.Scale) < 1E-5 &&
					Math.Abs(mark.FillScaleRatio * 100 - expected.Percent) < 1E-4 &&
					mark.Pts.Count == expected.Points.Length &&
					mark.Pts.Zip(expected.Points).All(pair => Distance(pair.First, pair.Second) < 0.02);
			}), "reopen the editable shapes, IDs, tile identities, scale, colors and geometry");
			var (data, omitted) = RevuHatchSet.Create(_s.AnnotsByPage.Values.SelectMany(items => items));
			File.WriteAllBytes(Path.Combine(directory, $"hatches-round-{round}.bhx"), data);
			report.Add(new { Round = round, File = copy, Markups = edited.Count, Omitted = omitted, ScaleEdited = editScale,
				Color = newColor.ToString("X8"), Patterns = edited.Values.Select(item => item.Pattern).Distinct().ToArray() });
			await CloseCurrentFileAsync();
			previous = copy;
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, ProductInfo.Version, Rounds = report }));

		static string PatternKey(AnnotSpec mark) => mark.ExternalPattern is { } embedded
			? $"{embedded.Name} {embedded.Id}" : mark.FillStyle.ToString();
	}
}
#endif
