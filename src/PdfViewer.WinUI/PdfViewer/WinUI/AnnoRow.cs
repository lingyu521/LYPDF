using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed class AnnoRow : INotifyPropertyChanged
{
	public string Key { get; set; } = "";

	// External rows have no editable model. Only create a fallback if requested.
	private AnnotSpec? _spec;
	public AnnotSpec Spec { get => _spec ??= new AnnotSpec(); set => _spec = value; }

	public ExternalPdfAnnotation? External { get; init; }

	public List<AnnotSpec> Members { get; set; } = new List<AnnotSpec>();

	public int Page { get; set; }

	public string Text { get; set; } = "";

	public string NameText { get; set; } = "";

	public string KindText { get; set; } = "";

	public string AuthorText { get; set; } = "";

	public string CategoryText { get; set; } = "";

	public string ValueText { get; set; } = "";

	public string UnitText { get; set; } = "";

	public string IssueText { get; set; } = "";

	public System.DateTime? Created { get; set; }

	public string CreatedText => Created?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "—";

	public string PageText => (Page + 1).ToString(CultureInfo.InvariantCulture);

	public bool Locked { get; set; }

	public bool IsGroup { get; set; }

	public bool Expanded { get; set; }

	public int Depth { get; set; }

	public int ReplyCount { get; set; }

	public Thickness Indent => new Thickness(Depth * 18, 0.0, 0.0, 0.0);

	public Visibility GroupVisibility
	{
		get
		{
			if (!IsGroup)
			{
				return Visibility.Collapsed;
			}
			return Visibility.Visible;
		}
	}

	public Visibility ReplyVisibility
	{
		get
		{
			if (External != null)
			{
				return Visibility.Collapsed;
			}
			return Visibility.Visible;
		}
	}

	public string ReplyLabel => ReplyCount == 0 ? UiText.L("回复") : UiText.LF($"回复 {ReplyCount}");

	public string ExpandGlyph
	{
		get
		{
			if (!Expanded)
			{
				return "▸";
			}
			return "▾";
		}
	}

	public string LockCaption
	{
		get
		{
			if (External != null)
			{
			return Locked ? UiText.L("外部批注已锁定") : UiText.L("外部批注属性只读");
			}
			if (!Locked)
			{
				return UiText.L("锁定批注");
			}
			return UiText.L("解锁批注");
		}
	}

	public Geometry LockGeometry => (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), MainWindow.AnnotationLockPath(Locked));

	// The list is virtualized. Keep only the color until XAML binds a visible cell.
	private uint _swatchColor = 0xff808080;
	private Brush? _swatch;
	internal uint SwatchColor
	{
		get => _swatchColor;
		set
		{
			if (_swatchColor == value) return;
			_swatchColor = value;
			_swatch = null;
		}
	}

	internal bool HasMaterializedSwatch => _swatch != null;

	public Brush Swatch => _swatch ??= MainWindow.BrushFromArgb(_swatchColor);

	public event PropertyChangedEventHandler? PropertyChanged;

	public void Refresh()
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
	}
}
