using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PdfViewer.Localization;
using WinRT;
using WinRT.LYPDF_WinUIVtableClasses;
using WinUI.TableView;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace PdfViewer.WinUI.Dialogs;

[WinRTRuntimeClassName("Microsoft.UI.Xaml.IUIElementOverrides")]
[WinRTExposedType(typeof(PdfViewer_WinUI_Dialogs_DrawingTableViewWinRTTypeDetails))]
public sealed partial class DrawingTableView : TableView
{
	internal enum GridClipboardCommand
	{
		Copy,
		CopyWithHeaders,
		Cut,
		Paste
	}

	internal sealed record CellEdit(object Item, DrawingValueColumn Column, object? Value);

	internal enum RowSelection
	{
		All,
		Invert,
		None
	}

	private readonly HashSet<TableViewCellSlot> _selectedCells = new HashSet<TableViewCellSlot>();

	private readonly Brush _emptyCellBackground = new SolidColorBrush(Colors.Transparent);

	private long _clipboardRevision;

	private bool _clipboardBusy;

	private int? _rowHeaderAnchor;

	private object[]? _headerRowsBeforePress;
	private (object Item, DrawingValueColumn Column, object[] Rows, long Time)? _batchEditPress;
	internal bool BatchEditSelectedRows { get; set; }

	[DllImport("user32.dll")]
	private static extern uint GetDoubleClickTime();

	private TableViewCell? _editingCell;

	private DrawingValueColumn? _editingColumn;

	private object? _editingItem;

	private FrameworkElement? _editor;

	private TextInputComposition? _editorComposition;

	private bool _finishing;

	private bool _openingChoice;

	private bool _rowPaintQueued;

	private bool _paintingRows;

	private bool _refreshingSelectionColors;

	private string? _paletteStamp;

	private readonly HashSet<TableViewRow> _observedRows = new HashSet<TableViewRow>();

	private readonly HashSet<TableViewCell> _observedCells = new HashSet<TableViewCell>();

	private Border? _selectionColors;

	private Border? _validationColors;

	private ScrollViewer? _heldScroll;

	private double _heldX;

	private double _heldY;

	private bool _restoreQueued;

	private Microsoft.UI.Dispatching.DispatcherQueueTimer? _scrollHoldTimer;

	private long _scrollHoldUntil;

	private long _scrollHoldLimit;

	internal IReadOnlyCollection<TableViewCellSlot> SelectedCellSlots => _selectedCells;

	internal Action<IReadOnlyList<CellEdit>>? ApplyCellEdits { get; set; }

	internal Action<string>? ClipboardMessage { get; set; }

	internal bool EnableGridClipboard { get; set; } = true;

	internal Func<VirtualKey, bool>? NonGridClipboardKey { get; set; }

	internal bool IsChangingRowSelection { get; private set; }

	internal Func<object, (Brush? Background, Brush? Foreground)>? RowAppearance { get; set; }

	internal Func<object, bool>? HasRowValidationError { get; set; }

	public IReadOnlyList<object> EditingItems { get; private set; } = Array.Empty<object>();

	internal bool HasDraft => _editor != null;

	internal bool IsRestoringViewport => _heldScroll != null;

	internal FrameworkElement? DraftEditor => _editor;

	internal Action<string>? Diagnostic { get; set; }

	internal event EventHandler? RowSelectionUpdated;

	internal Action<IReadOnlyList<object>>? RemoveRows { get; set; }

	internal Action<MenuFlyout, IReadOnlyList<object>>? AppendRowCommands { get; set; }

	internal IReadOnlyList<object> RowsSelectedForRemoval() => SelectedItems.Cast<object>()
		.Concat(_selectedCells.Where(slot => slot.Row >= 0 && slot.Row < Items.Count)
			.Select(slot => Items[slot.Row]))
		.Distinct(ReferenceEqualityComparer.Instance).ToArray();

	internal void ClearRowAndCellSelection() => ChangeRowSelection(RowSelection.None);

	private void InitializeGridClipboard()
	{
		CellSelectionChanged += (object? _, TableViewCellSelectionChangedEventArgs e) =>
		{
			foreach (TableViewCellSlot removedCell in e.RemovedCells)
			{
				_selectedCells.Remove(removedCell);
			}
			DrawingValueColumn[] array2 = VisibleValueColumns();
			foreach (TableViewCellSlot addedCell in e.AddedCells)
			{
				if (addedCell.Column >= 0 && addedCell.Column < array2.Length && !array2[addedCell.Column].IsRowHeader && array2[addedCell.Column].TogglePath == null)
				{
					_selectedCells.Add(addedCell);
				}
			}
			_clipboardRevision++;
			QueueRowPaint();
			RowSelectionUpdated?.Invoke(this, EventArgs.Empty);
		};
		SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			_clipboardRevision++;
		};
		CurrentCellChanged += (object _, DependencyPropertyChangedEventArgs _) =>
		{
			_clipboardRevision++;
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			if (ItemsSource is INotifyCollectionChanged notifyCollectionChanged)
			{
				notifyCollectionChanged.CollectionChanged -= GridContentsChanged;
				notifyCollectionChanged.CollectionChanged += GridContentsChanged;
			}
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			if (ItemsSource is INotifyCollectionChanged notifyCollectionChanged)
			{
				notifyCollectionChanged.CollectionChanged -= GridContentsChanged;
			}
		};
		Columns.CollectionChanged += GridContentsChanged;
		VirtualKey[] array = new VirtualKey[4]
		{
			VirtualKey.C,
			VirtualKey.X,
			VirtualKey.V,
			VirtualKey.A
		};
		foreach (VirtualKey key in array)
		{
			KeyboardAccelerator keyboardAccelerator = new KeyboardAccelerator
			{
				Key = key,
				Modifiers = VirtualKeyModifiers.Control
			};
			keyboardAccelerator.Invoked += (KeyboardAccelerator _, KeyboardAcceleratorInvokedEventArgs e) =>
			{
				if (XamlRoot != null && Contains(this, FocusManager.GetFocusedElement(XamlRoot) as DependencyObject))
				{
					if (!TryGridClipboardKey(key))
					{
						if (EnableGridClipboard)
						{
							return;
						}
						Func<VirtualKey, bool>? nonGridClipboardKey = NonGridClipboardKey;
						if (nonGridClipboardKey == null || !nonGridClipboardKey(key))
						{
							return;
						}
					}
					e.Handled = true;
				}
			};
			KeyboardAccelerators.Add(keyboardAccelerator);
		}
	}

	private void GridContentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		_clipboardRevision++;
		_selectedCells.Clear();
		_rowHeaderAnchor = null;
		_batchEditPress = null;
		if (EnableGridClipboard)
		{
			DeselectAll();
		}
		QueueRowPaint();
	}

	internal void SelectColumnHeader(int index, bool ctrl = false, bool shift = false, bool fromPointer = false)
	{
		if (!IsEnabled || index < 0 || index >= Items.Count)
		{
			return;
		}
		FinishEdit();
		_batchEditPress = null;
		object[] source = ((fromPointer && _headerRowsBeforePress != null) ? _headerRowsBeforePress : SelectedItems.Cast<object>().ToArray());
		_headerRowsBeforePress = null;
		HashSet<object> wanted = (ctrl ? source.ToHashSet(ReferenceEqualityComparer.Instance) : new HashSet<object>(ReferenceEqualityComparer.Instance));
		if (shift)
		{
			int val = Math.Clamp(_rowHeaderAnchor ?? index, 0, Items.Count - 1);
			for (int i = Math.Min(val, index); i <= Math.Max(val, index); i++)
			{
				wanted.Add(Items[i]);
			}
		}
		else
		{
			if (ctrl && wanted.Contains(Items[index]))
			{
				wanted.Remove(Items[index]);
			}
			else
			{
				wanted.Add(Items[index]);
			}
			_rowHeaderAnchor = index;
		}
		ScrollViewer scrollViewer = Descendants(this).OfType<ScrollViewer>().FirstOrDefault();
		if (scrollViewer != null)
		{
			HoldScroll(scrollViewer);
		}
		IsChangingRowSelection = true;
		try
		{
			DeselectAll();
			SelectedItems.Clear();
			_selectedCells.Clear();
			int[] array = (from value in Items.Cast<object>().Select((object item, int row) => (item: item, row: row))
				where wanted.Contains(value.item)
				select value.row).ToArray();
			int num = 0;
			while (num < array.Length)
			{
				int num2 = array[num];
				int num3 = num2;
				while (++num < array.Length && array[num] == num3 + 1)
				{
					num3 = array[num];
				}
				SelectRange(new ItemIndexRange(num2, (uint)(num3 - num2 + 1)));
			}
			int num4 = Array.FindIndex(VisibleValueColumns(), (DrawingValueColumn candidate) => candidate.Write != null && !candidate.IsReadOnly);
			CurrentCellSlot = ((num4 >= 0) ? new TableViewCellSlot?(new TableViewCellSlot(index, num4)) : ((TableViewCellSlot?)null));
		}
		finally
		{
			IsChangingRowSelection = false;
			_clipboardRevision++;
			RowSelectionUpdated?.Invoke(this, EventArgs.Empty);
			QueueRowPaint();
			RestartScrollHold();
			RestoreHeldScroll();
		}
	}

	internal bool TryGridClipboardKey(VirtualKey key, bool headers = false)
	{
		if (!EnableGridClipboard || _editor != null || !IsEnabled)
		{
			return false;
		}
		GridClipboardCommand? gridClipboardCommand;
		switch (key)
		{
		case VirtualKey.A:
			ChangeRowSelection(RowSelection.All);
			return true;
		case VirtualKey.C:
			gridClipboardCommand = (headers ? GridClipboardCommand.CopyWithHeaders : GridClipboardCommand.Copy);
			break;
		case VirtualKey.X:
			gridClipboardCommand = GridClipboardCommand.Cut;
			break;
		case VirtualKey.V:
			gridClipboardCommand = GridClipboardCommand.Paste;
			break;
		default:
			gridClipboardCommand = null;
			break;
		}
		GridClipboardCommand? gridClipboardCommand2 = gridClipboardCommand;
		if (!gridClipboardCommand2.HasValue)
		{
			return false;
		}
		UiCommand.Start(() => ExecuteClipboardAsync(gridClipboardCommand2.Value));
		return true;
	}

	internal static bool TryFocusedClipboard(XamlRoot? root, VirtualKey key)
	{
		if (root == null)
		{
			return false;
		}
		DependencyObject dependencyObject = FocusManager.GetFocusedElement(root) as DependencyObject;
		while (dependencyObject != null)
		{
			if ((dependencyObject is TextBox || dependencyObject is RichEditBox || dependencyObject is PasswordBox))
			{
				return false;
			}
			if (dependencyObject is DrawingTableView drawingTableView)
			{
				return drawingTableView.TryGridClipboardKey(key);
			}
			dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
		}
		return false;
	}

	private DrawingValueColumn[] VisibleValueColumns()
	{
		return (from column in Columns.OfType<DrawingValueColumn>()
			where column.Visibility == Visibility.Visible
			select column).ToArray();
	}

	private HashSet<TableViewCellSlot> SelectionCells()
	{
		DrawingValueColumn[] columns = VisibleValueColumns();
		HashSet<TableViewCellSlot> hashSet = _selectedCells.Where((TableViewCellSlot slot) => slot.Row >= 0 && slot.Row < Items.Count && slot.Column >= 0 && slot.Column < columns.Length).ToHashSet();
		HashSet<object> hashSet2 = SelectedItems.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
		for (int num = 0; num < Items.Count; num++)
		{
			if (hashSet2.Contains(Items[num]))
			{
				for (int num2 = 0; num2 < columns.Length; num2++)
				{
					hashSet.Add(new TableViewCellSlot(num, num2));
				}
			}
		}
		if (hashSet.Count == 0)
		{
			TableViewCellSlot? currentCellSlot = CurrentCellSlot;
			if (currentCellSlot.HasValue)
			{
				TableViewCellSlot valueOrDefault = currentCellSlot.GetValueOrDefault();
				if (valueOrDefault.Row >= 0 && valueOrDefault.Row < Items.Count && valueOrDefault.Column >= 0 && valueOrDefault.Column < columns.Length)
				{
					hashSet.Add(valueOrDefault);
				}
			}
		}
		return hashSet;
	}

	private IReadOnlyList<object> EditingSelection(object item, DrawingValueColumn column)
	{
		if (SelectedItems.Contains(item))
		{
			return SelectedItems.Cast<object>().ToArray();
		}
		int index = Array.IndexOf(VisibleValueColumns(), column);
		object[] array = (from slot in _selectedCells
			where slot.Column == index && slot.Row >= 0 && slot.Row < Items.Count
			select Items[slot.Row]).Distinct(ReferenceEqualityComparer.Instance).ToArray();
		if (!array.Contains(item, ReferenceEqualityComparer.Instance))
		{
			return new object[1] { item };
		}
		return array;
	}

	private string ClipboardText(bool headers, char separator)
	{
		HashSet<TableViewCellSlot> selected = SelectionCells();
		if (selected.Count == 0)
		{
			return "";
		}
		DrawingValueColumn[] columns = VisibleValueColumns();
		int num = selected.Min((TableViewCellSlot slot) => slot.Column);
		int num2 = selected.Max((TableViewCellSlot slot) => slot.Column);
		List<IReadOnlyList<string>> list = new List<IReadOnlyList<string>>();
		if (headers)
		{
			list.Add((from column in Enumerable.Range(num, num2 - num + 1)
				select columns[column].HeaderText).ToArray());
		}
		foreach (int row in selected.Select((TableViewCellSlot slot) => slot.Row).Distinct().Order())
		{
			list.Add((from column in Enumerable.Range(num, num2 - num + 1)
				select (!selected.Contains(new TableViewCellSlot(row, column))) ? "" : columns[column].Read(Items[row])).ToArray());
		}
		return TabularClipboard.Format(list, separator);
	}

	internal async Task ExecuteClipboardAsync(GridClipboardCommand command)
	{
		if (_clipboardBusy || !IsEnabled)
		{
			return;
		}
		_clipboardBusy = true;
		try
		{
			FinishEdit();
			HashSet<TableViewCellSlot> cells = SelectionCells();
			if (cells.Count == 0)
			{
				return;
			}
			if ((uint)command <= 2u)
			{
				CopyText(ClipboardText(command == GridClipboardCommand.CopyWithHeaders, '\t'));
				if (command == GridClipboardCommand.Cut)
				{
					DrawingValueColumn[] columns = VisibleValueColumns();
					CellEdit[] array = (from slot in cells
						where Editable(columns[slot.Column], Items[slot.Row]) && columns[slot.Column].Choices == null
						select new CellEdit(Items[slot.Row], columns[slot.Column], "")).ToArray();
					ApplyClipboard(array);
					ClipboardMessage?.Invoke(UiText.LF($"已剪切 {array.Length} 个可编辑单元格；只读内容保留。"));
				}
				return;
			}
			long revision = _clipboardRevision;
			object source = ItemsSource;
			DrawingValueColumn[] originalColumns = VisibleValueColumns();
			DataPackageView content = Clipboard.GetContent();
			string text = ((!content.Contains(StandardDataFormats.Text)) ? null : (await content.GetTextAsync()));
			string text2 = text;
			if (text2 == null)
			{
				throw new InvalidDataException(UiText.L("剪贴板中没有可粘贴的表格文字。"));
			}
			if (!IsLoaded || !IsEnabled || revision != _clipboardRevision || source != ItemsSource || !originalColumns.SequenceEqual(VisibleValueColumns(), null))
			{
				throw new InvalidDataException(UiText.L("表格选择已变化，请重新粘贴。"));
			}
			int skipped = 0;
			List<CellEdit> list = PlanPaste(cells, TabularClipboard.Parse(text2), ref skipped);
			if (list.Any((CellEdit edit) => edit.Column.Choices != null) && list.Any((CellEdit edit) => edit.Column.Choices == null))
			{
				throw new InvalidDataException(UiText.L("请先粘贴图框样板，再粘贴字段内容。"));
			}
			ApplyClipboard(list);
			ClipboardMessage?.Invoke(UiText.LF($"已粘贴 {list.Count} 个单元格，跳过 {skipped} 个只读单元格。"));
		}
		catch (Exception ex)
		{
			ClipboardMessage?.Invoke(UiText.L("无法完成表格剪贴板操作：") + ex.Message);
			Diagnostic?.Invoke("clipboard " + ex.GetType().Name);
		}
		finally
		{
			_clipboardBusy = false;
		}
	}

	private static bool Editable(DrawingValueColumn column, object item)
	{
		if (!column.IsReadOnly && column.Write != null)
		{
			return column.CanEdit?.Invoke(item) ?? true;
		}
		return false;
	}

	private List<CellEdit> PlanPaste(HashSet<TableViewCellSlot> selected, IReadOnlyList<IReadOnlyList<string>> matrix, ref int skipped)
	{
		DrawingValueColumn[] array = VisibleValueColumns();
		int count = matrix[0].Count;
		int[] array2 = selected.Select((TableViewCellSlot slot) => slot.Row).Distinct().Order()
			.ToArray();
		int num = selected.Min((TableViewCellSlot slot) => slot.Column);
		int num2 = selected.Max((TableViewCellSlot slot) => slot.Column);
		List<(TableViewCellSlot, string)> list = new List<(TableViewCellSlot, string)>();
		if (matrix.Count == 1 && count == 1)
		{
			list.AddRange(selected.Select((TableViewCellSlot slot) => (slot: slot, matrix[0][0])));
		}
		else if (selected.Count > 1)
		{
			if (count != num2 - num + 1 || selected.Count != array2.Length * count || (matrix.Count != 1 && matrix.Count != array2.Length))
			{
				throw new InvalidDataException(UiText.L("选区与粘贴区域尺寸不一致，请选择左上角单元格或相同大小的区域。"));
			}
			for (int num3 = 0; num3 < array2.Length; num3++)
			{
				for (int num4 = 0; num4 < count; num4++)
				{
					list.Add((new TableViewCellSlot(array2[num3], num + num4), matrix[(matrix.Count != 1) ? num3 : 0][num4]));
				}
			}
		}
		else
		{
			int num5 = array2[0];
			if (num5 + matrix.Count > Items.Count || num + count > array.Length)
			{
				throw new InvalidDataException(UiText.L("粘贴范围超出表格边界。"));
			}
			for (int num6 = 0; num6 < matrix.Count; num6++)
			{
				for (int num7 = 0; num7 < count; num7++)
				{
					list.Add((new TableViewCellSlot(num5 + num6, num + num7), matrix[num6][num7]));
				}
			}
		}
		List<CellEdit> list2 = new List<CellEdit>();
		foreach (var item in list)
		{
			object obj = Items[item.Item1.Row];
			DrawingValueColumn drawingValueColumn = array[item.Item1.Column];
			if (!Editable(drawingValueColumn, obj))
			{
				skipped++;
				continue;
			}
			if (item.Item2.Length > 1024)
			{
				throw new InvalidDataException(UiText.L("单元格文字不能超过 1024 个字符。"));
			}
			if (!(drawingValueColumn.Read(obj) == item.Item2))
			{
				object obj2 = ((drawingValueColumn.Choices == null) ? item.Item2 : drawingValueColumn.ParseClipboardValue?.Invoke(obj, item.Item2));
				if (obj2 == null)
				{
					throw new InvalidDataException(UiText.L("粘贴的图框样板不存在或名称不唯一，请使用样板下拉菜单。"));
				}
				list2.Add(new CellEdit(obj, drawingValueColumn, obj2));
			}
		}
		return list2;
	}

	private void ApplyClipboard(IReadOnlyList<CellEdit> edits)
	{
		if (edits.Count == 0)
		{
			return;
		}
		ScrollViewer scrollViewer = Descendants(this).OfType<ScrollViewer>().FirstOrDefault();
		if (scrollViewer != null)
		{
			HoldScroll(scrollViewer);
		}
		try
		{
			if (ApplyCellEdits != null)
			{
				ApplyCellEdits(edits);
			}
			else
			{
				foreach (CellEdit edit in edits)
				{
					edit.Column.Write(edit.Item, edit.Value, [edit.Item]);
				}
			}
			QueueRowPaint();
		}
		finally
		{
			RestartScrollHold();
			RestoreHeldScroll();
		}
	}

	internal void ReleaseViewportPreservation()
	{
		ReleaseScrollHold();
	}

	public DrawingTableView()
	{
		InitializeComponent();
		AutoGenerateColumns = false;
		AllowLiveShaping = false;
		SelectionMode = ListViewSelectionMode.Extended;
		SelectionUnit = TableViewSelectionUnit.CellOrRow;
		IsMultiSelectCheckBoxEnabled = false;
		CanSortColumns = (CanFilterColumns = (CanReorderColumns = false));
		HeadersVisibility = TableViewHeadersVisibility.All;
		RowHeaderWidth = 44.0;
		RowHeight = 30.0;
		RowMinHeight = 30.0;
		RowHeaderTemplate = (DataTemplate)XamlReader.Load("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><TextBlock Text='{Binding}' FontSize='12' HorizontalAlignment='Center' VerticalAlignment='Center'/></DataTemplate>");
		InitializeGridClipboard();
		FontSize = UiTypography.Caption;
		Padding = new Thickness(0.0, 0.0, 20.0, 0.0);
		HorizontalContentAlignment = HorizontalAlignment.Stretch;
		ScrollViewer.SetBringIntoViewOnFocusChange(this, bringIntoViewOnFocusChange: false);
		ItemContainerTransitions = new TransitionCollection();
		_selectionColors = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource DrawingSelectionBg}'><TextBlock Foreground='{ThemeResource DrawingSelectionFg}'/></Border>", this);
		_validationColors = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource DrawingValidationFg}' BorderBrush='{ThemeResource DrawingValidationSelectedFg}'/>", this);
		Border[] array = new Border[2] { _selectionColors, _validationColors };
		foreach (Border border in array)
		{
			DependencyProperty[] array2 = new DependencyProperty[2]
			{
				Border.BackgroundProperty,
				Border.BorderBrushProperty
			};
			foreach (DependencyProperty dp in array2)
			{
				border.RegisterPropertyChangedCallback(dp, (DependencyObject _, DependencyProperty _) =>
				{
					QueueRowPaint();
				});
			}
		}
		SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			QueueRowPaint();
			if (!IsChangingRowSelection)
			{
				RowSelectionUpdated?.Invoke(this, EventArgs.Empty);
			}
		};
		ContainerContentChanging += (ListViewBase _, ContainerContentChangingEventArgs e) =>
		{
			if (e.ItemContainer is TableViewRow tableViewRow && _observedRows.Add(tableViewRow))
			{
				DependencyProperty[] array3 = new DependencyProperty[4]
				{
					SelectorItem.IsSelectedProperty,
					Control.BackgroundProperty,
					Control.ForegroundProperty,
					ContentControl.ContentProperty
				};
				foreach (DependencyProperty dp2 in array3)
				{
					tableViewRow.RegisterPropertyChangedCallback(dp2, (DependencyObject dependencyObject, DependencyProperty dependencyProperty) =>
					{
						if (!_paintingRows)
						{
							QueueRowPaint();
						}
					});
				}
				tableViewRow.Loaded += (object obj, RoutedEventArgs e2) =>
				{
					QueueRowPaint();
				};
			}
			QueueRowPaint();
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			RefreshSelectionColors();
		};
		ActualThemeChanged += (FrameworkElement _, object _) =>
		{
			RefreshSelectionColors();
		};
		LayoutUpdated += (object? _, object _) =>
		{
			if (IsLoaded)
			{
				string text = ActualTheme.ToString() + "|" + ((Background as SolidColorBrush)?.Color).ToString() + "|" + ((Foreground as SolidColorBrush)?.Color).ToString();
				if (!(_paletteStamp == text))
				{
					_paletteStamp = text;
					RefreshSelectionColors();
				}
			}
		};
		AddHandler(UIElement.TappedEvent, new TappedEventHandler(OnRowTapped), handledEventsToo: true);
		PreviewKeyDown += (object _, KeyRoutedEventArgs e) =>
		{
			bool flag3 = _editor == null;
			if (flag3)
			{
				bool flag4;
				switch (e.Key)
				{
				case VirtualKey.Tab:
				case VirtualKey.PageUp:
				case VirtualKey.PageDown:
				case VirtualKey.End:
				case VirtualKey.Home:
				case VirtualKey.Up:
				case VirtualKey.Down:
					flag4 = true;
					break;
				default:
					flag4 = false;
					break;
				}
				flag3 = flag4;
			}
			if (flag3)
			{
				ReleaseScrollHold();
			}
			if (e.Key == VirtualKey.F2 && HandleEditingKey(e.Key))
			{
				e.Handled = true;
			}
		};
		AddHandler(UIElement.PointerWheelChangedEvent, (PointerEventHandler)((object _, PointerRoutedEventArgs _) =>
		{
			ReleaseScrollHold();
		}), handledEventsToo: true);
		(uint Id, Point Position)? cellPress = null;
		AddHandler(UIElement.PointerPressedEvent, (PointerEventHandler)((object _, PointerRoutedEventArgs e) =>
		{
			ReleaseScrollHold();
			cellPress = null;
			_headerRowsBeforePress = null;
			TableViewCell? batchCell = null;
			DependencyObject dependencyObject = e.OriginalSource as DependencyObject;
			while (dependencyObject != null && (object)dependencyObject != this && ((!(dependencyObject is TextBox) && !(dependencyObject is ComboBox) && !(dependencyObject is CheckBox) && !(dependencyObject is Button))))
			{
				if (dependencyObject is TableViewCell tableViewCell)
				{
					PointerPoint currentPoint = e.GetCurrentPoint(this);
					Diagnostic?.Invoke($"pointer cell={tableViewCell.Slot} selectedCells={_selectedCells.Count} current={CurrentCellSlot} left={currentPoint.Properties.IsLeftButtonPressed} modifiers={e.KeyModifiers}");
					if (!(tableViewCell.Column is DrawingValueColumn { IsRowHeader: not false }))
					{
						if (!currentPoint.Properties.IsRightButtonPressed && !currentPoint.Properties.IsMiddleButtonPressed)
						{
							cellPress = (e.Pointer.PointerId, currentPoint.Position);
							if (!Down(VirtualKey.Control) && !Down(VirtualKey.Shift))
								batchCell = tableViewCell;
						}
						break;
					}
					_batchEditPress = null;
					_headerRowsBeforePress = SelectedItems.Cast<object>().ToArray();
					return;
				}
				dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
			}
			RememberBatchEditPress(batchCell);
			if (_batchEditPress == null && _editor == null && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && !Down(VirtualKey.Shift) && (Down(VirtualKey.Control) || _selectedCells.Count > 1 || SelectedItems.Count != 0))
			{
				DependencyObject dependencyObject2 = e.OriginalSource as DependencyObject;
				while (dependencyObject2 != null && (object)dependencyObject2 != this && ((!(dependencyObject2 is TextBox) && !(dependencyObject2 is ComboBox) && !(dependencyObject2 is CheckBox) && !(dependencyObject2 is Button))))
				{
					if (dependencyObject2 is TableViewCell)
					{
						CurrentCellSlot = null;
						break;
					}
					dependencyObject2 = VisualTreeHelper.GetParent(dependencyObject2);
				}
			}
			static bool Down(VirtualKey key)
			{
				return (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
			}
		}), handledEventsToo: true);
		AddHandler(UIElement.PointerReleasedEvent, (PointerEventHandler)((object _, PointerRoutedEventArgs e) =>
		{
			(uint, Point)? tuple = cellPress;
			cellPress = null;
			if (tuple.HasValue && tuple.Value.Item1 == e.Pointer.PointerId && !(_editor != null))
			{
				Point position = e.GetCurrentPoint(this).Position;
				if (Math.Abs(position.X - tuple.Value.Item2.X) > 4.0 || Math.Abs(position.Y - tuple.Value.Item2.Y) > 4.0)
				{
					_batchEditPress = null;
				}
				else if (_batchEditPress == null && (e.KeyModifiers & VirtualKeyModifiers.Shift) == 0 && ((e.KeyModifiers & VirtualKeyModifiers.Control) != 0 || _selectedCells.Count > 1 || SelectedItems.Count > 0))
				{
					Diagnostic?.Invoke("release normalize current cell");
					CurrentCellSlot = null;
				}
			}
		}), handledEventsToo: true);
		BeginningEdit += (object? _, TableViewBeginningEditEventArgs e) =>
		{
			e.Cancel = true;
			object obj = ItemFor(e.Cell);
			if (obj != null && e.Column is DrawingValueColumn column)
			{
				if (e.EditingArgs is DoubleTappedRoutedEventArgs)
					BeginPointerDraft(e.Cell, obj, column);
				else
					BeginDraft(e.Cell, obj, column);
			}
		};
		CurrentCellChanged += (object _, DependencyPropertyChangedEventArgs _) =>
		{
			if (_editingCell != null && CurrentCellSlot != _editingCell.Slot)
			{
				FinishEdit();
			}
		};
		CellContextFlyoutOpening += (object? _, TableViewCellContextFlyoutEventArgs e) =>
		{
			CellContextFlyout = (EnableGridClipboard ? ContextMenu(e.Item, e.Cell, e.Cell.Column as DrawingValueColumn) : null);
		};
		RowContextFlyoutOpening += (object? _, TableViewRowContextFlyoutEventArgs e) =>
		{
			RowContextFlyout = (EnableGridClipboard ? ContextMenu(e.Item, e.Row, null) : null);
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			ReleaseScrollHold();
			FinishEdit();
		};
	}

	private void RefreshSelectionColors()
	{
		if (!IsLoaded || _refreshingSelectionColors)
		{
			return;
		}
		_refreshingSelectionColors = true;
		try
		{
			foreach (Border item in new Border[2] { _selectionColors, _validationColors }.OfType<Border>())
			{
				item.RequestedTheme = ((ActualTheme == ElementTheme.Dark) ? ElementTheme.Light : ElementTheme.Dark);
				item.RequestedTheme = ActualTheme;
			}
		}
		finally
		{
			_refreshingSelectionColors = false;
		}
		QueueRowPaint();
	}

	private void QueueRowPaint()
	{
		if (_rowPaintQueued)
		{
			return;
		}
		_rowPaintQueued = true;
		DispatcherQueue.TryEnqueue(() =>
		{
			_rowPaintQueued = false;
			if (!IsLoaded || _selectionColors == null)
			{
				return;
			}
			HashSet<object> hashSet = SelectedItems.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
			TableViewRow[] array = (from row in Descendants(this).OfType<TableViewRow>()
				where row.Index >= 0 && row.RowPresenter != null
				select row).ToArray();
			Diagnostic?.Invoke($"paint rows={array.Length} observed={_observedRows.Count} selected={hashSet.Count}");
			_paintingRows = true;
			try
			{
				TableViewRow[] array2 = array;
				foreach (TableViewRow tableViewRow in array2)
				{
					if (tableViewRow.Index < Items.Count)
					{
						object obj = Items[tableViewRow.Index];
						bool flag = hashSet.Contains(obj);
						(Brush, Brush) tuple = RowAppearance?.Invoke(obj) ?? (tableViewRow.Background, tableViewRow.Foreground);
						Brush brush = (flag ? _selectionColors.Background : (tuple.Item1 ?? Background));
						bool rowValidationError = HasRowValidationError?.Invoke(obj) == true;
						Brush normalForeground = flag ? ((TextBlock)_selectionColors.Child).Foreground : tuple.Item2 ?? Foreground;
						Brush brush2 = rowValidationError ? ValidationForeground(flag) ?? normalForeground : normalForeground;
						Panel panel = RowSurface(tableViewRow);
						if ((object)panel != null && !SameBrush(panel.Background, brush))
						{
							panel.Background = brush;
						}
						foreach (TableViewRowHeader item in Descendants(tableViewRow).OfType<TableViewRowHeader>())
						{
							string text = (tableViewRow.Index + 1).ToString();
							if (!object.Equals(item.Content, text))
							{
								item.Content = text;
							}
							Brush brush3 = (flag ? _selectionColors.Background : Background);
							if (!SameBrush(item.Background, brush3))
							{
								item.Background = brush3;
							}
							if (!SameBrush(item.Foreground, brush2))
							{
								item.Foreground = brush2;
							}
						}
						foreach (TableViewCell cell in tableViewRow.Cells)
						{
							if (_observedCells.Add(cell))
							{
								cell.RegisterPropertyChangedCallback(ContentControl.ContentProperty, (DependencyObject _, DependencyProperty _) =>
								{
									QueueRowPaint();
								});
							}
							bool toggleCell = cell.Column is DrawingValueColumn { TogglePath: not null };
							bool flag2 = !toggleCell && (flag || _selectedCells.Contains(cell.Slot));
							bool cellValidationError = rowValidationError ||
								(cell.Column is DrawingValueColumn { HasValidationError: { } hasValidationError } && hasValidationError(obj));
							Brush cellForeground = flag2 ? ((TextBlock)_selectionColors.Child).Foreground : brush2;
							Brush brush4 = cellValidationError ? ValidationForeground(flag2) ?? cellForeground : cellForeground;
							Brush brush5 = toggleCell ? (tuple.Item1 ?? Background) : (flag2 ? _selectionColors.Background : _emptyCellBackground);
							if (toggleCell)
							{
								brush4 = tuple.Item2 ?? Foreground;
							}
							if (!SameBrush(cell.Background, brush5))
							{
								cell.Background = brush5;
							}
							if (cell.ReadLocalValue(Control.ForegroundProperty) == DependencyProperty.UnsetValue || !SameBrush(cell.Foreground, brush4))
							{
								cell.Foreground = brush4;
							}
							if (cell.Content is TextBlock textBlock && !SameBrush(textBlock.Foreground, brush4))
							{
								textBlock.Foreground = brush4;
							}
						}
					}
				}
			}
			finally
			{
				_paintingRows = false;
			}
		});
	}

	private static bool SameBrush(Brush? first, Brush? second)
	{
		if ((object)first != second)
		{
			if (first is SolidColorBrush solidColorBrush && second is SolidColorBrush solidColorBrush2 && solidColorBrush.Color == solidColorBrush2.Color)
			{
				return solidColorBrush.Opacity == solidColorBrush2.Opacity;
			}
			return false;
		}
		return true;
	}

	internal void RefreshValidationColors()
	{
		RefreshSelectionColors();
	}

	internal Brush? ValidationForeground(bool selected)
	{
		if (!selected)
		{
			return _validationColors?.Background;
		}
		return _validationColors?.BorderBrush;
	}

	internal static Panel? RowSurface(TableViewRow row)
	{
		TableViewRowPresenter rowPresenter = row.RowPresenter;
		if ((object)rowPresenter == null)
		{
			return null;
		}
		return Descendants(rowPresenter).OfType<Panel>().FirstOrDefault();
	}

	private void OnRowTapped(object sender, TappedRoutedEventArgs e)
	{
		TableViewCell tableViewCell = null;
		TableViewRow tableViewRow = null;
		DependencyObject dependencyObject = e.OriginalSource as DependencyObject;
		while (dependencyObject != null && (object)dependencyObject != this)
		{
			if ((dependencyObject is TextBox || dependencyObject is ComboBox || dependencyObject is CheckBox || dependencyObject is Button))
			{
				return;
			}
			if (dependencyObject is TableViewCell tableViewCell2)
			{
				tableViewCell = tableViewCell2;
			}
			if (dependencyObject is TableViewRow tableViewRow2)
			{
				tableViewRow = tableViewRow2;
				break;
			}
			dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
		}
		if (!(tableViewRow == null) && IsEnabled)
		{
			Diagnostic?.Invoke($"tap row={tableViewRow.Index} cell={tableViewCell?.Slot} selectedCells={_selectedCells.Count} current={CurrentCellSlot}");
			if (tableViewCell?.Column is DrawingValueColumn { IsRowHeader: not false })
			{
				SelectColumnHeader(tableViewRow.Index, Down(VirtualKey.Control), Down(VirtualKey.Shift), fromPointer: true);
			}
			else if (tableViewCell != null)
			{
				KeepRowsAfterCellTap(tableViewCell);
			}
			else if (!Down(VirtualKey.Control) && !Down(VirtualKey.Shift))
			{
				SelectOnlyRow(tableViewRow.Index, tableViewCell?.Slot);
			}
		}
		static bool Down(VirtualKey key)
		{
			return (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
		}
	}

	internal void SelectOnlyRow(int index, TableViewCellSlot? slot = null)
	{
		if (index < 0 || index >= Items.Count || !IsEnabled)
		{
			return;
		}
		object obj = Items[index];
		_batchEditPress = null;
		if (_editingItem != null && _editingItem != obj)
		{
			FinishEdit();
		}
		ScrollViewer scrollViewer = Descendants(this).OfType<ScrollViewer>().FirstOrDefault();
		if (scrollViewer != null)
		{
			HoldScroll(scrollViewer);
		}
		if (SelectedItems.Count != 1 || SelectedItems[0] != obj)
		{
			IsChangingRowSelection = true;
			try
			{
				DeselectAll();
				SelectedItems.Clear();
				SelectedItem = obj;
			}
			finally
			{
				IsChangingRowSelection = false;
				RowSelectionUpdated?.Invoke(this, EventArgs.Empty);
			}
		}
		if (slot.HasValue)
		{
			CurrentCellSlot = slot;
		}
		QueueRowPaint();
		RestartScrollHold();
		RestoreHeldScroll();
	}

	internal void PreserveViewport(Action update)
	{
		ScrollViewer scrollViewer = Descendants(this).OfType<ScrollViewer>().FirstOrDefault();
		if (scrollViewer != null)
		{
			HoldScroll(scrollViewer);
		}
		try
		{
			update();
		}
		finally
		{
			RestartScrollHold();
			RestoreHeldScroll();
		}
	}

	internal void ChangeRowSelection(RowSelection command)
	{
		if (!IsEnabled)
		{
			return;
		}
		FinishEdit();
		_batchEditPress = null;
		ScrollViewer scrollViewer = Descendants(this).OfType<ScrollViewer>().FirstOrDefault();
		if (scrollViewer != null)
		{
			HoldScroll(scrollViewer);
		}
		HashSet<object> before = SelectedItems.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
		int[] array = (from value in Items.Cast<object>().Select((object item, int index) => (item: item, index: index))
			where command == RowSelection.All || (command == RowSelection.Invert && !before.Contains(value.item))
			select value.index).ToArray();
		IsChangingRowSelection = true;
		try
		{
			DeselectAll();
			SelectedItems.Clear();
			int num = 0;
			while (num < array.Length)
			{
				int num2 = array[num];
				int num3 = num2;
				while (++num < array.Length && array[num] == num3 + 1)
				{
					num3 = array[num];
				}
				SelectRange(new ItemIndexRange(num2, (uint)(num3 - num2 + 1)));
			}
			if (command == RowSelection.None)
			{
				CurrentCellSlot = null;
			}
		}
		finally
		{
			IsChangingRowSelection = false;
			RowSelectionUpdated?.Invoke(this, EventArgs.Empty);
			QueueRowPaint();
		}
		RestartScrollHold();
		RestoreHeldScroll();
	}

	private void HoldScroll(ScrollViewer scroll)
	{
		double heldX = _heldScroll == scroll ? _heldX : HorizontalOffset;
		double num = (((object)_heldScroll == scroll) ? _heldY : scroll.VerticalOffset);
		ReleaseScrollHold();
		_heldScroll = scroll;
		_heldX = heldX;
		_heldY = num;
		_scrollHoldLimit = Environment.TickCount64 + 1000;
		Diagnostic?.Invoke($"scroll hold y={num:0.0} actual={scroll.VerticalOffset:0.0}");
		scroll.ViewChanged += HeldViewChanged;
		if ((object)_scrollHoldTimer == null)
		{
			_scrollHoldTimer = DispatcherQueue.CreateTimer();
		}
		_scrollHoldTimer.IsRepeating = true;
		_scrollHoldTimer.Tick -= ScrollHoldExpired;
		_scrollHoldTimer.Tick += ScrollHoldExpired;
		RestartScrollHold();
	}

	private void RestartScrollHold()
	{
		if (!(_heldScroll == null) && !(_scrollHoldTimer == null))
		{
			_scrollHoldUntil = Environment.TickCount64 + 200;
			_scrollHoldTimer.Stop();
			_scrollHoldTimer.Interval = TimeSpan.FromMilliseconds(16L);
			_scrollHoldTimer.Start();
		}
	}

	private void ScrollHoldExpired(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
	{
		ScrollViewer heldScroll = _heldScroll;
		if ((object)heldScroll == null)
		{
			sender.Stop();
			return;
		}
		long tickCount = Environment.TickCount64;
		if (tickCount >= _scrollHoldLimit)
		{
			ReleaseScrollHold();
		}
		else if (HeldScrollMoved(heldScroll))
		{
			_scrollHoldUntil = tickCount + 100;
			RestoreHeldScroll();
		}
		else if (tickCount >= _scrollHoldUntil)
		{
			ReleaseScrollHold();
		}
	}

	private void HeldViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
	{
		if (_heldScroll is { } scroll && HeldScrollMoved(scroll))
		{
			Diagnostic?.Invoke($"scroll drift actual={scroll.VerticalOffset:0.0} target={_heldY:0.0}");
			RestartScrollHold();
			RestoreHeldScroll();
		}
	}

	private bool HeldScrollMoved(ScrollViewer scroll) =>
		Math.Abs(HorizontalOffset - Math.Min(_heldX, scroll.ScrollableWidth)) > 0.5 ||
		Math.Abs(scroll.VerticalOffset - Math.Min(_heldY, scroll.ScrollableHeight)) > 0.5;

	private void RestoreHeldScroll()
	{
		if (_restoreQueued)
		{
			return;
		}
		_restoreQueued = true;
		DispatcherQueue.TryEnqueue(() =>
		{
			_restoreQueued = false;
			ScrollViewer heldScroll = _heldScroll;
			if ((object)heldScroll != null && IsLoaded)
			{
				// WinUI.TableView uses one horizontal offset to arrange the header and row cells.
				double x = Math.Min(_heldX, heldScroll.ScrollableWidth);
				if (Math.Abs(HorizontalOffset - x) > 0.5)
					SetValue(HorizontalOffsetProperty, x);

				double y = Math.Min(_heldY, heldScroll.ScrollableHeight);
				if (Math.Abs(heldScroll.VerticalOffset - y) > 0.5)
					heldScroll.ChangeView(null, y, null, disableAnimation: true);
			}
		});
	}

	private void ReleaseScrollHold()
	{
		if (_heldScroll != null)
		{
			Diagnostic?.Invoke($"scroll release caller={new StackTrace().GetFrame(1)?.GetMethod()?.Name} actual={_heldScroll.VerticalOffset:0.0} target={_heldY:0.0}");
		}
		_scrollHoldTimer?.Stop();
		ScrollViewer heldScroll = _heldScroll;
		if ((object)heldScroll != null)
		{
			heldScroll.ViewChanged -= HeldViewChanged;
		}
		_heldScroll = null;
	}

	internal IReadOnlyList<Button> SelectionButtons(string tagPrefix, Func<object, bool>? isChecked = null, Action<object, bool>? setChecked = null)
	{
		bool checkboxes = isChecked != null && setChecked != null;
		(string, RowSelection)[] array = ((!checkboxes) ? new (string, RowSelection)[3]
		{
			("全选行", RowSelection.All),
			("反选行", RowSelection.Invert),
			("取消行选择", RowSelection.None)
		} : new (string, RowSelection)[3]
		{
			("全选", RowSelection.All),
			("反选", RowSelection.Invert),
			("全不选", RowSelection.None)
		});
		Button[] buttons = array.Select(((string Title, RowSelection Command) value) => new Button
		{
			Content = UiText.L(value.Title),
			Tag = tagPrefix + value.Command,
			Height = 28.0,
			MinHeight = 28.0,
			Padding = new Thickness(8.0, 1.0, 8.0, 1.0),
			FontSize = UiTypography.Compact
		}).ToArray();
		for (int num = 0; num < buttons.Length; num++)
		{
			RowSelection command = array[num].Item2;
			buttons[num].Click += (object _, RoutedEventArgs _) =>
			{
				if (checkboxes)
				{
					FinishEdit();
					PreserveViewport(() =>
					{
						foreach (object item in Items.Cast<object>())
						{
							setChecked(item, command == RowSelection.All || (command == RowSelection.Invert && !isChecked(item)));
						}
					});
				}
				else
				{
					ChangeRowSelection(command);
					Focus(FocusState.Programmatic);
				}
			};
			ToolTipService.SetToolTip(buttons[num], UiText.L(checkboxes ? "仅改变复选框勾选，不改变行或单元格选择。" : "仅改变当前列表的行选择，用于批量修改，不改变输出范围。"));
		}
		RowSelectionUpdated += (object? _, EventArgs _) =>
		{
			State();
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			State();
		};
		RegisterPropertyChangedCallback(Control.IsEnabledProperty, (DependencyObject _, DependencyProperty _) =>
		{
			State();
		});
		if (ItemsSource is INotifyCollectionChanged notifyCollectionChanged)
		{
			notifyCollectionChanged.CollectionChanged += (object? _, NotifyCollectionChangedEventArgs _) =>
			{
				ReleaseScrollHold();
				State();
			};
		}
		State();
		return buttons;
		void State()
		{
			for (int i = 0; i < buttons.Length; i++)
			{
				buttons[i].IsEnabled = IsEnabled && Items.Count > 0 && (checkboxes || i != 2 || SelectedItems.Count > 0 || _selectedCells.Count > 0);
			}
		}
	}

	internal static DrawingTableView Create(FrameworkElement owner, string tag)
	{
		DrawingTableView drawingTableView = new DrawingTableView
		{
			Tag = tag
		};
		ToolTipService.SetToolTip(drawingTableView, UiText.L("点击单元格选择，点击行标题选整行；Ctrl 多选，Shift 连选。双击或 F2 编辑，Ctrl+X/C/V 剪切、复制、粘贴。"));
		return drawingTableView;
	}

	private const double WideScrollBarSize = 24.0;
	private const double WideScrollBarGutter = WideScrollBarSize + 2.0;

	internal void EnableWideScrollBars()
	{
		if (GetTemplateChild("ScrollViewer") is not ScrollViewer scroll)
			return;

		// TableView 1.4 overlays its scrollbars. Match the header and viewport gutters to their new size.
		scroll.Padding = new Thickness(0, 0, WideScrollBarGutter, WideScrollBarGutter);
		if (GetTemplateChild("HeaderRow") is FrameworkElement header)
			header.Margin = new Thickness(0, 0, WideScrollBarGutter, 0);

		var template = (ControlTemplate)Resources["WideScrollBar"];
		foreach (ScrollBar bar in Descendants(scroll).OfType<ScrollBar>()
			.Where(bar => bar.Name is "VerticalScrollBar" or "HorizontalScrollBar2"))
		{
			if (bar.Orientation == Orientation.Vertical)
			{
				bar.Width = WideScrollBarSize;
			}
			else
			{
				bar.Height = WideScrollBarSize;
				// TableView's separate horizontal bar does not inherit the ScrollViewer page step.
				bar.SetBinding(RangeBase.LargeChangeProperty, new Binding
				{
					Source = bar,
					Path = new PropertyPath(nameof(ScrollBar.ViewportSize))
				});
			}
			bar.Template = template;
		}
	}

	internal IReadOnlyList<object> CaptureEditingItems(object item, DrawingValueColumn column)
	{
		return EditingSelection(item, column);
	}

	internal void RememberBatchEditPress(TableViewCell? cell)
	{
		if (!BatchEditSelectedRows || cell?.Column is not DrawingValueColumn { Write: not null, IsReadOnly: false } column ||
			ItemFor(cell) is not { } item || column.CanEdit?.Invoke(item) == false)
		{
			_batchEditPress = null;
			return;
		}

		long now = Environment.TickCount64;
		if (SelectedItems.Count > 1 && SelectedItems.Contains(item))
			_batchEditPress = (item, column, SelectedItems.Cast<object>().ToArray(), now);
		else if (_batchEditPress is not { } previous || previous.Item != item || previous.Column != column ||
			now - previous.Time > GetDoubleClickTime())
			_batchEditPress = null;
	}

	internal void KeepRowsAfterCellTap(TableViewCell cell)
	{
		if (BatchRowsFor(cell, ItemFor(cell), cell.Column) is not { } rows)
		{
			return;
		}

		// TableView changes from row selection to cell selection before the tap bubbles here.
		PreserveViewport(() =>
		{
			RestoreBatchRows(rows);
			CurrentCellSlot = cell.Slot;
		});
	}

	private object[]? BatchRowsFor(TableViewCell cell, object? item, TableViewColumn? column)
	{
		return _batchEditPress is { } batch && batch.Item == item && batch.Column == column &&
			ItemFor(cell) == item && Environment.TickCount64 - batch.Time <= GetDoubleClickTime() ? batch.Rows : null;
	}

	internal void BeginPointerDraft(TableViewCell cell, object item, DrawingValueColumn column)
	{
		var rows = BatchRowsFor(cell, item, column);
		_batchEditPress = null;
		BeginDraft(cell, item, column, rows);
	}

	private void RestoreBatchRows(IReadOnlyList<object> rows)
	{
		var wanted = rows.ToHashSet(ReferenceEqualityComparer.Instance);
		if (wanted.SetEquals(SelectedItems.Cast<object>()))
		{
			return;
		}
		int[] indices = Items.Cast<object>().Select((item, index) => (item, index))
			.Where(entry => wanted.Contains(entry.item)).Select(entry => entry.index).ToArray();
		IsChangingRowSelection = true;
		try
		{
			DeselectAll();
			SelectedItems.Clear();
			_selectedCells.Clear();
			for (int i = 0; i < indices.Length;)
			{
				int first = indices[i];
				int last = first;
				while (++i < indices.Length && indices[i] == last + 1)
					last = indices[i];
				SelectRange(new ItemIndexRange(first, (uint)(last - first + 1)));
			}
		}
		finally
		{
			IsChangingRowSelection = false;
			RowSelectionUpdated?.Invoke(this, EventArgs.Empty);
		}
		QueueRowPaint();
	}

	internal void BeginDraft(TableViewCell cell, object item, DrawingValueColumn column, IReadOnlyList<object>? editingItems = null)
	{
		Diagnostic?.Invoke($"begin slot={cell.Slot} enabled={IsEnabled} readonly={column.IsReadOnly} editable={column.CanEdit?.Invoke(item)}");
		if (!IsEnabled || column.IsReadOnly || column.Write == null)
		{
			return;
		}
		Func<object, bool>? canEdit = column.CanEdit;
		if (canEdit != null && !canEdit(item))
		{
			return;
		}
		ReleaseScrollHold();
		ScrollViewer scrollViewer = Descendants(this).OfType<ScrollViewer>().FirstOrDefault();
		if (scrollViewer != null)
		{
			HoldScroll(scrollViewer);
		}
		if ((object)cell == _editingCell)
		{
			return;
		}
		object[] array = (editingItems ?? CaptureEditingItems(item, column)).Where(Items.Contains).Distinct(ReferenceEqualityComparer.Instance).ToArray();
		if (!array.Contains(item, ReferenceEqualityComparer.Instance))
		{
			array = new object[1] { item };
		}
		FinishEdit();
		if (BatchEditSelectedRows && array.Length > 1 && _selectedCells.Count <= 1)
		{
			RestoreBatchRows(array);
		}
		CurrentCellSlot = cell.Slot;
		EditingItems = array;
		_editingCell = cell;
		_editingColumn = column;
		_editingItem = item;
		var draft = column.GenerateEditingElement(cell, item);
		_editor = draft;
		var composition = draft is TextBox input ? new TextInputComposition(input) : null;
		_editorComposition = composition;
		draft.Loaded += (object _, RoutedEventArgs _) =>
		{
			if (!ReferenceEquals(_editor, draft))
				return;
			if (draft is TextBox textBox)
			{
				if (Descendants(textBox).OfType<Button>().FirstOrDefault(button => button.Name == "DeleteButton") is { } clear)
				{
					clear.Width = 0;
					clear.MinWidth = 0;
				}
				textBox.Focus(FocusState.Programmatic);
				textBox.SelectAll();
			}
			else
			{
				draft.Focus(FocusState.Programmatic);
			}
		};
		draft.PreviewKeyDown += (object _, KeyRoutedEventArgs e) =>
		{
			if (!ReferenceEquals(_editor, draft) || (composition?.OwnsKey(e) ?? TextInputComposition.IsCompositionKey(e)))
				return;
			if (HandleEditingKey(e.Key))
			{
				e.Handled = true;
			}
			else if (e.Key == VirtualKey.Tab)
			{
				FinishEdit();
			}
		};
		draft.LostFocus += (object _, RoutedEventArgs _) =>
		{
			DispatcherQueue.TryEnqueue(() =>
			{
				if ((object)_editor == draft && !_openingChoice && !(_editor is ComboBox { IsDropDownOpen: not false }) && _editor != null && !Contains(_editor, FocusManager.GetFocusedElement(XamlRoot) as DependencyObject))
				{
					FinishEdit();
				}
			});
		};
		if (draft is ComboBox combo)
		{
			combo.DropDownClosed += (object? _, object _) =>
			{
				DispatcherQueue.TryEnqueue(() =>
				{
					if ((object)_editor == combo && !combo.IsDropDownOpen)
					{
						FinishEdit();
					}
				});
			};
		}
		cell.Content = draft;
		RestartScrollHold();
		RestoreHeldScroll();
	}

	internal void OpenChoice(TableViewCell cell, object item, DrawingValueColumn column, IReadOnlyList<object>? editingItems = null)
	{
		_openingChoice = true;
		BeginDraft(cell, item, column, editingItems);
		FrameworkElement editor = _editor;
		ComboBox combo = editor as ComboBox;
		if ((object)combo != null)
		{
			_openingChoice = true;
			if (combo.IsLoaded)
			{
				Open();
				return;
			}
			combo.Loaded += (object _, RoutedEventArgs _) =>
			{
				DispatcherQueue.TryEnqueue(Open);
			};
		}
		else
		{
			_openingChoice = false;
		}
		void Open()
		{
			if ((object)_editor != combo)
			{
				_openingChoice = false;
			}
			else
			{
				combo.Focus(FocusState.Programmatic);
				combo.IsDropDownOpen = true;
				DispatcherQueue.TryEnqueue(() =>
				{
					_openingChoice = false;
				});
			}
		}
	}

	public void FinishEdit(bool commit = true, bool confirmBatchValue = false)
	{
		if (_finishing || _editor == null || _editingCell == null || _editingColumn == null || _editingItem == null)
		{
			return;
		}
		Diagnostic?.Invoke($"finish commit={commit} slot={_editingCell.Slot} caller={new StackTrace().GetFrame(1)?.GetMethod()?.Name}");
		_finishing = true;
		TableViewCell editingCell = _editingCell;
		DrawingValueColumn editingColumn = _editingColumn;
		object editingItem = _editingItem;
		FrameworkElement editor = _editor;
		_editor = null;
		_editorComposition?.Dispose();
		_editorComposition = null;
		_editingCell = null;
		_editingColumn = null;
		_editingItem = null;
		_openingChoice = false;
		try
		{
			if (commit)
			{
				object? value = editor is ComboBox choice ? choice.SelectedItem : ((TextBox)editor).Text;
				if (confirmBatchValue || !BatchEditSelectedRows || EditingItems.Count < 2 ||
					!Equals(value, editor is ComboBox ? editingColumn.Choice?.Invoke(editingItem) : editingColumn.Read(editingItem)))
					editingColumn.Write?.Invoke(editingItem, value, EditingItems);
			}
			if (ItemFor(editingCell) == editingItem)
			{
				editingCell.Content = editingColumn.GenerateElement(editingCell, editingItem);
			}
		}
		finally
		{
			EditingItems = Array.Empty<object>();
			_finishing = false;
			RestartScrollHold();
			RestoreHeldScroll();
		}
	}

	public new string GetSelectedClipboardContent(bool includeHeaders, char separator = '\t')
	{
		return ClipboardText(includeHeaders, separator);
	}

	private MenuFlyout ContextMenu(object item, FrameworkElement anchor, DrawingValueColumn? column)
	{
		FinishEdit();
		IReadOnlyList<object> selectedRows = RowsSelectedForRemoval();
		IReadOnlyList<object> commandRows = selectedRows.Contains(item, ReferenceEqualityComparer.Instance) ? selectedRows : [item];
		TableViewCellSlot? tableViewCellSlot = ((anchor is TableViewCell tableViewCell) ? new TableViewCellSlot?(tableViewCell.Slot) : ((TableViewCellSlot?)null));
		if (tableViewCellSlot.HasValue)
		{
			TableViewCellSlot valueOrDefault = tableViewCellSlot.GetValueOrDefault();
			if (!SelectionCells().Contains(valueOrDefault))
			{
				DeselectAll();
				_selectedCells.Clear();
				CurrentCellSlot = valueOrDefault;
			}
		}
		MenuFlyout menu = new MenuFlyout();
		AppendRowCommands?.Invoke(menu, commandRows);
		if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
		if (RemoveRows is { } removeRows)
		{
			Add("从清单移除", () => removeRows(commandRows));
			menu.Items.Add(new MenuFlyoutSeparator());
		}
		Add("复制", () =>
		{
			UiCommand.Start(() => ExecuteClipboardAsync(GridClipboardCommand.Copy));
		});
		Add("复制（含标题）", () =>
		{
			UiCommand.Start(() => ExecuteClipboardAsync(GridClipboardCommand.CopyWithHeaders));
		});
		Add("剪切", () =>
		{
			UiCommand.Start(() => ExecuteClipboardAsync(GridClipboardCommand.Cut));
		});
		Add("粘贴", () =>
		{
			UiCommand.Start(() => ExecuteClipboardAsync(GridClipboardCommand.Paste));
		});
		if (column != null)
		{
			Add("复制单元格", () =>
			{
				CopyText(TabularClipboard.Format([new string[1] { column.Read(item) }]));
			});
			if (column.Write != null)
			{
				Func<object, bool>? canEdit = column.CanEdit;
				if (canEdit == null || canEdit(item))
				{
					TableViewCell cell = anchor as TableViewCell;
					if ((object)cell != null)
					{
						Add("编辑", () =>
						{
							DispatcherQueue.TryEnqueue(() =>
							{
								BeginDraft(cell, item, column);
							});
						});
					}
				}
			}
		}
		return menu;
		void Add(string title, Action action)
		{
			MenuFlyoutItem menuFlyoutItem = new MenuFlyoutItem
			{
				Text = UiText.L(title)
			};
			menuFlyoutItem.Click += (object _, RoutedEventArgs _) =>
			{
				try
				{
					action();
				}
				catch (Exception ex)
				{
					ClipboardMessage?.Invoke(UiText.L("无法完成表格剪贴板操作：") + ex.Message);
				}
			};
			menu.Items.Add(menuFlyoutItem);
		}
	}

	private static void CopyText(string text)
	{
		DataPackage dataPackage = new DataPackage();
		dataPackage.SetText(text);
		Clipboard.SetContent(dataPackage);
	}

	protected override void OnKeyDown(KeyRoutedEventArgs e)
	{
		Diagnostic?.Invoke($"key={e.Key} draft={_editor != null} slot={CurrentCellSlot}");
		if (Items.Count != 0 && Columns.Count != 0 && !(_editor != null))
		{
			if ((InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0 && TryGridClipboardKey(e.Key, (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0))
			{
				e.Handled = true;
			}
			else if (HandleEditingKey(e.Key))
			{
				e.Handled = true;
			}
			else
			{
				base.OnKeyDown(e);
			}
		}
	}

	internal bool HandleEditingKey(VirtualKey key)
	{
		if (_editorComposition?.IsActive == true)
			return false;
		if (key == VirtualKey.F2 && _editor == null)
		{
			TableViewCellSlot? currentCellSlot = CurrentCellSlot;
			object obj;
			if (currentCellSlot.HasValue)
			{
				TableViewCellSlot slot = currentCellSlot.GetValueOrDefault();
				obj = Descendants(this).OfType<TableViewCell>().FirstOrDefault((TableViewCell c) => c.Slot == slot);
			}
			else
			{
				obj = null;
			}
			TableViewCell tableViewCell = (TableViewCell)obj;
			if (tableViewCell == null)
			{
				DependencyObject dependencyObject = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
				while (dependencyObject != null && (object)dependencyObject != this)
				{
					if (dependencyObject is TableViewCell tableViewCell2)
					{
						tableViewCell = tableViewCell2;
						break;
					}
					dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
				}
			}
			Diagnostic?.Invoke($"F2 target={tableViewCell?.Slot} column={tableViewCell?.Column?.GetType().Name} item={tableViewCell?.Row?.Content?.GetType().Name}");
			if (tableViewCell != null)
			{
				object obj2 = ItemFor(tableViewCell);
				if (obj2 != null && tableViewCell.Column is DrawingValueColumn column)
				{
					BeginDraft(tableViewCell, obj2, column);
				}
			}
			return true;
		}
		bool flag = _editor != null;
		if (flag)
		{
			bool flag2 = ((key == VirtualKey.Enter || key == VirtualKey.Escape));
			flag = flag2;
		}
		if (flag)
		{
			TableViewCell? editingCell = _editingCell;
			FinishEdit(key != VirtualKey.Escape, confirmBatchValue: key == VirtualKey.Enter);
			editingCell?.Focus(FocusState.Programmatic);
			return true;
		}
		return false;
	}

	private static bool Contains(DependencyObject parent, DependencyObject? child)
	{
		DependencyObject dependencyObject = child;
		while (dependencyObject != null)
		{
			if ((object)dependencyObject == parent)
			{
				return true;
			}
			dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
		}
		return false;
	}

	private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
	{
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(parent, i);
			yield return child;
			foreach (DependencyObject item in Descendants(child))
			{
				yield return item;
			}
		}
	}

	private object? ItemFor(TableViewCell cell)
	{
		if (cell.Slot.Row < 0 || cell.Slot.Row >= Items.Count)
		{
			return null;
		}
		return Items[cell.Slot.Row];
	}

	internal static void Synchronize<T>(ObservableCollection<T> target, IReadOnlyList<T> desired) where T : class
	{
		HashSet<object> hashSet = desired.ToHashSet(ReferenceEqualityComparer.Instance);
		for (int num = target.Count - 1; num >= 0; num--)
		{
			if (!hashSet.Contains(target[num]))
			{
				target.RemoveAt(num);
			}
		}
		for (int i = 0; i < desired.Count; i++)
		{
			if (i >= target.Count || target[i] != desired[i])
			{
				int num2 = target.IndexOf(desired[i]);
				if (num2 >= 0)
				{
					target.Move(num2, i);
				}
				else
				{
					target.Insert(i, desired[i]);
				}
			}
		}
	}
}
