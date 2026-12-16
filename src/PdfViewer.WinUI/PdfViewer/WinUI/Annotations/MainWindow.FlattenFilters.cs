// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private static (string Category, string Label) FlattenLabel(string key)
	{
		if (key.StartsWith("draft:") && Enum.TryParse<DraftKind>(key[6..], out var draft) &&
			DraftingSymbols.Tools.FirstOrDefault(t => t.Kind == draft) is { } tool)
		{
			var group = DraftCategory(tool);
			return (FlatText("建筑标注 · ", "Symbols · ") + FlatText(group.Zh, group.En), DraftName(tool));
		}
		if (key.StartsWith("measure:") && Enum.TryParse<MeasurementKind>(key[8..], out var kind))
			return (FlatText("测量", "Measurements"), UiText.L(MeasurementGeometry.Name(kind)));
		var category = key switch
		{
			"arrowNote" or "cloudNote" or "text" => FlatText("文字与引注", "Text and callouts"),
			"highlight" or "underline" or "squiggly" or "strikeout" or "caret" => FlatText("文本标记", "Text markup"),
			"image" or "stamp" or "snapshot" => FlatText("图片与图章", "Images and stamps"),
			"group" or "revu" => FlatText("批注组", "Groups"),
			"external" or "erase" => FlatText("其他", "Other"),
			_ => FlatText("线条与图形", "Lines and shapes")
		};
		return (category, key switch
		{
			"arrowNote" => ToolName(ArrowCalloutTool), "cloudNote" => ToolName(CloudCalloutTool),
			"image" => UiText.L("图片"), "group" => FlatText("普通批注组", "Annotation group"),
			"revu" => FlatText("Revu 批注组", "Revu group"), "caret" => FlatText("插入符号", "Caret"),
			"external" => FlatText("外部批注", "External markup"), _ => ToolName(key)
		});
	}

	private static string FlattenAuthor(string author) => author.Length == 0 ? FlatText("未署名", "Unnamed") : author;
	private static Button FlatAction(string label, Action invoke)
	{
		var button = new Button { Content = label, Padding = new Thickness(7,1,7,2), MinHeight = 25, MinWidth = 0, FontSize = 12 };
		button.Click += (_, _) => invoke();
		return button;
	}

	private static class FlatMetrics
	{
		internal static readonly bool EnlargedText = new Windows.UI.ViewManagement.UISettings().TextScaleFactor > 1;
	}

	private static CheckBox FlatCheck(string text, bool? value, int height = 23)
	{
		return new CheckBox { Content = text, IsChecked = value, MinWidth = 0, MinHeight = 0,
			Margin = FlatMetrics.EnlargedText ? default : new Thickness(0, (height - 32) / 2.0, 0, (height - 32) / 2.0),
			Height = FlatMetrics.EnlargedText ? double.NaN : 32,
			FontSize = 13, Padding = new Thickness(4,0,2,0), HorizontalAlignment = HorizontalAlignment.Stretch };
	}

	private sealed record FlatChoice(string Key, string Label, string Group, int Count, string Hint);

	private sealed class FlatFilter
	{
		private readonly bool _authors;
		private readonly string _mine;
		private readonly TextBox _search;
		private readonly StackPanel _list = new() { Spacing = 0 };
		private readonly TextBlock _heading = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14 };
		private readonly HashSet<string> _folded = new();
		private readonly Button? _myButton;
		private readonly Action _changed;
		private List<FlatChoice> _choices = [];
		public StackPanel View { get; } = new() { Spacing = 4 };
		// null is the sole "follow all new files" state. Even a currently empty filter remains explicit.
		public HashSet<string>? Selected { get; private set; }

		public FlatFilter(bool authors, string mine, Action changed)
		{
			_authors = authors;
			_mine = mine;
			_changed = changed;
			_search = new TextBox { PlaceholderText = authors ? FlatText("搜索作者", "Search authors") : FlatText("搜索类型", "Search types"),
				FontSize = 13, Padding = new Thickness(7,2,6,2), MinHeight = 27 };
			_search.TextChanged += (_, _) => Draw();
			var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
			actions.Children.Add(FlatAction(FlatText("全选", "All"), () => Set(null)));
			actions.Children.Add(FlatAction(FlatText("清空", "Clear"), () => Set([])));
			actions.Children.Add(FlatAction(FlatText("反选", "Invert"), () => Set(_choices.Where(c => !Has(c)).Select(c => c.Key).ToHashSet())));
			if (authors)
			{
				_myButton = FlatAction(FlatText("仅我的", "Mine"), () => Set([_mine]));
				ToolTipService.SetToolTip(_myButton, FlatText("当前批注作者 · ", "Current author · ") + FlattenAuthor(mine));
				actions.Children.Add(_myButton);
				var others = FlatAction(FlatText("其他署名", "Others"), () => Set(_choices.Where(c => c.Key != _mine && c.Key != "").Select(c => c.Key).ToHashSet()));
				ToolTipService.SetToolTip(others, FlatText("仅选择其他已署名作者", "Other named authors only"));
				actions.Children.Add(others);
			}
			View.Children.Add(_heading);
			View.Children.Add(actions);
			View.Children.Add(_search);
			View.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 184, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
		}

		private bool Has(FlatChoice choice) => Selected?.Contains(choice.Key) ?? true;
		private void Set(HashSet<string>? value) { Selected = value; Draw(); _changed(); }
		private void Toggle(IEnumerable<FlatChoice> entries, bool add)
		{
			var selected = Selected ?? _choices.Select(a => a.Key).ToHashSet();
			foreach (var item in entries)
				if (add) selected.Add(item.Key); else selected.Remove(item.Key);
			Set(selected);
		}

		public void Update(List<FlatChoice> choices)
		{
			_choices = choices;
			if (_myButton != null) _myButton.IsEnabled = _mine.Length > 0 && choices.Any(c => c.Key == _mine);
			Draw();
		}

		private void Draw()
		{
			_heading.Text = (_authors ? FlatText("批注作者", "Authors") : FlatText("批注类型", "Types")) +
				$"   {_choices.Count(Has)} / {_choices.Count}";
			_list.Children.Clear();
			string term = _search.Text.Trim();
			foreach (var group in _choices.GroupBy(a => a.Group))
			{
				var visible = group.Where(a => a.Label.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
					a.Group.Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToArray();
				if (visible.Length == 0) continue;
				if (!_authors)
				{
					int n = group.Count(Has);
					var summary = FlatCheck($"{group.Key}    {group.Sum(a => a.Count)}",
						n == group.Count() ? true : n == 0 ? false : null, 22);
					summary.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
					summary.Click += (_, _) => Toggle(group, n != group.Count());
					bool folded = term == "" && _folded.Contains(group.Key);
					var expand = FlatAction(folded ? "›" : "⌄", () =>
					{
						if (!_folded.Remove(group.Key)) _folded.Add(group.Key);
						Draw();
					});
					expand.Padding = new Thickness(0);
					expand.Width = 20;
					expand.MinHeight = 21;
					expand.IsEnabled = term.Length == 0;
					AutomationProperties.SetName(expand, group.Key);
					var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { expand, summary } };
					_list.Children.Add(row);
					if (folded) continue;
				}
				foreach (var choice in visible)
				{
					var check = FlatCheck($"{choice.Label}    {choice.Count}", Has(choice), _authors ? 23 : 21);
					check.Tag = (_authors ? "flatAuthor:" : "flatKind:") + choice.Key;
					if (!_authors) check.Margin = new Thickness(23, check.Margin.Top, 0, check.Margin.Bottom);
					ToolTipService.SetToolTip(check, choice.Hint);
					check.Click += (_, _) => Toggle([choice], check.IsChecked == true);
					_list.Children.Add(check);
				}
			}
			if (_list.Children.Count == 0)
				_list.Children.Add(new TextBlock { Text = FlatText("没有匹配项", "No matches"), Opacity = 0.65, Margin = new Thickness(4,8,0,0) });
		}
	}
}
