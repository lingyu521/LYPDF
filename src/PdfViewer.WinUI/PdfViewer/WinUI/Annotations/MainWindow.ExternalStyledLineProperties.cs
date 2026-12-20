using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Localization;
using PdfViewer.WinUI.Sessions;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private const double MinStyledLineWidthPt = 0.01;
	private const double MaxStyledLineWidthPt = 20;

	private readonly record struct StyledLinePropertyTarget(
		TabSession Session, PdfDocument Document, int SelectionPress, ExternalPdfAnnotation Markup)
	{
		public bool MatchesSelection(StyledLinePropertyTarget? other) =>
			other is { } selected && Session == selected.Session && SelectionPress == selected.SelectionPress &&
			Markup.Page == selected.Markup.Page && Markup.Index == selected.Markup.Index &&
			Markup.Subtype == selected.Markup.Subtype;
	}

	private bool _updatingStyledLineProperties;
	private StyledLinePropertyTarget? _styledLineWidthTarget;
	private StyledLinePropertyTarget? _applyingStyledLineProperty;
	private Task _styledLinePropertyQueue = Task.CompletedTask;
	private ComboBoxItem? _styledLineCurrentColorItem;

	private StyledLinePropertyTarget? CurrentStyledLinePropertyTarget(bool allowPending = true)
	{
		if (_selSpec != null || _doc is not { IsDisposed: false } document)
			return null;
		if (ExternalPointerMarkup is { IsStyledLine: true } markup)
			return new(_s, document, _externalPointerPress, markup);
		if (allowPending && _applyingStyledLineProperty is { } pending && pending.Session == _s &&
			pending.SelectionPress == _externalPointerPress && pending.Markup.Page == _page)
			return pending;
		return null;
	}

	private void InitStyledLinePropertyGroup()
	{
		PropStyledLineWidth.Header = $"{UiText.L("线宽")} (pt)";
		ToolTipService.SetToolTip(PropStyledLineWidth, "0.01–20 pt");
	}

	private void RefreshStyledLinePropertyGroup()
	{
		var target = CurrentStyledLinePropertyTarget();
		PropStyledLineGroup.Visibility = target.HasValue ? Visibility.Visible : Visibility.Collapsed;
		if (target is not { } selected)
		{
			_styledLineWidthTarget = null;
			return;
		}

		_updatingStyledLineProperties = true;
		try
		{
			if (PropStyledLineColor.Items.Count == 0) FillColorCombo(PropStyledLineColor);
			var markup = selected.Markup;
			bool editable = markup.CanEditStyledLineAppearance && selected.Document.CanChangeExternalAnnotationLocks;
			PropStyledLineName.Text = string.IsNullOrWhiteSpace(markup.StyledLineName) ? "—" : markup.StyledLineName;
			PropStyledLineWidth.IsReadOnly = !editable;
			bool editingWidth = editable && PropStyledLineWidth.FocusState != FocusState.Unfocused;
			if (!editingWidth || !selected.MatchesSelection(_styledLineWidthTarget))
				PropStyledLineWidth.Text = FormatStyledLineWidth(markup);
			_styledLineWidthTarget = editingWidth ? selected : null;

			if (_styledLineCurrentColorItem != null)
				PropStyledLineColor.Items.Remove(_styledLineCurrentColorItem);
			_styledLineCurrentColorItem = null;
			PropStyledLineColor.IsEnabled = editable;
			if (markup.StrokeColor is uint stroke)
			{
				SelectAciItem(PropStyledLineColor, stroke);
				if (PropStyledLineColor.SelectedIndex < 0)
				{
					_styledLineCurrentColorItem = ColorItem(null, stroke & 0xFFFFFF);
					PropStyledLineColor.Items.Insert(0, _styledLineCurrentColorItem);
					PropStyledLineColor.SelectedItem = _styledLineCurrentColorItem;
				}
			}
			else
				PropStyledLineColor.SelectedIndex = -1;
		}
		finally
		{
			_updatingStyledLineProperties = false;
		}
	}

	private static string FormatStyledLineWidth(ExternalPdfAnnotation markup) =>
		markup.LineWidth?.ToString("0.####", CultureInfo.InvariantCulture) ?? "—";

	private static bool TryParseStyledLineWidth(string text, out double width)
	{
		string value = text.Trim().Replace('．', '.');
		if (value.EndsWith("pt", StringComparison.OrdinalIgnoreCase))
			value = value[..^2].TrimEnd();
		return (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out width) ||
				double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out width)) &&
			width is >= MinStyledLineWidthPt and <= MaxStyledLineWidthPt;
	}

	private void PropStyledLineWidth_GotFocus(object sender, RoutedEventArgs e) =>
		_styledLineWidthTarget = CurrentStyledLinePropertyTarget();

	private async void PropStyledLineWidth_KeyDown(object sender, KeyRoutedEventArgs e)
	{
		if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape))
			return;
		e.Handled = true;
		await CommitStyledLineWidthAsync(_styledLineWidthTarget, rollback: e.Key == VirtualKey.Escape);
	}

	private async void PropStyledLineWidth_LostFocus(object sender, RoutedEventArgs e)
	{
		var target = _styledLineWidthTarget;
		_styledLineWidthTarget = null;
		await CommitStyledLineWidthAsync(target);
	}

	private async Task CommitStyledLineWidthAsync(StyledLinePropertyTarget? target, bool rollback = false)
	{
		if (_updatingStyledLineProperties || PropStyledLineWidth.IsReadOnly ||
			target is not { } selected || !selected.MatchesSelection(CurrentStyledLinePropertyTarget()))
			return;
		string actual = FormatStyledLineWidth(selected.Markup);
		if (rollback || (_styledLinePropertyQueue.IsCompleted && PropStyledLineWidth.Text.Trim() == actual))
		{
			PropStyledLineWidth.Text = actual;
			return;
		}
		if (!TryParseStyledLineWidth(PropStyledLineWidth.Text, out double width))
		{
			TxtStatus.Text = UiText.L("设置数值无效。");
			PropStyledLineWidth.Text = actual;
			return;
		}

		string submitted = width.ToString("0.####", CultureInfo.InvariantCulture);
		PropStyledLineWidth.Text = submitted;
		if (!await ApplyStyledLinePropertyAsync(selected, width, null) &&
			PropStyledLineWidth.Text == submitted &&
			CurrentStyledLinePropertyTarget() is { } current && selected.MatchesSelection(current))
			PropStyledLineWidth.Text = FormatStyledLineWidth(current.Markup);
	}

	private async void PropStyledLineColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_propUpdating || _updatingStyledLineProperties || !PropStyledLineColor.IsEnabled ||
			CurrentStyledLinePropertyTarget() is not { } target ||
			PropStyledLineColor.SelectedItem is not ComboBoxItem { Tag: uint stroke })
			return;

		if (stroke == 33554431u)
		{
			await _styledLinePropertyQueue;
			if (CurrentStyledLinePropertyTarget() is not { } current || !target.MatchesSelection(current))
				return;
			Task<bool>? operation = null;
			await PickCustomAsync(color => operation = ApplyStyledLinePropertyAsync(current, null, color),
				current.Markup.StrokeColor ?? current.Markup.Color);
			if (operation != null)
				await operation;
		}
		else
			await ApplyStyledLinePropertyAsync(target, null, stroke);

		if (target.MatchesSelection(CurrentStyledLinePropertyTarget()))
			RefreshStyledLinePropertyGroup();
	}

	private Task<bool> ApplyStyledLinePropertyAsync(StyledLinePropertyTarget target, double? width, uint? stroke)
	{
		var operation = ApplyStyledLinePropertyAfterAsync(_styledLinePropertyQueue, target, width, stroke);
		_styledLinePropertyQueue = operation;
		return operation;
	}

	private async Task<bool> ApplyStyledLinePropertyAfterAsync(Task precedingEdit, StyledLinePropertyTarget selection,
		double? width, uint? stroke)
	{
		// A width blur and color selection can arrive before the first snapshot has replaced the document.
		await precedingEdit;
		if (CurrentStyledLinePropertyTarget(allowPending: false) is not { } target ||
			!selection.MatchesSelection(target) || !target.Markup.CanEditStyledLineAppearance || !AnnotationOrderAvailable)
			return false;

		if (width.HasValue && target.Markup.LineWidth == width)
			width = null;
		if (stroke.HasValue && target.Markup.StrokeColor is { } previous && ((previous ^ stroke.Value) & 0xFFFFFF) == 0)
			stroke = null;
		if (!width.HasValue && !stroke.HasValue)
			return false;

		_applyingStyledLineProperty = target;
		try
		{
			bool applied = await ApplyExternalAnnotationChangeAsync(target.Document, [target.Markup], fromList: false,
				UiText.L(width.HasValue ? "线宽" : "线条颜色"),
				copy => copy.SetExternalStyledLineAppearance(target.Markup, width, stroke),
				restorePointerSelection: true);
			if (applied && target.MatchesSelection(CurrentStyledLinePropertyTarget()))
				TxtStatus.Text = UiText.L("批注属性已更新。");
			return applied;
		}
		finally
		{
			_applyingStyledLineProperty = null;
			RefreshStyledLinePropertyGroup();
		}
	}

	private void ShowExternalStyledLineProperties()
	{
		if ((CurrentStyledLinePropertyTarget().HasValue || ExternalPointerMarkup is { IsImageMarkup: true }) &&
			(_annotationSideTab != 3 || _sidePanelCollapsed || _annotationPaneCollapsed))
			SelectPanelTab(3);
	}

	private bool SelectStyledLineFromAnnotationList(AnnoRow[] rows)
	{
		if (rows is not [{ External: { } selected }] || (!selected.IsStyledLine && !selected.IsImageMarkup) ||
			_doc is not { IsDisposed: false } document)
			return false;
		if (document.LoadedExternalAnnotations?.Contains(selected) != true)
		{
			// While the replacement inventory loads, the visible list still belongs to the previous snapshot.
			if (_applyingStyledLineProperty is not { } pending || pending.Session != _s ||
				_annotationRowSession != _s || _annotationRowExternalItems?.Contains(selected) != true)
				return false;
			var live = document.LoadedExternalAnnotations?.FirstOrDefault(item =>
				item.Page == selected.Page && item.Index == selected.Index && item.Subtype == selected.Subtype);
			if (live == null)
				document = pending.Document;
			else
				selected = live;
		}
		if (_externalPointerSelection?.Markup != selected || _selSpec != null)
		{
			ClearExternalPointerSelection(keepListSelection: true);
			if (selected.Page != _page)
				GoToPage(selected.Page);
			if (selected.Page != _page)
				return true;
			SelectAnnot(null);
			SetExternalPointerMarkup(document, selected);
		}
		ShowExternalStyledLineProperties();
		return true;
	}
}
