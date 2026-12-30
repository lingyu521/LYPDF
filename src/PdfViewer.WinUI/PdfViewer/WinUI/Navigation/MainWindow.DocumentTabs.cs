using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Windows.Storage.Pickers;
using PdfViewer.Annotations;
using PdfViewer.Automation;
using PdfViewer.Cad;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Ocr;
using PdfViewer.Services;
using PdfViewer.Services.Annotations;
using PdfViewer.Services.App;
using PdfViewer.Services.Automation;
using PdfViewer.Services.Cad;
using PdfViewer.Services.Drawings;
using PdfViewer.Services.Ocr;
using PdfViewer.Services.Signatures;
using PdfViewer.Services.Theme;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using WinRT;
using WinRT.Interop;
using WinRT.LYPDF_WinUIVtableClasses;
using WinUI.TableView;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.ViewManagement;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private void CancelTabDragOnEscape(object sender, KeyRoutedEventArgs e)
	{
		if (e.Key != VirtualKey.Escape || _tabDragSession == null) return;
		CancelTabDrag();
		e.Handled = true;
	}

	private void AttachTabDrag(Border host, TabSession session)
	{
		if (!_tabDragKeysRegistered)
		{
			_tabDragKeysRegistered = true;
			// A window-lifetime handler must not capture the first tab or its host.
			RootGrid.PreviewKeyDown += CancelTabDragOnEscape;
		}
		host.AddHandler(UIElement.PointerPressedEvent, (PointerEventHandler)((object _, PointerRoutedEventArgs e) =>
		{
			if (e.GetCurrentPoint(host).Properties.IsLeftButtonPressed)
			{
				DependencyObject dependencyObject = e.OriginalSource as DependencyObject;
				while (dependencyObject != null && (object)dependencyObject != host)
				{
					if (dependencyObject is ButtonBase)
					{
						return;
					}
					dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
				}
				CancelTabDrag();
				_tabDragSession = session;
				_tabDragHost = host;
				_tabDragPointer = e.Pointer.PointerId;
				_tabDragStart = e.GetCurrentPoint(TabStrip).Position;
				_tabDropIndex = _book.IndexOf(session);
				host.CapturePointer(e.Pointer);
			}
		}), handledEventsToo: true);
		host.AddHandler(UIElement.PointerMovedEvent, (PointerEventHandler)((object _, PointerRoutedEventArgs e) =>
		{
			if ((object)host == _tabDragHost && e.Pointer.PointerId == _tabDragPointer)
			{
				if (!e.GetCurrentPoint(host).Properties.IsLeftButtonPressed)
				{
					CancelTabDrag();
				}
				else
				{
					TrackTabDrag(e.GetCurrentPoint(TabStrip).Position);
					if (_tabDragging)
					{
						e.Handled = true;
					}
				}
			}
		}), handledEventsToo: true);
		host.AddHandler(UIElement.PointerReleasedEvent, (PointerEventHandler)((object _, PointerRoutedEventArgs e) =>
		{
			if ((object)host == _tabDragHost && e.Pointer.PointerId == _tabDragPointer)
			{
				bool tabDragging = _tabDragging;
				Windows.Foundation.Point position = e.GetCurrentPoint(TabStrip).Position;
				bool flag = position.X >= 0.0 && position.X <= TabStrip.ActualWidth && position.Y >= -12.0 && position.Y <= TabStrip.ActualHeight + 12.0;
				TabSession tabDragSession = _tabDragSession;
				int tabDropIndex = _tabDropIndex;
				CancelTabDrag();
				if (tabDragging)
				{
					_tabSuppressTapUntil = Environment.TickCount64 + 300;
					if (flag && tabDragSession != null)
					{
						MoveDocumentTab(tabDragSession, tabDropIndex);
					}
					e.Handled = true;
				}
			}
		}), handledEventsToo: true);
		host.PointerCanceled += (object _, PointerRoutedEventArgs _) =>
		{
			if ((object)host == _tabDragHost)
			{
				CancelTabDrag();
			}
		};
		host.PointerCaptureLost += (object _, PointerRoutedEventArgs _) =>
		{
			if ((object)host == _tabDragHost)
			{
				CancelTabDrag();
			}
		};
	}

	private void TrackTabDrag(Windows.Foundation.Point point)
	{
		if (_tabDragSession == null || _tabDragHost == null || (!_tabDragging && Math.Abs(point.X - _tabDragStart.X) < 6.0))
		{
			return;
		}
		_tabDragging = true;
		_tabDragHost.Opacity = 0.65;
		int num = _tabHosts.Count;
		double num2;
		if (_tabHosts.Count != 0)
		{
			List<(TabSession Session, Border Host)> tabHosts = _tabHosts;
			GeneralTransform generalTransform = tabHosts[tabHosts.Count - 1].Host.TransformToVisual(TabStrip);
			List<(TabSession Session, Border Host)> tabHosts2 = _tabHosts;
			num2 = generalTransform.TransformPoint(new Windows.Foundation.Point(tabHosts2[tabHosts2.Count - 1].Host.ActualWidth, 0.0)).X;
		}
		else
		{
			num2 = 0.0;
		}
		double num3 = num2;
		for (int i = 0; i < _tabHosts.Count; i++)
		{
			Border item = _tabHosts[i].Host;
			double x = item.TransformToVisual(TabStrip).TransformPoint(default).X;
			if (point.X < x + item.ActualWidth / 2.0)
			{
				num = i;
				num3 = x;
				break;
			}
		}
		int num4 = _book.IndexOf(_tabDragSession);
		_tabDropIndex = Math.Clamp((num > num4) ? (num - 1) : num, 0, _book.Count - 1);
		if (_tabDropMarker == null)
		{
			_tabDropMarker = new Microsoft.UI.Xaml.Shapes.Rectangle
			{
				Width = 2.0,
				Fill = ContractBrush("Accent"),
				HorizontalAlignment = HorizontalAlignment.Left,
				VerticalAlignment = VerticalAlignment.Stretch,
				IsHitTestVisible = false
			};
			Grid.SetColumnSpan(_tabDropMarker, Math.Max(1, _tabHosts.Count));
			Canvas.SetZIndex(_tabDropMarker, 10);
			TabStrip.Children.Add(_tabDropMarker);
		}
		_tabDropMarker.Margin = new Thickness(Math.Max(0.0, num3 - TabStrip.Padding.Left - 1.0), 3.0, 0.0, 3.0);
	}

	private void CancelTabDrag()
	{
		Border tabDragHost = _tabDragHost;
		if (_tabDragging)
		{
			_tabSuppressTapUntil = Environment.TickCount64 + 300;
		}
		_tabDragSession = null;
		_tabDragHost = null;
		_tabDragging = false;
		if (_tabDropMarker != null)
		{
			TabStrip.Children.Remove(_tabDropMarker);
		}
		_tabDropMarker = null;
		if (tabDragHost != null)
		{
			tabDragHost.Opacity = 1.0;
			tabDragHost.ReleasePointerCaptures();
		}
	}

	private bool MoveDocumentTab(TabSession session, int target)
	{
		if (!_book.Move(session, target))
		{
			return false;
		}
		SyncTabs();
		return true;
	}

	private (int Palette, ElementTheme Theme, string Font, string Language)? _tabVisualContext;
	private int _tabVisualsCreated;

	internal void SyncTabs()
	{
		RefreshAnnotationWorkspace();
		RefreshProtection();
		SyncDocumentFindSession();
		CancelTabDrag();
		if (_doc == null)
		{
			QueueSpreadRender();
		}
		if (_doc == null && _continuousReading)
		{
			ResetContinuousDocument();
		}
		SyncViewToolbar();
		TabBarArea.Visibility = Visibility.Visible;
		// A tab owns one visual tree while its session is open. Do not rebuild
		// every button, flyout and name scope on every activation or edit.
		var context = (CmbTheme.SelectedIndex, EffectiveTabTheme(),
			((Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["UiFontFamily"]).Source, UiText.L("关闭"));
		if (_book.Count == 0 || _tabHosts.Count == 0 || context != _tabVisualContext)
		{
			_tabHosts.Clear();
			TabStrip.Children.Clear();
			TabStrip.ColumnDefinitions.Clear();
		}
		_tabVisualContext = context;
		if (_book.Count == 0)
		{
			TabStrip.Children.Add(new TextBlock
			{
				Text = UiText.L("未打开文件"),
				Margin = new Thickness(4.0, 0.0, 0.0, 0.0),
				Style = (Style)RootGrid.Resources["TabEmptyHintStyle"],
				Foreground = LoadThemed<TextBlock>("<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Foreground='{ThemeResource HintFg}'/>").Foreground
			});
			return;
		}
		var retained = new Dictionary<TabSession, Border>();
		foreach (var (session, host) in _tabHosts)
		{
			// Save As and page-count changes also affect the tooltip and path commands.
			if (_book.Sessions.Contains(session) && ToolTipService.GetToolTip(host) is string tooltip &&
				string.Equals(tooltip, session.TabTooltip, StringComparison.Ordinal))
				retained.Add(session, host);
			else
				TabStrip.Children.Remove(host);
		}
		_tabHosts.Clear();
		while (TabStrip.ColumnDefinitions.Count > _book.Count)
			TabStrip.ColumnDefinitions.RemoveAt(TabStrip.ColumnDefinitions.Count - 1);
		foreach (TabSession session in _book.Sessions)
		{
			bool active = session == _book.Active;
			int index = _tabHosts.Count;
			if (TabStrip.ColumnDefinitions.Count <= index)
				TabStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 260 });
			if (!retained.TryGetValue(session, out var border))
			{
				border = BuildTabVisual(session);
				_tabVisualsCreated++;
			}
			SetTabDirtyIndicator(ReaderXaml.Element<TextBlock>(border, "TabDirtyIndicator"), session.HasUnsavedChanges);
			if (border.Tag is not bool wasActive || wasActive != active)
				SetTabActive(border, active);
			if (Grid.GetColumn(border) != index) Grid.SetColumn(border, index);
			if (index >= TabStrip.Children.Count || TabStrip.Children[index] != border)
			{
				if (border.Parent == TabStrip) TabStrip.Children.Remove(border);
				TabStrip.Children.Insert(index, border);
			}
			_tabHosts.Add((session, border));
		}
	}

	private static void SetTabDirtyIndicator(TextBlock indicator, bool unsaved)
	{
		indicator.Text = unsaved ? "●" : "";
		indicator.Visibility = unsaved ? Visibility.Visible : Visibility.Collapsed;
	}

	private void RefreshReviewTabIndicators(TabSession? first, TabSession? second)
	{
		foreach (var (session, host) in _tabHosts)
			if (session == first || session == second)
				SetTabDirtyIndicator(ReaderXaml.Element<TextBlock>(host, "TabDirtyIndicator"), session.HasUnsavedChanges);
	}

	private void SetTabActive(Border host, bool active)
	{
		host.Tag = active;
		var glyph = ReaderXaml.Element<Microsoft.UI.Xaml.Shapes.Rectangle>(host, "DocumentGlyph");
		glyph.Fill = ContractBrush(active ? "Accent" : "MutedFg");
		glyph.Opacity = active ? 0.9 : 0.7;
		var title = ReaderXaml.Element<TextBlock>(host, "TabTitle");
		title.Style = (Style)RootGrid.Resources[active ? "TabTitleActiveStyle" : "TabTitleStyle"];
		if (active) title.ClearValue(TextBlock.ForegroundProperty);
		else title.Foreground = ContractBrush("MutedFg");
		var close = ReaderXaml.Element<Button>(host, "TabClose");
		close.Opacity = active ? 0.85 : 0.55;
		UpdateTabCloseVisibility(close, host.ActualWidth, active);
		host.Background = active ? ContractBrush("CardBg") : new SolidColorBrush(Colors.Transparent);
		host.BorderBrush = active ? ContractBrush("Accent") : new SolidColorBrush(Colors.Transparent);
	}

	private static void UpdateTabCloseVisibility(Button close, double width, bool active) =>
		close.Visibility = width >= 70 || (active && width >= 24) ? Visibility.Visible : Visibility.Collapsed;

	private Border BuildTabVisual(TabSession s)
	{
		ElementTheme theme = EffectiveTabTheme();
		Border host = ReaderXaml.Load<Border>(ReaderView.DocumentTab, theme);
		Grid row = ReaderXaml.Element<Grid>(host, "TabLayout");
		var glyph = ReaderXaml.Element<Microsoft.UI.Xaml.Shapes.Rectangle>(host, "DocumentGlyph");
		TextBlock title = ReaderXaml.Element<TextBlock>(host, "TabTitle");
		title.Text = s.DisplayName;
		title.MaxWidth = double.PositiveInfinity;
		TextBlock dirty = ReaderXaml.Element<TextBlock>(host, "TabDirtyIndicator");
		dirty.Style = (Style)RootGrid.Resources["TabDirtyDotStyle"];
		Button close = ReaderXaml.Element<Button>(host, "TabClose");
		close.Style = (Style)RootGrid.Resources["TabCloseButtonStyle"];
		ToolTipService.SetToolTip(close, UiText.LF($"关闭「{s.DisplayName}」（Ctrl+W）"));
		AutomationProperties.SetName(close, UiText.LF($"关闭 {s.DisplayName}"));
		close.Click += (object _, RoutedEventArgs _) =>
		{
			_ = ObserveReaderWorkAsync(CloseSessionAsync(s, activateAfter: true), "TAB-CLOSE");
		};
		host.SizeChanged += (object _, SizeChangedEventArgs _) =>
		{
			double actualWidth = host.ActualWidth;
			glyph.Visibility = ((!(actualWidth >= 100.0)) ? Visibility.Collapsed : Visibility.Visible);
			UpdateTabCloseVisibility(close, actualWidth, s == _book.Active);
			row.ColumnSpacing = ((actualWidth >= 100.0) ? 6 : ((actualWidth >= 45.0) ? 2 : 0));
			Border border = host;
			Thickness padding = ((actualWidth >= 100.0) ? new Thickness(9.0, 4.0, 7.0, 4.0) : ((actualWidth >= 45.0) ? new Thickness(4.0, 4.0, 3.0, 4.0) : new Thickness(1.0, 4.0, 1.0, 4.0)));
			border.Padding = padding;
			host.Clip = new RectangleGeometry
			{
				Rect = new Rect(0.0, 0.0, actualWidth, host.ActualHeight)
			};
		};
		host.PointerEntered += (object _, PointerRoutedEventArgs _) =>
		{
			if (s != _book.Active)
			{
				host.Background = ContractBrush("CardBg");
			}
		};
		host.PointerExited += (object _, PointerRoutedEventArgs _) =>
		{
			if (s != _book.Active)
			{
				host.Background = new SolidColorBrush(Colors.Transparent);
			}
		};
		ToolTipService.SetToolTip(host, s.TabTooltip);
		AutomationProperties.SetName(host, UiText.LF($"页签 {s.DisplayName}"));
		host.Tapped += async (object _, TappedRoutedEventArgs e) =>
		{
			if (_tabDragging || Environment.TickCount64 < _tabSuppressTapUntil)
			{
				e.Handled = true;
			}
			else if (s != _book.Active)
			{
				await ObserveReaderWorkAsync(ActivateSessionAsync(s), "TAB-ACTIVATE");
				if (_book.Active == s)
				{
					Scroller.Focus(FocusState.Programmatic);
				}
			}
		};
		MenuFlyout menuFlyout = new MenuFlyout();
		menuFlyout.Items.Add(MenuItem(UiText.L("关闭"), () =>
		{
			_ = ObserveReaderWorkAsync(CloseSessionAsync(s, activateAfter: true), "TAB-CLOSE");
		}));
		menuFlyout.Items.Add(MenuItem(UiText.L("关闭其他"), () =>
		{
			_ = ObserveReaderWorkAsync(CloseOthersAsync(s), "TAB-CLOSE");
		}));
		menuFlyout.Items.Add(MenuItem(UiText.L("关闭右侧"), () =>
		{
			_ = ObserveReaderWorkAsync(CloseRightAsync(s), "TAB-CLOSE");
		}));
		menuFlyout.Items.Add(MenuItem(UiText.L("全部关闭"), () =>
		{
			_ = ObserveReaderWorkAsync(CloseAllAsync(), "TAB-CLOSE");
		}));
		menuFlyout.Items.Add(new MenuFlyoutSeparator());
		menuFlyout.Items.Add(MenuItem(UiText.L("复制文件路径"), () =>
		{
			CopyTabPath(s);
		}, s.FilePath != null));
		menuFlyout.Items.Add(MenuItem(UiText.L("在资源管理器中显示"), () =>
		{
			RevealTabFile(s);
		}, s.FilePath != null));
		host.ContextFlyout = menuFlyout;
		AttachTabDrag(host, s);
		return host;
	}

	internal async Task ActivateSessionAsync(TabSession? s)
	{
		await WaitForColorApplyAsync();
		if (_shutdownRequested || (s != null && !_book.Sessions.Contains(s))) return;
		if (_book.Active != s && !await CanLeaveIssueSessionAsync()) { SyncTabs(); return; }
		if (EditingReview is { Opening:false } review)
		{
			if (review.SelectTab(s)) return;
			review.Close();
			if (review.Mounted) return;
		}
		if (_shutdownRequested || (s != null && !_book.Sessions.Contains(s)))
			return;
		if (_viewSession != s && _viewSession == _book.Active && BlockDraftNavigation())
		{
			SyncTabs();
			return;
		}
		if (_viewSession != s)
		{
			ClearCopiedSnapshotOutline();
			CancelPendingEmbeddedGesture();
			CancelPointerMarquee();
		}
		int activation = ++_tabActivationGeneration;
		FinishInlineText();
		TabSession previousVisible = _viewSession;
		if (_overlayOn && _overlaySession != s)
		{
			await ExitOverlayAsync();
		}
		if (activation != _tabActivationGeneration || _shutdownRequested || (_book.Active != s && HasIssueDraft))
		{
			return;
		}
		if (s == null)
		{
			CancelTabViewRestore();
			_viewSession = null;
			UpdatePdfLoadingNotice();
			CancelSignatureVerification();
			_book.Active = null;
			SyncTabs();
		}
		else if (_book.Sessions.Contains(s) && s.Doc != null && !_shutdownRequested)
		{
			if (_book.Active == s && previousVisible == s)
			{
				SyncTabs();
				return;
			}
			CancelSignatureVerification();
			CapturePresentedTabView();
			CancelTabViewRestore();
			_book.Active = s;
			_viewSession = s;
			AbortInteraction();
			InvalidateLayerForDocSwitch();
			s.TextSnap = null;
			UpdateStatusBar(s.Doc);
			SyncTabs();
			RestoreTabView(s);
			ScheduleRender(0);
			RefreshThumbList();
			LoadBookmarksForDoc();
			RefreshAnnoPanelList();
			RefreshPropPanel();
			RefreshSignaturePanel();
			_selSpec = null;
			Title = ProductInfo.Caption + " — " + s.DisplayName;
			TxtTitle.Text = Title;
			TxtStatus.Text = UiText.LF($"已切换到「{s.DisplayName}」（共 {_book.Count} 个文档）");
			if (_recoverable.TryGetValue(s, out var tracking) && tracking.Failed)
				TxtStatus.Text += " " + UiText.L("无法更新本地恢复记录。请手动保存 PDF。");
			Logger.Info($"[TAB] pid={Environment.ProcessId} 激活「{s.DisplayName}」共={_book.Count}");
			await Task.CompletedTask;
		}
	}

	internal void DisposeAllSessions()
	{
		_ = ObserveReaderWorkAsync(ShutdownDocumentsAsync(), "DOCUMENT-SHUTDOWN");
	}

	private async Task CloseOthersAsync(TabSession keep)
	{
		if (_book.Active != keep && !await CanLeaveIssueSessionAsync()) return;
		foreach (TabSession item in _book.Sessions.ToList())
		{
			if (item != keep)
			{
				await CloseSessionAsync(item, activateAfter: false);
				if (_book.Sessions.Contains(item)) return;
			}
		}
		await ActivateSessionAsync(keep);
	}

	private async Task CloseRightAsync(TabSession from)
	{
		int num = _book.IndexOf(from);
		if (num < 0)
		{
			return;
		}
		List<TabSession> list = _book.Sessions.Skip(num + 1).ToList();
		if (list.Contains(_book.Active) && !await CanLeaveIssueSessionAsync()) return;
		foreach (TabSession item in list)
		{
			await CloseSessionAsync(item, activateAfter: false);
			if (_book.Sessions.Contains(item)) return;
		}
		if (_book.Active == null && _book.Count > 0)
		{
			MainWindow mainWindow = this;
			IReadOnlyList<TabSession> sessions = _book.Sessions;
			await mainWindow.ActivateSessionAsync(sessions[sessions.Count - 1]);
		}
		else
		{
			SyncTabs();
		}
	}

	private void CopyTabPath(TabSession s)
	{
		try
		{
			DataPackage dataPackage = new DataPackage();
			dataPackage.SetText(s.FilePath ?? "");
			Clipboard.SetContent(dataPackage);
			TxtStatus.Text = UiText.L("已复制文件路径");
		}
		catch (Exception ex)
		{
			TxtStatus.Text = UiText.L("复制路径失败：") + ex.Message;
		}
	}

	private void RevealTabFile(TabSession s)
	{
		try
		{
			if (s.FilePath != null)
			{
				Process.Start("explorer.exe", "/select,\"" + s.FilePath + "\"");
			}
		}
		catch (Exception ex)
		{
			TxtStatus.Text = UiText.L("打开资源管理器失败：") + ex.Message;
		}
	}

	// Resolve commands without changing Active. The current editor and any
	// pending review must still belong to the visible tab during confirmation.
	internal void ActivateNextTab()
	{
		int count = _book.Count;
		if (count > 0) ActivateTabByIndex((_book.IndexOf(_book.Active) + 1) % count);
	}

	internal void ActivatePrevTab()
	{
		int count = _book.Count;
		int current = Math.Max(0, _book.IndexOf(_book.Active));
		if (count > 0) ActivateTabByIndex((current + count - 1) % count);
	}

	internal void ActivateTabByIndex(int i)
	{
		if ((uint)i < _book.Count)
			_ = ObserveReaderWorkAsync(ActivateSessionAsync(_book.Sessions[i]), "TAB-ACTIVATE");
	}
}
