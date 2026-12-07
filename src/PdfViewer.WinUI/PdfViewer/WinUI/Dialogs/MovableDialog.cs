using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Localization;
using Windows.Foundation;

namespace PdfViewer.WinUI.Dialogs;

internal static class MovableDialog
{
	[Flags]
	internal enum ResizeEdges
	{
		None = 0,
		Left = 1,
		Top = 2,
		Right = 4,
		Bottom = 8
	}

	private sealed class DragHandle : Grid
	{
		internal DragHandle()
		{
			Background = new SolidColorBrush(Colors.Transparent);
			ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeAll);
		}
	}

	private sealed class ResizeHandle : Grid
	{
		internal ResizeHandle(ResizeEdges edges)
		{
			Background = new SolidColorBrush(Colors.Transparent);
			bool flag = (edges & (ResizeEdges.Left | ResizeEdges.Right)) != 0;
			bool flag2 = (edges & (ResizeEdges.Top | ResizeEdges.Bottom)) != 0;
			ProtectedCursor = InputSystemCursor.Create((!(flag & flag2)) ? (flag ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth) : ((edges == (ResizeEdges.Left | ResizeEdges.Top) || edges == (ResizeEdges.Right | ResizeEdges.Bottom)) ? InputSystemCursorShape.SizeNorthwestSoutheast : InputSystemCursorShape.SizeNortheastSouthwest));
		}
	}

	internal sealed class DragState(ContentDialog dialog, FrameworkElement header, Border captionPalette)
	{
		private readonly List<FrameworkElement> _handles = new List<FrameworkElement>();

		private Point? _start;

		private ResizeEdges _edges;

		private Rect _bounds;

		private Point _translation;

		private TranslateTransform? _offset;

		private TransformGroup? _transforms;

		private ContentControl? _title;

		private ContentPresenter? _content;

		private Grid? _resizeLayer;

		private XamlRoot? _observedRoot;

		private Size? _userSize;

		private double _minWidth = 320.0;

		private double _minHeight = 184.0;

		private double _chromeWidth = 48.0;

		private double _chromeHeight = 150.0;

		private bool _applyingSize;

		internal bool WindowHosted { get; set; }

		internal FrameworkElement Header => header;

		internal Border CaptionPalette => captionPalette;

		internal void ApplyTheme(UiThemePalette theme)
		{
			captionPalette.Background = theme.Brush("HeaderBg");
			captionPalette.BorderBrush = theme.Brush("HeaderFg");
		}

		internal FrameworkElement? Surface { get; private set; }

		internal bool Dragging => _start.HasValue;

		internal bool Resizing
		{
			get
			{
				if (Dragging)
				{
					return _edges != ResizeEdges.None;
				}
				return false;
			}
		}

		internal bool HasUserSize { get; private set; }

		internal int PresentationUpdates { get; private set; }

		internal int PointerResizeStarts { get; private set; }

		internal int PointerResizeMoves { get; private set; }

		internal IReadOnlyList<FrameworkElement> ResizeHandles => _handles;

		internal Size MaximumSize => new Size(Math.Max(1.0, dialog.XamlRoot?.Size.Width ?? 900.0), Math.Max(1.0, dialog.XamlRoot?.Size.Height ?? 700.0));

		internal Size MinimumSize => new Size(Math.Min(_minWidth, MaximumSize.Width), Math.Min(_minHeight, MaximumSize.Height));

		internal Point Offset => new Point(_offset?.X ?? 0.0, _offset?.Y ?? 0.0);

		internal Rect Bounds => Surface?.TransformToVisual(null).TransformBounds(new Rect(0.0, 0.0, Surface.ActualWidth, Surface.ActualHeight)) ?? default(Rect);

		private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
		{
			yield return root;
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
			{
				foreach (DependencyObject item in Descendants(VisualTreeHelper.GetChild(root, i)))
				{
					yield return item;
				}
			}
		}

		internal void Attach()
		{
			PresentationUpdates++;
			FrameworkElement surface = Surface;
			if ((object)surface == null || !surface.IsLoaded)
			{
				FrameworkElement frameworkElement = Descendants(dialog).OfType<FrameworkElement>().FirstOrDefault((FrameworkElement e) => e.Name == "BackgroundElement");
				if (frameworkElement != null && (object)frameworkElement != Surface)
				{
					Surface = frameworkElement;
					if ((object)frameworkElement.RenderTransform == _transforms && _offset != null)
					{
						_offset.X = 0.0;
						_offset.Y = 0.0;
					}
					else
					{
						TransformGroup transformGroup = new TransformGroup();
						Transform renderTransform = frameworkElement.RenderTransform;
						if ((object)renderTransform != null)
						{
							transformGroup.Children.Add(renderTransform);
						}
						_offset = new TranslateTransform();
						transformGroup.Children.Add(_offset);
						_transforms = transformGroup;
						frameworkElement.RenderTransform = transformGroup;
					}
					if (!WindowHosted)
					{
						AddResizeHandles();
					}
				}
			}
			ContentControl title = _title;
			if ((object)title == null || !title.IsLoaded)
			{
				_title = Descendants(dialog).OfType<ContentControl>().FirstOrDefault((ContentControl e) => e.Name == "Title");
			}
			ContentControl title2 = _title;
			if ((object)title2 != null)
			{
				if (title2.HorizontalAlignment != HorizontalAlignment.Stretch)
				{
					title2.HorizontalAlignment = HorizontalAlignment.Stretch;
				}
				if (title2.HorizontalContentAlignment != HorizontalAlignment.Stretch)
				{
					title2.HorizontalContentAlignment = HorizontalAlignment.Stretch;
				}
				AttachCaptionLayout(title2);
			}
			ContentPresenter content = _content;
			if ((object)content == null || !content.IsLoaded)
			{
				_content = Descendants(dialog).OfType<ContentPresenter>().FirstOrDefault((ContentPresenter e) => e.Name == "Content" && e.Content == dialog.Content);
			}
			if (_observedRoot == null)
			{
				XamlRoot xamlRoot = dialog.XamlRoot;
				if ((object)xamlRoot != null)
				{
					_observedRoot = xamlRoot;
					xamlRoot.Changed += RootChanged;
				}
			}
			if (!HasUserSize)
			{
				return;
			}
			Size? userSize = _userSize;
			if (!userSize.HasValue)
			{
				return;
			}
			Size valueOrDefault = userSize.GetValueOrDefault();
			if (_applyingSize)
			{
				return;
			}
			if (dialog.Content is FrameworkElement { IsLoaded: not false } frameworkElement2)
			{
				Button[] array = (from b in Descendants(dialog).OfType<Button>().Where((Button b) =>
					{
						switch (b.Name)
						{
						case "PrimaryButton":
						case "SecondaryButton":
						case "CloseButton":
							return true;
						default:
							return false;
						}
					})
					where b.Visibility == Visibility.Visible && b.ActualHeight > 0.0
					select b).ToArray();
				if (array.Length != 0)
				{
					double y = frameworkElement2.TransformToVisual(Surface).TransformPoint(default).Y;
					double num = array.Min((Button b) => b.TransformToVisual(Surface).TransformPoint(default).Y) - 16.0;
					content = _content;
					if ((object)content != null && content.IsLoaded && content.ActualHeight > 0.0)
					{
						num = Math.Min(num, _content.TransformToVisual(Surface).TransformBounds(new Rect(0.0, 0.0, _content.ActualWidth, _content.ActualHeight)).Bottom);
					}
					double num2 = Surface.ActualHeight - Math.Max(0.0, num - y);
					if (double.IsFinite(num2) && num2 >= 64.0 && num2 <= Surface.ActualHeight)
					{
						_chromeHeight = num2;
					}
				}
			}
			if (dialog.Content is FrameworkElement element)
			{
				double num3 = RequiredHeight(element, root: true) + _chromeHeight;
				if (double.IsFinite(num3) && num3 > _minHeight + 0.5)
				{
					_minHeight = num3;
				}
			}
			ApplySize(valueOrDefault.Width, valueOrDefault.Height);
		}

		private static void AttachCaptionLayout(ContentControl title)
		{
			if (!(VisualTreeHelper.GetParent(title) is Grid grid) || !grid.Children.OfType<ContentPresenter>().Any((ContentPresenter p) => p.Name == "Content"))
			{
				return;
			}
			double num = 0.0;
			double num2 = 0.0;
			DependencyObject dependencyObject = grid;
			while (dependencyObject != null)
			{
				if (dependencyObject is Grid { Padding: var padding } grid2)
				{
					num += padding.Left;
					num2 += padding.Right;
					if (padding.Left != 0.0 || padding.Right != 0.0 || padding.Top != 0.0)
					{
						grid2.Padding = new Thickness(0.0, 0.0, 0.0, padding.Bottom);
					}
					if (grid2.Name == "DialogSpace")
					{
						Grid grid3 = grid2.Children.OfType<Grid>().FirstOrDefault((Grid g) => g.Name == "CommandSpace");
						if (grid3 != null && (padding.Left > 0.0 || padding.Right > 0.0))
						{
							Thickness margin = grid3.Margin;
							grid3.Margin = new Thickness(margin.Left + padding.Left, margin.Top, margin.Right + padding.Right, margin.Bottom);
						}
						break;
					}
				}
				dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
			}
			ContentPresenter contentPresenter = grid.Children.OfType<ContentPresenter>().First((ContentPresenter p) => p.Name == "Content");
			if (num > 0.0 || num2 > 0.0)
			{
				Thickness margin2 = contentPresenter.Margin;
				contentPresenter.Margin = new Thickness(margin2.Left + num, margin2.Top, margin2.Right + num2, margin2.Bottom);
			}
			if (!title.Margin.Equals(default))
			{
				title.Margin = default;
			}
		}

		private void AddResizeHandles()
		{
			if (!(Surface is Border { Child: { } child } border))
			{
				return;
			}
			if (child is Grid grid && object.Equals(grid.Tag, "DialogResizeHost"))
			{
				_resizeLayer = grid.Children.OfType<Grid>().Single((Grid g) => object.Equals(g.Tag, "DialogResizeLayer"));
				_handles.Clear();
				_handles.AddRange(_resizeLayer.Children.OfType<FrameworkElement>());
				return;
			}
			border.Child = null;
			Grid grid2 = new Grid
			{
				Tag = "DialogResizeHost"
			};
			grid2.Children.Add(child);
			Grid grid3 = new Grid
			{
				Tag = "DialogResizeLayer"
			};
			GridLength[] array = new GridLength[3]
			{
				new GridLength(7.0),
				new GridLength(1.0, GridUnitType.Star),
				new GridLength(7.0)
			};
			foreach (GridLength gridLength in array)
			{
				grid3.RowDefinitions.Add(new RowDefinition
				{
					Height = gridLength
				});
				grid3.ColumnDefinitions.Add(new ColumnDefinition
				{
					Width = gridLength
				});
			}
			(ResizeEdges, int, int)[] array2 = new (ResizeEdges, int, int)[8]
			{
				(ResizeEdges.Left | ResizeEdges.Top, 0, 0),
				(ResizeEdges.Top, 0, 1),
				(ResizeEdges.Top | ResizeEdges.Right, 0, 2),
				(ResizeEdges.Left, 1, 0),
				(ResizeEdges.Right, 1, 2),
				(ResizeEdges.Left | ResizeEdges.Bottom, 2, 0),
				(ResizeEdges.Bottom, 2, 1),
				(ResizeEdges.Right | ResizeEdges.Bottom, 2, 2)
			};
			for (int num = 0; num < array2.Length; num++)
			{
				(ResizeEdges, int, int) tuple = array2[num];
				ResizeEdges edges = tuple.Item1;
				int item = tuple.Item2;
				int item2 = tuple.Item3;
				ResizeHandle handle = new ResizeHandle(edges)
				{
					Tag = "DialogResize" + edges.ToString().Replace(", ", ""),
					Name = "DialogResizeHandle"
				};
				ToolTipService.SetToolTip(handle, UiText.L("拖动边缘调整对话框大小"));
				AutomationProperties.SetHelpText(handle, UiText.L("拖动边缘调整对话框大小"));
				handle.PointerPressed += (object _, PointerRoutedEventArgs e) =>
				{
					if (e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed && handle.CapturePointer(e.Pointer))
					{
						BeginResize(e.GetCurrentPoint(null).Position, edges);
						int pointerResizeStarts = PointerResizeStarts;
						PointerResizeStarts = pointerResizeStarts + 1;
						e.Handled = true;
					}
				};
				handle.PointerMoved += (object _, PointerRoutedEventArgs e) =>
				{
					if (Resizing)
					{
						PointerResizeMoves++;
						Move(e.GetCurrentPoint(null).Position);
						e.Handled = true;
					}
				};
				handle.PointerReleased += (object _, PointerRoutedEventArgs e) =>
				{
					End();
					handle.ReleasePointerCapture(e.Pointer);
					e.Handled = true;
				};
				handle.PointerCaptureLost += (object _, PointerRoutedEventArgs _) =>
				{
					End();
				};
				Grid.SetRow(handle, item);
				Grid.SetColumn(handle, item2);
				grid3.Children.Add(handle);
				_handles.Add(handle);
			}
			_resizeLayer = grid3;
			grid2.Children.Add(grid3);
			border.Child = grid2;
		}

		internal void Begin(Point point)
		{
			if (!WindowHosted)
			{
				if (Surface == null)
				{
					Attach();
				}
				if (!(Surface == null))
				{
					_edges = ResizeEdges.None;
					_start = point;
					_bounds = Bounds;
					_translation = Offset;
				}
			}
		}

		internal void SetInitialSize(double width, double height)
		{
			if (!WindowHosted && !HasUserSize)
			{
				Attach();
				if (!(Surface == null) && !(_offset == null))
				{
					MeasureMinimum();
					HasUserSize = true;
					ApplySize(width, height);
					Surface.UpdateLayout();
					Rect bounds = Bounds;
					Size maximumSize = MaximumSize;
					_offset.X += (maximumSize.Width - bounds.Width) / 2.0 - bounds.Left;
					_offset.Y += (maximumSize.Height - bounds.Height) / 2.0 - bounds.Top;
					Constrain();
				}
			}
		}

		internal void BeginResize(Point point, ResizeEdges edges)
		{
			if (WindowHosted || edges == ResizeEdges.None)
			{
				return;
			}
			if (Surface == null)
			{
				Attach();
			}
			if (!(Surface == null))
			{
				if (!HasUserSize)
				{
					MeasureMinimum();
				}
				_edges = edges;
				_start = point;
				_bounds = Bounds;
				_translation = Offset;
			}
		}

		private void MeasureMinimum()
		{
			if (!(Surface == null))
			{
				FrameworkElement frameworkElement = dialog.Content as FrameworkElement;
				double num = _content?.ActualWidth ?? frameworkElement?.ActualWidth ?? 0.0;
				double num2 = _content?.ActualHeight ?? frameworkElement?.ActualHeight ?? 0.0;
				if (num > 0.0)
				{
					_chromeWidth = Math.Max(0.0, Surface.ActualWidth - num);
				}
				if (num2 > 0.0)
				{
					_chromeHeight = Math.Max(0.0, Surface.ActualHeight - num2);
				}
				_minWidth = Math.Max(320.0, MinimumContentWidth(frameworkElement) + _chromeWidth);
				_minHeight = Math.Max(184.0, ((frameworkElement == null) ? 80.0 : Math.Max(frameworkElement.MinHeight, frameworkElement.ActualHeight - FlexibleHeight(frameworkElement))) + _chromeHeight);
			}
		}

		private static double MinimumContentWidth(FrameworkElement? element)
		{
			if (element == null)
			{
				return 0.0;
			}
			double num = element.MinWidth;
			if (element is Border { Child: FrameworkElement child })
			{
				num = Math.Max(num, MinimumContentWidth(child) + elementPadding(element).Left + elementPadding(element).Right);
			}
			else if (element is ScrollViewer { Content: FrameworkElement content })
			{
				num = Math.Max(num, MinimumContentWidth(content) + elementPadding(element).Left + elementPadding(element).Right);
			}
			return num;
			static Thickness elementPadding(FrameworkElement value)
			{
				if (value is Border { Padding: var padding })
				{
					return padding;
				}
				if (!(value is Control { Padding: var padding2 }))
				{
					return default;
				}
				return padding2;
			}
		}

		private static double FlexibleHeight(FrameworkElement element)
		{
			if (element.Visibility != Visibility.Visible)
			{
				return 0.0;
			}
			if ((element is ScrollViewer || element is ListViewBase))
			{
				return Math.Max(0.0, element.ActualHeight - Math.Max(element.MinHeight, (element is ListViewBase) ? 34 : 52));
			}
			if (element is Border { Child: FrameworkElement child })
			{
				return FlexibleHeight(child);
			}
			if (element is StackPanel stackPanel)
			{
				if (stackPanel.Orientation != Orientation.Vertical)
				{
					return stackPanel.Children.OfType<FrameworkElement>().Select(FlexibleHeight).DefaultIfEmpty()
						.Max();
				}
				return stackPanel.Children.OfType<FrameworkElement>().Sum((Func<FrameworkElement, double>)FlexibleHeight);
			}
			if (element is Grid grid)
			{
				return grid.Children.OfType<FrameworkElement>().GroupBy(Grid.GetRow).Sum((IGrouping<int, FrameworkElement> row) => row.Select(FlexibleHeight).DefaultIfEmpty().Max());
			}
			return 0.0;
		}

		private static double RequiredHeight(FrameworkElement element, bool root = false)
		{
			if (element.Visibility != Visibility.Visible)
			{
				return 0.0;
			}
			if ((element is ScrollViewer || element is ListViewBase))
			{
				return Math.Max(element.MinHeight, (element is ListViewBase) ? 34 : 52);
			}
			double num;
			if (element is Border { Child: FrameworkElement child } border)
			{
				num = RequiredHeight(child) + border.Padding.Top + border.Padding.Bottom + border.BorderThickness.Top + border.BorderThickness.Bottom;
			}
			else if (element is StackPanel stackPanel)
			{
				FrameworkElement[] array = (from c in stackPanel.Children.OfType<FrameworkElement>()
					where c.Visibility == Visibility.Visible
					select c).ToArray();
				num = ((stackPanel.Orientation == Orientation.Vertical) ? (array.Sum((FrameworkElement c) => RequiredHeight(c)) + (double)Math.Max(0, array.Length - 1) * stackPanel.Spacing) : array.Select((FrameworkElement c) => RequiredHeight(c)).DefaultIfEmpty().Max()) + stackPanel.Padding.Top + stackPanel.Padding.Bottom;
			}
			else if (element is Grid grid)
			{
				IGrouping<int, FrameworkElement>[] array2 = (from c in grid.Children.OfType<FrameworkElement>()
					where c.Visibility == Visibility.Visible
					select c).GroupBy(Grid.GetRow).ToArray();
				num = array2.Sum((IGrouping<int, FrameworkElement> row) => row.Select((FrameworkElement c) => RequiredHeight(c)).DefaultIfEmpty().Max()) + (double)Math.Max(0, array2.Length - 1) * grid.RowSpacing + grid.Padding.Top + grid.Padding.Bottom;
			}
			else
			{
				num = element.DesiredSize.Height;
			}
			if (!root && double.IsFinite(element.Height))
			{
				num = Math.Max(num, element.Height);
			}
			return Math.Max(element.MinHeight, num) + element.Margin.Top + element.Margin.Bottom;
		}

		internal void Move(Point point)
		{
			Point? start = _start;
			if (!start.HasValue)
			{
				return;
			}
			Point valueOrDefault = start.GetValueOrDefault();
			if (!(Surface == null) && !(_offset == null))
			{
				if (_edges != ResizeEdges.None)
				{
					Resize(point, valueOrDefault);
					return;
				}
				Size maximumSize = MaximumSize;
				double num = Math.Clamp(point.X - valueOrDefault.X, 0.0 - _bounds.X, Math.Max(0.0 - _bounds.X, maximumSize.Width - _bounds.Right));
				double num2 = Math.Clamp(point.Y - valueOrDefault.Y, 0.0 - _bounds.Y, Math.Max(0.0 - _bounds.Y, maximumSize.Height - _bounds.Bottom));
				_offset.X = _translation.X + num;
				_offset.Y = _translation.Y + num2;
			}
		}

		private void Resize(Point point, Point start)
		{
			Size maximumSize = MaximumSize;
			Size minimumSize = MinimumSize;
			double num = point.X - start.X;
			double num2 = point.Y - start.Y;
			double num3 = _bounds.Left;
			double num4 = _bounds.Right;
			double num5 = _bounds.Top;
			double num6 = _bounds.Bottom;
			if ((_edges & ResizeEdges.Left) != 0)
			{
				num3 = Math.Clamp(num3 + num, 0.0, Math.Max(0.0, num4 - minimumSize.Width));
			}
			if ((_edges & ResizeEdges.Right) != 0)
			{
				num4 = Math.Clamp(num4 + num, Math.Min(maximumSize.Width, num3 + minimumSize.Width), maximumSize.Width);
			}
			if ((_edges & ResizeEdges.Top) != 0)
			{
				num5 = Math.Clamp(num5 + num2, 0.0, Math.Max(0.0, num6 - minimumSize.Height));
			}
			if ((_edges & ResizeEdges.Bottom) != 0)
			{
				num6 = Math.Clamp(num6 + num2, Math.Min(maximumSize.Height, num5 + minimumSize.Height), maximumSize.Height);
			}
			double width = num4 - num3;
			double height = num6 - num5;
			HasUserSize = true;
			_userSize = new Size(width, height);
			ApplySize(width, height);
			Surface.UpdateLayout();
			Rect bounds = Bounds;
			_offset.X += num3 - bounds.Left;
			_offset.Y += num5 - bounds.Top;
		}

		private void ApplySize(double width, double height)
		{
			if (Surface == null || _applyingSize)
			{
				return;
			}
			_applyingSize = true;
			try
			{
				Size maximumSize = MaximumSize;
				Size minimumSize = MinimumSize;
				width = Math.Clamp(width, minimumSize.Width, maximumSize.Width);
				height = Math.Clamp(height, minimumSize.Height, maximumSize.Height);
				_userSize = new Size(width, height);
				if (!double.IsPositiveInfinity(dialog.MaxWidth))
				{
					dialog.MaxWidth = double.PositiveInfinity;
				}
				if (Math.Abs(dialog.MaxHeight - maximumSize.Height) > 0.5)
				{
					dialog.MaxHeight = maximumSize.Height;
				}
				Surface.MinWidth = minimumSize.Width;
				Surface.MinHeight = minimumSize.Height;
				Surface.MaxWidth = maximumSize.Width;
				Surface.MaxHeight = maximumSize.Height;
				if (double.IsNaN(Surface.Width) || Math.Abs(Surface.Width - width) > 0.5)
				{
					Surface.Width = width;
				}
				if (double.IsNaN(Surface.Height) || Math.Abs(Surface.Height - height) > 0.5)
				{
					Surface.Height = height;
				}
				if (dialog.Content is FrameworkElement frameworkElement)
				{
					double num = Math.Max(0.0, width - _chromeWidth - frameworkElement.Margin.Left - frameworkElement.Margin.Right);
					double num2 = Math.Max(0.0, height - _chromeHeight - frameworkElement.Margin.Top - frameworkElement.Margin.Bottom);
					if (!double.IsPositiveInfinity(frameworkElement.MaxWidth))
					{
						frameworkElement.MaxWidth = double.PositiveInfinity;
					}
					if (!double.IsPositiveInfinity(frameworkElement.MaxHeight))
					{
						frameworkElement.MaxHeight = double.PositiveInfinity;
					}
					if (double.IsNaN(frameworkElement.Width) || Math.Abs(frameworkElement.Width - num) > 0.5)
					{
						frameworkElement.Width = num;
					}
					if (double.IsNaN(frameworkElement.Height) || Math.Abs(frameworkElement.Height - num2) > 0.5)
					{
						frameworkElement.Height = num2;
					}
					frameworkElement.HorizontalAlignment = HorizontalAlignment.Stretch;
					frameworkElement.VerticalAlignment = VerticalAlignment.Stretch;
				}
			}
			finally
			{
				_applyingSize = false;
			}
		}

		internal void End()
		{
			_start = null;
			_edges = ResizeEdges.None;
		}

		internal void Constrain()
		{
			if (WindowHosted || Surface == null || _offset == null || Dragging)
			{
				return;
			}
			if (HasUserSize)
			{
				Size? userSize = _userSize;
				if (userSize.HasValue)
				{
					Size valueOrDefault = userSize.GetValueOrDefault();
					ApplySize(valueOrDefault.Width, valueOrDefault.Height);
				}
			}
			Rect bounds = Bounds;
			Size maximumSize = MaximumSize;
			double num = Math.Clamp(0.0, 0.0 - bounds.X, Math.Max(0.0 - bounds.X, maximumSize.Width - bounds.Right));
			double num2 = Math.Clamp(0.0, 0.0 - bounds.Y, Math.Max(0.0 - bounds.Y, maximumSize.Height - bounds.Bottom));
			_offset.X += num;
			_offset.Y += num2;
		}

		private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
		{
			Attach();
			Constrain();
		}

		internal void Reset()
		{
			End();
			if (_observedRoot != null)
			{
				_observedRoot.Changed -= RootChanged;
			}
			_observedRoot = null;
			Surface = null;
			_title = null;
			_content = null;
			_resizeLayer = null;
			_handles.Clear();
		}
	}

	private static readonly ConditionalWeakTable<ContentDialog, DragState> States = new ConditionalWeakTable<ContentDialog, DragState>();

	internal static DragState Enable(ContentDialog dialog, string title)
	{
		if (States.TryGetValue(dialog, out DragState value))
		{
			return value;
		}
		return Create(dialog, new TextBlock
		{
			Text = title,
			Name = "MovableDialogTitle",
			IsHitTestVisible = false,
			Style = (Style)Application.Current.Resources["UiDialogTitleTextBlockStyle"]
		});
	}

	internal static DragState Ensure(ContentDialog dialog)
	{
		if (States.TryGetValue(dialog, out DragState value))
		{
			return value;
		}
		object title = dialog.Title;
		DataTemplate titleTemplate = dialog.TitleTemplate;
		FrameworkElement title2;
		if (title is FrameworkElement element)
		{
			title2 = element;
		}
		else if (title == null || (title is string && (titleTemplate == null ||
			ReferenceEquals(titleTemplate, Application.Current.Resources["UiDialogTitleTemplate"]))))
		{
			title2 = new TextBlock
			{
				Text = title as string ?? "LYPDF",
				Name = "MovableDialogTitle",
				IsHitTestVisible = false,
				Style = (Style)Application.Current.Resources["UiDialogTitleTextBlockStyle"]
			};
		}
		else
		{
			title2 = new ContentPresenter { Content = title, ContentTemplate = titleTemplate };
		}
		dialog.Title = null;
		return Create(dialog, title2);
	}

	private static DragState Create(ContentDialog dialog, FrameworkElement title)
	{
		DragHandle header = new DragHandle
		{
			Tag = "MovableDialog",
			MinHeight = 48.0,
			Padding = new Thickness(24.0, 8.0, 12.0, 10.0)
		};
		header.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(1.0, GridUnitType.Star)
		});
		header.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = GridLength.Auto
		});
		header.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		header.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		var palette = new Border { Name = "DialogCaptionPalette", IsHitTestVisible = false };
		Grid.SetColumnSpan(palette, 2);
		Grid.SetRowSpan(palette, 2);
		header.Children.Add(palette);

		title.VerticalAlignment = VerticalAlignment.Center;
		switch (title)
		{
			case TextBlock text:
				text.SetBinding(TextBlock.ForegroundProperty, CaptionForeground());
				break;
			case ContentPresenter presenter:
				presenter.SetBinding(ContentPresenter.ForegroundProperty, CaptionForeground());
				break;
			case Control control:
				control.SetBinding(Control.ForegroundProperty, CaptionForeground());
				break;
		}
		header.Children.Add(title);
		var close = (Button)XamlReader.Load("<Button xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='30' Height='30' MinWidth='30' MinHeight='30' Padding='7' Background='Transparent' BorderThickness='0'><Path Data='M 1,1 L 13,13 M 13,1 L 1,13' StrokeThickness='1.6' Width='14' Height='14' Stretch='Uniform'/></Button>");
		((Path)close.Content).SetBinding(Shape.StrokeProperty, CaptionForeground());
		close.Name = "DialogHeaderClose";
		close.Tag = "DialogHeaderClose";
		close.VerticalAlignment = VerticalAlignment.Center;
		AutomationProperties.SetName(close, UiText.L("关闭"));
		ToolTipService.SetToolTip(close, UiText.L("关闭"));
		Grid.SetColumn(close, 1);
		header.Children.Add(close);
		close.Click += (object _, RoutedEventArgs _) =>
		{
			dialog.Hide();
		};
		dialog.TitleTemplate = null;
		dialog.Title = header;
		AutomationProperties.SetHelpText(header, UiText.L("拖动标题可移动对话框"));
		ToolTipService.SetToolTip(header, UiText.L("拖动标题移动"));
		DragState state = new DragState(dialog, header, palette);
		States.Add(dialog, state);
		dialog.Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
		{
			dialog.LayoutUpdated += LayoutUpdated;
			state.Attach();
		};
		dialog.Closed += (ContentDialog _, ContentDialogClosedEventArgs _) =>
		{
			dialog.LayoutUpdated -= LayoutUpdated;
			state.Reset();
		};
		dialog.SizeChanged += (object _, SizeChangedEventArgs _) =>
		{
			state.Constrain();
		};
		header.PointerPressed += (object _, PointerRoutedEventArgs e) =>
		{
			DependencyObject dependencyObject = e.OriginalSource as DependencyObject;
			while (dependencyObject != null && (object)dependencyObject != header)
			{
				if ((dependencyObject is ButtonBase || dependencyObject is TextBox || dependencyObject is ComboBox))
				{
					return;
				}
				dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
			}
			if (e.GetCurrentPoint(header).Properties.IsLeftButtonPressed && header.CapturePointer(e.Pointer))
			{
				state.Begin(e.GetCurrentPoint(null).Position);
				e.Handled = true;
			}
		};
		header.PointerMoved += (object _, PointerRoutedEventArgs e) =>
		{
			if (state.Dragging)
			{
				state.Move(e.GetCurrentPoint(null).Position);
				e.Handled = true;
			}
		};
		header.PointerReleased += (object _, PointerRoutedEventArgs e) =>
		{
			state.End();
			header.ReleasePointerCapture(e.Pointer);
			e.Handled = true;
		};
		header.PointerCaptureLost += (object _, PointerRoutedEventArgs _) =>
		{
			state.End();
		};
		return state;

		Binding CaptionForeground() => new()
		{
			Source = palette,
			Path = new PropertyPath(nameof(Border.BorderBrush))
		};

		void LayoutUpdated(object? sender, object args)
		{
			state.Attach();
		}
	}
}
