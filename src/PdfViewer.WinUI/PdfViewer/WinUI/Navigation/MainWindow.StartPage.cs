using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Localization;
using PdfViewer.Services.App;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private RecentItemVm[] _homeRecents = [];
	private string? _homeIconScheme;
	private readonly TextInputComposition _homeSearchComposition;

	private void ApplyStartPageIcons(string scheme)
	{
		string id = ProductIconSchemes.Normalize(scheme);
		if (_homeIconScheme == id)
			return;
		var folder = new Uri($"ms-appx:///Resources/ProductIcons/{id}/");
		HomeLogo.Source = new BitmapImage(new Uri(folder, "app-preview.png"));
		((BitmapImage)StartPage.Resources["HomeDocumentImage"]).UriSource = new Uri(folder, "pdf-preview.png");
		_homeIconScheme = id;
	}

	private void StartPage_SizeChanged(object sender, SizeChangedEventArgs e)
	{
		double width = e.NewSize.Width;
		double height = e.NewSize.Height;
		bool compact = width < 820 || height < 414;
		bool narrow = width < 480;
		bool tight = height < 635;
		StartPageCard.Margin = compact ? new Thickness(12) : tight ? new Thickness(24, 16, 24, 16) : new Thickness(32, 28, 32, 28);
		Grid.SetColumnSpan(HomeRail, compact ? 2 : 1);
		Grid.SetRowSpan(HomeRail, compact ? 1 : 2);
		HomeRail.Visibility = height < 300 ? Visibility.Collapsed : Visibility.Visible;
		HomeRail.Width = compact ? double.NaN : width < 1040 ? 236 : 300;
		HomeRail.Height = compact ? 54 : double.NaN;
		HomePavilion.Visibility = HomeOrbit.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
		Grid.SetRowSpan(HomeBrand, compact ? 2 : 1);
		HomeBrand.Orientation = compact ? Orientation.Horizontal : Orientation.Vertical;
		HomeMark.Height = HomeMark.Width = compact ? 54 : Math.Clamp((height - 56) * 0.245, 96, 158);
		HomeWordmark.FontSize = compact ? 21 : tight ? 32 : 38;
		HomeRecentPanel.Margin = compact ? new Thickness(14, 12, 14, 10) : new Thickness(28, 22, 28, 14);
		HomeCountBadge.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
		Grid.SetColumn(HomeSearchHost, narrow ? 1 : 2);
		Grid.SetColumnSpan(HomeSearchHost, narrow ? 2 : 1);
		HomeHeader.Margin = new Thickness(0, 0, 0, compact ? 8 : 12);
		HomeEmptyArt.Visibility = height < 350 ? Visibility.Collapsed : Visibility.Visible;
		UpdateHomeFooter();
	}

	private void UpdateHomeFooter()
	{
		HomeFooter.Visibility = RecentList.Visibility == Visibility.Visible && StartPage.ActualWidth >= 520 &&
			StartPage.ActualHeight >= 350 ? Visibility.Visible : Visibility.Collapsed;
	}

	private void RecentFileActions_Opening(object sender, object args)
	{
		// SelectionMode=None. Resolve the flyout's actual target on every invocation, including after filtering.
		var menu = (MenuFlyout)sender;
		var row = menu.Target as ListViewItem;
		menu.Items[0].DataContext = row?.Content as RecentItemVm;
		menu.Items[0].IsEnabled = menu.Items[0].DataContext is RecentItemVm;
	}

	private void HomeSearch_TextChanged(object sender, TextChangedEventArgs e)
	{
		if (RecentList != null && StartPage.Visibility == Visibility.Visible)
			ApplyRecentFilter();
	}

	private void HomeSearch_KeyDown(object sender, KeyRoutedEventArgs e)
	{
		if (_homeSearchComposition.OwnsKey(e))
			return;
		if (e.Key == VirtualKey.Escape && HomeSearch.Text.Length != 0)
		{
			e.Handled = true;
			HomeSearch.Text = string.Empty;
		}
		else if (e.Key == VirtualKey.Enter && RecentList.Items.FirstOrDefault() is RecentItemVm first)
		{
			e.Handled = true;
			RunWindowCommand(() => OpenRecentFileAsync(first.Path));
		}
	}

	private void ApplyRecentFilter()
	{
		string query = HomeSearch.Text.Trim();
		var items = query.Length == 0 ? _homeRecents :
			_homeRecents.Where(item => item.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
		static (string Path, string FileName, string Time, string Size) VisibleFields(RecentItemVm item) =>
			(item.Path, item.FileName, item.TimeText, item.SizeText);
		if (RecentList.ItemsSource is not IEnumerable<RecentItemVm> source ||
			!source.Select(VisibleFields).SequenceEqual(items.Select(VisibleFields)))
		{
			RecentList.ItemsSource = items;
			if (items.Length > 0)
				RecentList.ScrollIntoView(items[0]);
		}
		bool empty = items.Length == 0;
		RecentCount.Text = UiText.LF($"{items.Length} 项");
		RecentEmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
		RecentList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
		StartPageHint.Text = UiText.L(empty ? "还没有最近打开的文档" : "按最近使用排序");
		HomeEmptyTitle.Text = UiText.L(query.Length == 0 ? "按 Ctrl+O 打开文件，或将 PDF 拖入窗口" : "未找到匹配的文档");
		HomeEmptyHint.Text = UiText.L(query.Length == 0 ? "最近打开的文件会显示在这里。" : "换个关键词，或清除搜索条件。");
		UpdateHomeFooter();
	}
}
