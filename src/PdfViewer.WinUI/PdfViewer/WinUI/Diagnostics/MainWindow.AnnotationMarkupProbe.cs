using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunAnnotationMarkupProbeAsync(string directory)
	{
		string proofPath = Path.Combine(directory, "annotation-markup.json");
		string working = Path.Combine(directory, "annotation-markup.pdf");
		string original = Path.Combine(directory, "annotation-markup-original.pdf");
		try
		{
			RegionCheck(_doc?.FilePath == working && _doc.PageCount == 2, "working copy of the two-page markup fixture");
			byte[] originalHash = SHA256.HashData(File.ReadAllBytes(original));
			SetContinuousReading(false);
			SetCursorMode(CursorMode.Select);
			GoToFitPage(0);
			await EnsureTextSnapshotAsync();
			await RegionWaitAsync(() => _textSnap is { Count: > 0 } && _doc?.LoadedExternalAnnotations?.Count == 1,
				"real PDF text and external annotation inventory");

			var buttons = new[] { TglAnnotHighlight, TglAnnotUnderline, TglAnnotStrikeout, TglAnnotSquiggly };
			int[] angles = [0, 30, 45, 90, 180, 270];
			var marked = new List<(int Angle, AnnotSpec Spec)>();
			foreach (int angle in angles)
			{
				for (int kind = 0; kind < buttons.Length; kind++)
				{
					string name = $"M{kind}{angle:D3}LABEL";
					var snapshot = _textSnap!;
					var range = MarkupRange(snapshot, name);
					int count = AnnotsHere.Count;
					if (kind == 0 && angle == 90)
					{
						ClearSelection();
						SetAnnotTool("highlight");
						await EnsureTextSnapshotAsync();
						var boxes = _textSnap!.RectsTopLeft(range.Start, range.Length);
						AnnotPointerPressed(Center(boxes[0]));
						AnnotPointerMoved(Center(boxes[^1]));
						AnnotPointerReleased(Center(boxes[^1]));
						RegionCheck(_annotTool == null && _lastAnnotationDrawingCommand == null,
							"highlight stroke does not stay active or repeat with Enter");
					}
					else
					{
						_textSel[_page] = range;
						AnnotTool_Click(buttons[kind], new RoutedEventArgs());
					}
					RegionCheck(AnnotsHere.Count == count + 1, $"real toolbar created {name}");
					var spec = AnnotsHere[^1];
					spec.Note = name;
					VerifyDirection(spec, angle);
					marked.Add((angle, spec));

					if (kind == 0)
					{
						RegionCheck(CheckHighlightRendering(spec) == null, "highlight is filled without an outline");
						if (angle is 30 or 45)
							RegionCheck(RenderedHighlightBands(spec.Id).All(item => item is Microsoft.UI.Xaml.Shapes.Polygon),
								"oblique highlight draws a polygon");
						_textSel[_page] = range;
						AnnotTool_Click(TglAnnotHighlight, new RoutedEventArgs());
						RegionCheck(AnnotsHere.Count == count + 1, "same text is not highlighted twice");
					}
				}
			}
			var reference = TextMarkupOrientation.Bands(marked.First(item => item.Angle == 30 && item.Spec.Type == "highlight").Spec).Single();
			var frame = reference.Quad;
			var left = TextMarkupBand.FromQuad(new(frame.TopStart, frame.Point(0.55, 0), frame.BottomStart), 30);
			var remainder = TextMarkupOrientation.ExcludeCovered([reference], [left]).Single();
			RegionCheck(MeasurementGeometry.Distance(remainder.Quad.TopStart, frame.Point(0.55, 0)) < 0.001,
				"partially highlighted selections only add fresh coverage");

			foreach (string type in new[] { "rect", "ellipse", "polygon", "cloud" })
			{
				AnnotSpec shape = type == "polygon"
					? new AnnotSpec { Type = "polygon", Pts = [new(10, 10), new(30, 10), new(20, 30)] }
					: BuildSpec(type, new PdfPoint(12, 12), new PdfPoint(60, 55))!;
				if (type == "polygon")
					ApplyAnnoDefault(shape);
				var preset = AnnoDefaultStore.Get(shape.Type);
				RegionCheck(shape.IsFillHighlight == (preset is { UseSavedFillHighlight: true, IsFillHighlight: true }),
					$"{type} uses the new default and an explicit override");
			}
			var square = BuildSpec("rect", new PdfPoint(12, 15), new PdfPoint(85, 66))!;
			square.Note = "discussion root";
			square.Created = new DateTime(2026, 4, 10, 9, 25, 0);
			CommitSpec(square);
			SelectAnnot(square);
			SelectPanelTab(3);
			RefreshPropPanel();
			RootGrid.UpdateLayout();
			await RegionWaitAsync(() => PropGeoX.IsLoaded && PropGeoY.IsLoaded && AnnoPropsBlock.Visibility == Visibility.Visible,
				$"coordinates visible after selecting Properties (props {AnnoPropsBlock.Visibility}, host {PropPanelHost.Visibility})");
			RegionCheck(!HasDescendantNamed(PropPanelHost, "PropInfoType") && !HasDescendantNamed(PropPanelHost, "PropInfoCreated") &&
				!HasDescendantNamed(PropPanelHost, "PropInfoPage") && !HasDescendantNamed(PropPanelHost, "PropInfoCount") &&
				!HasDescendantNamed(PropPanelHost, "AnnotList"), "property panel displays coordinates and editing controls");
			var ownedRow = _allAnnotationRows.Single(row => row.Spec.Id == square.Id);
			var externalRow = _allAnnotationRows.Single(row => row.External != null);
			RegionCheck(ownedRow.CreatedText == "2026-04-10 09:25" && !string.IsNullOrEmpty(ownedRow.KindText) &&
				externalRow.Created is { } externalTime && externalTime.ToUniversalTime() == new DateTime(2025, 2, 3, 7, 4, 5, DateTimeKind.Utc),
				"creation time and type in the full annotation table, including a PDF timezone");
			RegionCheck(_annotationSortFields.Values.Contains(AnnotationSortField.Created) &&
				CompareAnnotationRows(ownedRow, externalRow, AnnotationSortField.Created, global::WinUI.TableView.SortDirection.Ascending) > 0 &&
				CompareAnnotationRows(ownedRow, externalRow, AnnotationSortField.Created, global::WinUI.TableView.SortDirection.Descending) < 0,
				"creation time sortable in chronological order");

			var reply = new AnnotSpec { Type = "reply", ParentId = square.Id, Text = "delete this reply", Pts = [square.Pts[0]] };
			var nested = new AnnotSpec { Type = "reply", ParentId = reply.Id, Text = "retain nested reply", Pts = [square.Pts[0]] };
			var sibling = new AnnotSpec { Type = "reply", ParentId = square.Id, Text = "retain sibling reply", Pts = [square.Pts[0]] };
			AnnotsHere.AddRange([reply, nested, sibling]);
			AfterAnnotChange();
			RegionCheck(await SaveCurrentPdfAsync(), "persist the original thread");
			File.Copy(working, Path.Combine(directory, "annotation-markup-before-delete.pdf"));
			square = AnnotsHere.Single(item => item.Id == square.Id);
			var discussion = ShowAnnotationDiscussionAsync(square, _page);
			await RegionWaitAsync(() => _annotationDiscussionDialog is { } open && TypographyVisuals(open).OfType<Button>()
				.Any(button => Equals(button.Tag, reply.Id) && button.IsLoaded), "discussion shows a delete action on each reply");
			var button = TypographyVisuals(_annotationDiscussionDialog!).OfType<Button>().Single(item => Equals(item.Tag, reply.Id));
			RegionCheck(button.IsEnabled && Equals(button.Content, UiText.L("删除回复")), "delete only the selected reply");
			InvokeRegionButton(button);
			await RegionWaitAsync(() => AnnotsHere.All(item => item.Id != reply.Id) &&
				_allAnnotationRows.Any(row => row.Spec.Id == square.Id && row.ReplyCount == 2), "deleted reply and live count");
			RegionCheck(AnnotsHere.Single(item => item.Id == nested.Id).ParentId == square.Id &&
				AnnotsHere.Any(item => item.Id == sibling.Id), "other replies are retained and the nested reply is reattached");
			_annotationDiscussionDialog!.Hide();
			await discussion;
			await _undo.UndoAsync();
			RegionCheck(AnnotsHere.Any(item => item.Id == reply.Id) &&
				AnnotsHere.Single(item => item.Id == nested.Id).ParentId == reply.Id, "undo restores the reply and original relationship");
			await _undo.RedoAsync();
			RegionCheck(AnnotsHere.All(item => item.Id != reply.Id), "redo deletes the reply");

			string imagePath = Path.Combine(directory, "annotation-markup-image.png");
			_customStampTemplate = await ReadCustomStampFileAsync(imagePath, 0, 72, "Insert image");
			_customStampTemplate.IsImageAnnotation = true;
			var image = StampAt(new PdfPoint(230, 1090))!;
			CommitSpec(image);
			var package = new DataPackage();
			package.SetBitmap(RandomAccessStreamReference.CreateFromFile(await StorageFile.GetFileFromPathAsync(imagePath)));
			RegionCheck(await PasteClipboardImageAsync(_s, _page, new PdfPoint(540, 1100), package.GetView()),
				"paste image through the clipboard format reader");
			var pasted = AnnotsHere[^1];
			foreach (var item in new[] { image, pasted })
				RegionCheck(item.IsImageAnnotation && item.ImageOutline && item.Color == 0xFFFF007F &&
					Math.Abs(item.Thickness * 25.4 / 72 - 0.3) < 1e-6, "inserted and pasted images default to ACI 230 outline 0.3 mm");
			BeginImageLeader(image);
			var arrowPoint = new PdfPoint(117, 1090);
			UpdateImageLeaderPreview(ToDip(arrowPoint));
			RegionCheck(CommitImageLeader(ToDip(arrowPoint)), "create an image leader with the interactive entry point");
			var leader = AnnotsHere.Single(item => item.Type == "polyline" && item.GroupId == image.GroupId);
			RegionCheck(image.GroupId != null && leader.Color == 0xFFFF007F &&
				Math.Abs(leader.Thickness * 25.4 / 72 - 0.3) < 1e-6 && leader.Arrow == ArrowStyles.Filled30,
				"image leader colour, width, arrow and grouping");

			GoToFitPage(1);
			await EnsureTextSnapshotAsync();
			RegionCheck(_doc!.GetPageRotation(_page) == 1, "page has a native 90 degree rotation");
			_textSel[_page] = MarkupRange(_textSnap!, "M1030LABEL");
			AnnotTool_Click(TglAnnotUnderline, new RoutedEventArgs());
			var rotatedPageMark = AnnotsHere.Single();
			rotatedPageMark.Note = "page-rotated";
			VerifyDirection(rotatedPageMark, 30);
			RegionCheck(await SaveCurrentPdfAsync(), "save markup, deletion and images");
			await CloseSessionAsync(_s, activateAfter: true);
			RegionCheck(await OpenPdfAsync(working), "reopen written PDF");
			GoToFitPage(0);
			foreach (var (angle, spec) in marked)
				VerifyDirection(AnnotsHere.Single(item => item.Id == spec.Id), angle);
			RegionCheck(AnnotsHere.All(item => item.Id != reply.Id) &&
				AnnotsHere.Single(item => item.Id == nested.Id).ParentId == square.Id &&
				AnnotsHere.Single(item => item.Id == sibling.Id).ParentId == square.Id, "reply deletion survives reopening");
			RegionCheck(AnnotsHere.Single(item => item.Id == pasted.Id).ImageOutline &&
				AnnotsHere.Single(item => item.Id == leader.Id).Arrow == ArrowStyles.Filled30, "saved outline and leader are editable");
			RegionCheck(AnnotsOnPage(1).Single().Id == rotatedPageMark.Id, "rotated-page markup survives reopening");
			RegionCheck(SHA256.HashData(File.ReadAllBytes(original)).SequenceEqual(originalHash), "original source was preserved");

			await VerifyMarkupIconsAsync(directory);
			var toolbarIcons = await VerifyTechnicalToolbarIconsAsync();
			File.WriteAllText(proofPath, JsonSerializer.Serialize(new { Passed = true, MarkupAngles = angles, ToolCount = buttons.Length,
				MarkupCount = marked.Count + 1, DuplicateSuppressed = true, PartialOverlapClipped = true, CreationColumn = true,
				CoordinatePanel = true, ReplyDeleteUndoRedo = true, RepliesPreserved = true, FillHighlightDefault = true,
				ImageOutlineDefault = true, ImageLeaderDefault = true, DarkAndLightIcons = true, FluorescentHighlight = true,
				TechnicalToolbarIcons = toolbarIcons, OriginalPreserved = true }));
			FinishSelfTest(null);
		}
		catch (Exception ex)
		{
			_annotationDiscussionDialog?.Hide();
			File.WriteAllText(proofPath, JsonSerializer.Serialize(new { Passed = false, Error = ex.ToString() }));
			FinishSelfTest(ex.ToString());
		}

		static (double X, double Y) Center(PdfRect rect) => (rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
		static (int Start, int Length) MarkupRange(PdfTextSnapshot snapshot, string name)
		{
			string characters = snapshot.RawChars(0, snapshot.Count);
			int index = characters.IndexOf(name, StringComparison.Ordinal);
			RegionCheck(index >= 0, "text layer contains " + name);
			return (index, name.Length);
		}
		static void VerifyDirection(AnnotSpec spec, int expected)
		{
			var bands = TextMarkupOrientation.Bands(spec).ToArray();
			RegionCheck(bands.Length > 0, "text markup keeps its band");
			foreach (var band in bands)
			{
				var edge = band.Quad;
				double actual = Math.Atan2(edge.TopEnd.Y - edge.TopStart.Y, edge.TopEnd.X - edge.TopStart.X) * 180 / Math.PI;
				RegionCheck(Math.Abs(Math.IEEERemainder(actual - expected, 360)) < 0.3,
					$"{spec.Type} follows text at {expected} degrees (actual {actual:F2})");
			}
		}
	}

	private async Task<IReadOnlyList<object>> VerifyTechnicalToolbarIconsAsync()
	{
		var buttons = MeasurementIconTargets().Select(target => target.Button).Where(button => button != BtnMeasureScale)
			.Concat(new ButtonBase[] { BtnDrawingTemplate, BtnDrawingDirectory, BtnDrawingRename, BtnReviewSplit, BtnReviewLens, BtnReviewOverlay, BtnLayerOn, BtnLayerOff, BtnLayerHide, BtnLayerIsolate, BtnLayerTint, BtnConvertShx, BtnCleanShx }).ToArray();
		var proof = new List<object>();
		foreach ((int selection, ElementTheme theme) in new[] { (2, ElementTheme.Dark), (1, ElementTheme.Light), (3, ElementTheme.Dark) })
		{
			ApplyThemeSelection(selection);
			await RegionWaitAsync(() => RootGrid.ActualTheme == theme, "test theme is active");
			await ApplyMeasurementIconsAsync();
			await ApplyReviewedButtonIconsAsync();
			var icons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
				HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
			var images = new List<(string Name, Image Image)>();
			foreach (var button in buttons)
			{
				RegionCheck(button is not ToggleButton { IsChecked: true } && button.Content is Image { Source: not null },
					"unselected toolbar icon is populated: " + button.Name);
				var image = new Image { Width = 24, Height = 24, Source = ((Image)button.Content).Source };
				icons.Children.Add(image);
				images.Add((button.Name, image));
			}
			Canvas.SetZIndex(icons, 95);
			RootGrid.Children.Add(icons);
			try
			{
				RootGrid.UpdateLayout();
				await Task.Delay(120);
				var colors = new Dictionary<string, double>();
				foreach (var (name, image) in images)
				{
					var display = new RenderTargetBitmap();
					await display.RenderAsync(image);
					byte[] pixels = (await display.GetPixelsAsync()).ToArray();
					double? luminance = null;
					int maxAlpha = 0;
					for (int offset = 0; offset + 3 < pixels.Length; offset += 4)
					{
						int alpha = pixels[offset + 3];
						if (alpha <= maxAlpha)
							continue;
						maxAlpha = alpha;
						luminance = (pixels[offset + 2] * .299 + pixels[offset + 1] * .587 + pixels[offset] * .114) * 255 / alpha;
					}
					RegionCheck(maxAlpha > 140 && (theme == ElementTheme.Light ? luminance < 100 : luminance > 175),
						$"{name} matches {theme} palette (brightness={luminance}, alpha={maxAlpha})");
					colors[name] = Math.Round(luminance!.Value);
				}
				proof.Add(new { Theme = selection, StrokeLuminance = colors });
			}
			finally
			{
				RootGrid.Children.Remove(icons);
			}
		}
		return proof;
	}

	private async Task VerifyMarkupIconsAsync(string directory)
	{
		var icons = new[] { "ColorProcess", "RegionColorWithin", "RegionColorTouching", "Flatten", "Underline", "Squiggly", "Highlight" };
		foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
		{
			var dark = theme == ElementTheme.Dark;
			var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Padding = new Thickness(14),
				HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
				Background = new SolidColorBrush(dark ? Colors.DimGray : Colors.White), RequestedTheme = theme };
			var elements = new List<Image>();
			foreach (string icon in icons)
			{
				var image = await Icons.CreateAsync(icon, 32, dark ? Colors.White : Colors.Black);
				RegionCheck(image != null, icon + " loads as SVG");
				elements.Add(image!);
				panel.Children.Add(image!);
			}
			if (RootGrid.RowDefinitions.Count > 1)
				Grid.SetRowSpan(panel, RootGrid.RowDefinitions.Count);
			if (RootGrid.ColumnDefinitions.Count > 1)
				Grid.SetColumnSpan(panel, RootGrid.ColumnDefinitions.Count);
			Canvas.SetZIndex(panel, 99);
			RootGrid.Children.Add(panel);
			try
			{
				RootGrid.UpdateLayout();
				await Task.Delay(100);
				var display = new RenderTargetBitmap();
				await display.RenderAsync(panel);
				byte[] pixels = (await display.GetPixelsAsync()).ToArray();
				RegionCheck(HasColor(0xE8, 0x49, 0x44) && HasColor(0x27, 0x9E, 0x61) && HasColor(0x31, 0x78, 0xE2) &&
					HasColor(0xAE, 0x32, 0x2A) && HasColor(0xD4, 0xF5, 0x00),
					"RGB, flatten and fluorescent highlight colors are visibly rendered");
				using var output = File.Create(Path.Combine(directory, $"icons-{theme}.png"));
				using var stream = output.AsRandomAccessStream();
				var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
				encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
					(uint)display.PixelWidth, (uint)display.PixelHeight, 96, 96, pixels);
				await encoder.FlushAsync();

				bool HasColor(int red, int green, int blue)
				{
					for (int offset = 0; offset + 3 < pixels.Length; offset += 4)
					{
						if (pixels[offset + 3] > 200 && Math.Abs(pixels[offset] - blue) <= 6 &&
							Math.Abs(pixels[offset + 1] - green) <= 6 && Math.Abs(pixels[offset + 2] - red) <= 6)
							return true;
					}
					return false;
				}
			}
			finally
			{
				RootGrid.Children.Remove(panel);
			}
		}
	}
}

