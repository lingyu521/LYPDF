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
	private void BookmarksList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
	{
		_bookmarkDragItems = Array.Empty<BmItem>();
		_bookmarkDragSession = null;
		if (_bookmarkInsertionLine != null)
		{
			_bookmarkInsertionLine.Visibility = Visibility.Collapsed;
		}
	}

	private static TreeDropPlacement BookmarkDropPlacement(double y, double height)
	{
		if (!(y < height * 0.25))
		{
			if (!(y > height * 0.75))
			{
				return TreeDropPlacement.Child;
			}
			return TreeDropPlacement.After;
		}
		return TreeDropPlacement.Before;
	}

	private (BmItem? Target, TreeDropPlacement Placement) BookmarkDropTarget(DragEventArgs e)
	{
		DependencyObject dependencyObject = e.OriginalSource as DependencyObject;
		while (dependencyObject != null && !(dependencyObject is ListViewItem))
		{
			dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
		}
		if (dependencyObject is ListViewItem listViewItem && BookmarksList.ItemFromContainer(listViewItem) is BmItem item)
		{
			return (Target: item, Placement: BookmarkDropPlacement(e.GetPosition(listViewItem).Y, listViewItem.ActualHeight));
		}
		return (Target: null, Placement: TreeDropPlacement.After);
	}

	private void BookmarksList_DragOver(object sender, DragEventArgs e)
	{
		if (e.DataView.Contains("LYPDF.BookmarkNodes") && _bookmarkDragSession == _s)
		{
			(BmItem, TreeDropPlacement) tuple = BookmarkDropTarget(e);
			BmItem target = tuple.Item1;
			TreeDropPlacement item = tuple.Item2;
			bool flag = target != null && TreeListEditing.SelectionRoots(_bookmarks, _bookmarkDragItems, (BmItem n) => n.Children).Any((BmItem n) => ContainsBookmark(n, target));
			e.AcceptedOperation = ((!flag) ? DataPackageOperation.Move : DataPackageOperation.None);
			ShowBookmarkDropIndicator(target, item, !flag, moved: true);
			e.DragUIOverride.Caption = (flag ? UiText.L("不能放入自身或子书签") : BookmarkDropCaption(target, item));
			e.Handled = true;
		}
	}

	private static bool ContainsBookmark(BmItem node, BmItem target)
	{
		if (node != target)
		{
			return node.Children.Any((BmItem c) => ContainsBookmark(c, target));
		}
		return true;
	}

	private void BookmarksList_Drop(object sender, DragEventArgs e)
	{
		if (e.DataView.Contains("LYPDF.BookmarkNodes") && _bookmarkDragSession == _s)
		{
			(BmItem? Target, TreeDropPlacement Placement) tuple = BookmarkDropTarget(e);
			BmItem item = tuple.Target;
			TreeDropPlacement item2 = tuple.Placement;
			BmItem[] bookmarkDragItems = _bookmarkDragItems;
			bool flag = MoveBookmarkBranches(bookmarkDragItems, item, item2);
			if (_bookmarkInsertionLine != null)
			{
				_bookmarkInsertionLine.Visibility = Visibility.Collapsed;
			}
			e.AcceptedOperation = (flag ? DataPackageOperation.Move : DataPackageOperation.None);
			e.Handled = true;
		}
	}

	private void BookmarkGrip_DragStarted(object sender, DragStartedEventArgs e)
	{
		if (!SignedDocumentEditingBlocked() && sender is Thumb { DataContext: BmItem dataContext } thumb)
		{
			if (!BookmarksList.SelectedItems.Contains(dataContext))
			{
				BookmarksList.SelectedItems.Clear();
				BookmarksList.SelectedItem = dataContext;
			}
			StartBookmarkDrag(BookmarksList.SelectedItems.OfType<BmItem>().ToArray(), thumb.TransformToVisual(BookmarksList).TransformPoint(new Windows.Foundation.Point(e.HorizontalOffset, e.VerticalOffset)));
		}
	}

	private void StartBookmarkDrag(BmItem[] items, Windows.Foundation.Point point)
	{
		_bookmarkThumbDrag = new BookmarkThumbDrag
		{
			Items = items,
			Session = _s,
			Point = point
		};
		if ((object)_bookmarkInsertionLine == null)
		{
			_bookmarkInsertionLine = new Border
			{
				Height = 2.0,
				Background = ContractBrush("Accent"),
				VerticalAlignment = VerticalAlignment.Top,
				IsHitTestVisible = false,
				Visibility = Visibility.Collapsed
			};
		}
		if (_bookmarkInsertionLine.Parent == null && !PanelBookmarkHost.Children.Contains(_bookmarkInsertionLine))
		{
			PanelBookmarkHost.Children.Add(_bookmarkInsertionLine);
		}
		if ((object)_bookmarkDragTimer == null)
		{
			_bookmarkDragTimer = DispatcherQueue.CreateTimer();
		}
		_bookmarkDragTimer.Interval = TimeSpan.FromMilliseconds(70L);
		_bookmarkDragTimer.Stop();
		_bookmarkDragTimer.Tick -= BookmarkDragTimer_Tick;
		_bookmarkDragTimer.Tick += BookmarkDragTimer_Tick;
		_bookmarkDragTimer.Start();
	}

	private void BookmarkDragTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
	{
		BookmarkThumbDrag bookmarkThumbDrag = _bookmarkThumbDrag;
		if (bookmarkThumbDrag == null)
		{
			return;
		}
		if (bookmarkThumbDrag.Session != _s)
		{
			CancelBookmarkThumbDrag();
			return;
		}
		ScrollViewer scrollViewer = FindDescendant<ScrollViewer>(BookmarksList);
		if (scrollViewer != null && bookmarkThumbDrag.Point.X >= 0.0 && bookmarkThumbDrag.Point.X <= BookmarksList.ActualWidth)
		{
			double num = ((bookmarkThumbDrag.Point.Y < 24.0) ? (-18) : ((bookmarkThumbDrag.Point.Y > BookmarksList.ActualHeight - 24.0) ? 18 : 0));
			if (num != 0.0)
			{
				scrollViewer.ChangeView(null, Math.Clamp(scrollViewer.VerticalOffset + num, 0.0, scrollViewer.ScrollableHeight), null, disableAnimation: true);
			}
		}
		UpdateBookmarkThumbTarget();
	}

	private void BookmarkGrip_DragDelta(object sender, DragDeltaEventArgs e)
	{
		BookmarkThumbDrag bookmarkThumbDrag = _bookmarkThumbDrag;
		if (bookmarkThumbDrag != null)
		{
			bookmarkThumbDrag.Point = new Windows.Foundation.Point(bookmarkThumbDrag.Point.X + e.HorizontalChange, bookmarkThumbDrag.Point.Y + e.VerticalChange);
			bookmarkThumbDrag.Moved |= Math.Abs(e.HorizontalChange) + Math.Abs(e.VerticalChange) > 0.0;
			UpdateBookmarkThumbTarget();
		}
	}

	private void UpdateBookmarkThumbTarget()
	{
		BookmarkThumbDrag drag = _bookmarkThumbDrag;
		if (drag == null)
		{
			return;
		}
		drag.Valid = drag.Point.X >= 0.0 && drag.Point.X <= BookmarksList.ActualWidth && drag.Point.Y >= 0.0 && drag.Point.Y <= BookmarksList.ActualHeight;
		drag.Target = null;
		drag.Placement = TreeDropPlacement.After;
		if (drag.Valid)
		{
			Panel itemsPanelRoot = BookmarksList.ItemsPanelRoot;
			if ((object)itemsPanelRoot != null)
			{
				foreach (ListViewItem item in itemsPanelRoot.Children.OfType<ListViewItem>())
				{
					Windows.Foundation.Point point = item.TransformToVisual(BookmarksList).TransformPoint(default);
					if (drag.Point.Y >= point.Y && drag.Point.Y <= point.Y + item.ActualHeight)
					{
						drag.Target = BookmarksList.ItemFromContainer(item) as BmItem;
						drag.Placement = BookmarkDropPlacement(drag.Point.Y - point.Y, item.ActualHeight);
						break;
					}
				}
			}
		}
		if (drag.Target != null && TreeListEditing.SelectionRoots(_bookmarks, drag.Items, (BmItem n) => n.Children).Any((BmItem n) => ContainsBookmark(n, drag.Target)))
		{
			drag.Valid = false;
		}
		ShowBookmarkDropIndicator(drag.Target, drag.Placement, drag.Valid, drag.Moved);
		if (drag.Moved)
		{
			TxtStatus.Text = (drag.Valid ? (BookmarkDropCaption(drag.Target, drag.Placement) + UiText.L(" · Esc 取消")) : UiText.L("不能放到自身、子书签或列表以外"));
		}
	}

	private void BookmarkGrip_DragCompleted(object sender, DragCompletedEventArgs e)
	{
		FinishBookmarkThumbDrag(e.Canceled);
	}

	private void FinishBookmarkThumbDrag(bool canceled = false)
	{
		BookmarkThumbDrag bookmarkThumbDrag = _bookmarkThumbDrag;
		CancelBookmarkThumbDrag();
		if (!((bookmarkThumbDrag == null) | canceled) && bookmarkThumbDrag.Moved && bookmarkThumbDrag.Valid && bookmarkThumbDrag.Session == _s)
		{
			MoveBookmarkBranches(bookmarkThumbDrag.Items, bookmarkThumbDrag.Target, bookmarkThumbDrag.Placement);
		}
	}

	private void CancelBookmarkThumbDrag()
	{
		_bookmarkThumbDrag = null;
		_bookmarkRowPointer = null;
		BookmarksList.ReleasePointerCaptures();
		_bookmarkDragTimer?.Stop();
		if (_bookmarkInsertionLine != null)
		{
			_bookmarkInsertionLine.Visibility = Visibility.Collapsed;
		}
	}

	private string BookmarkDropCaption(BmItem? target, TreeDropPlacement placement)
	{
		if (target != null)
		{
			return placement switch
			{
				TreeDropPlacement.After => UiText.L("移到之后："), 
				TreeDropPlacement.Child => UiText.L("移入子书签："), 
				_ => UiText.L("移到之前："), 
			} + target.Title;
		}
		return UiText.L("移到末尾");
	}

	private bool MoveBookmarkBranches(BmItem[] nodes, BmItem? target, TreeDropPlacement placement)
	{
		return ApplyBookmarkEdit(() =>
		{
			if (!TreeListEditing.Drop(_bookmarks, nodes, target, placement, (BmItem n) => n.Children))
			{
				return false;
			}
			if (placement == TreeDropPlacement.Child && target != null)
			{
				target.IsOpen = true;
			}
			return true;
		}, UiText.L("拖动书签排序"));
	}

	private void ShowBookmarkDropIndicator(BmItem? target, TreeDropPlacement placement, bool valid, bool moved)
	{
		if ((object)_bookmarkInsertionLine == null)
		{
			_bookmarkInsertionLine = new Border
			{
				Background = ContractBrush("Accent"),
				VerticalAlignment = VerticalAlignment.Top,
				IsHitTestVisible = false
			};
		}
		if (_bookmarkInsertionLine.Parent == null && !PanelBookmarkHost.Children.Contains(_bookmarkInsertionLine))
		{
			PanelBookmarkHost.Children.Add(_bookmarkInsertionLine);
		}
		_bookmarkInsertionLine.Visibility = ((!(valid & moved)) ? Visibility.Collapsed : Visibility.Visible);
		ListViewItem listViewItem = ((target == null) ? null : (BookmarksList.ContainerFromItem(target) as ListViewItem));
		double num = listViewItem?.TransformToVisual(PanelBookmarkHost).TransformPoint(default).Y ?? (BookmarksList.TransformToVisual(PanelBookmarkHost).TransformPoint(default).Y + BookmarksList.ActualHeight - 2.0);
		bool flag = placement == TreeDropPlacement.Child;
		if (listViewItem != null && placement != TreeDropPlacement.Before)
		{
			num += listViewItem.ActualHeight - (double)(flag ? 3 : 0);
		}
		_bookmarkInsertionLine.Height = (flag ? 3 : 2);
		_bookmarkInsertionLine.Margin = new Thickness(6.0 + (target?.Indent.Left ?? 0.0) + (double)(flag ? 50 : 0), num, 6.0, 0.0);
	}

	private void BookmarkViewportInput()
	{
		_bookmarkViewportInputGeneration++;
	}

	private void InitBookmarkInteraction()
	{
		InitBookmarkRowDrag();
		BtnBmExpand.Content = UiText.L("展开");
		BtnBmCollapse.Content = UiText.L("折叠");
		ToolTipService.SetToolTip(BtnBmExpand, UiText.L("首次展开到二级，再次点击展开全部"));
		ToolTipService.SetToolTip(BtnBmCollapse, UiText.L("折叠全部书签"));
		TxtBookmarkHelp.Text = UiText.L("单击跳转 · 双击改名，回车确认 · 拖到行中间放入子级");
		BookmarksList.ItemsSource = _bookmarkRows;
		BookmarksList.AddHandler(UIElement.PointerWheelChangedEvent, (PointerEventHandler)((object _, PointerRoutedEventArgs _) =>
		{
			BookmarkViewportInput();
		}), handledEventsToo: true);
		BookmarksList.AddHandler(UIElement.PointerPressedEvent, (PointerEventHandler)((object _, PointerRoutedEventArgs _) =>
		{
			BookmarkViewportInput();
		}), handledEventsToo: true);
		BookmarksList.AddHandler(UIElement.KeyDownEvent, (KeyEventHandler)((object _, KeyRoutedEventArgs _) =>
		{
			BookmarkViewportInput();
		}), handledEventsToo: true);
		BookmarksList.AddHandler(UIElement.PointerMovedEvent, (PointerEventHandler)((object _, PointerRoutedEventArgs e) =>
		{
			if (e.GetCurrentPoint(BookmarksList).IsInContact)
			{
				BookmarkViewportInput();
			}
		}), handledEventsToo: true);
	}

	private void RefreshBookmarkRows()
	{
		if (!_panelsInited || BookmarksList == null)
		{
			return;
		}
		TabSession session = _s;
		int generation = ++_bookmarkRefreshGeneration;
		int inputGeneration = _bookmarkViewportInputGeneration;
		if (_bookmarkExpansionSession != session)
		{
			_bookmarkExpansionSession = session;
			_bookmarkExpansionStage = 0;
		}
		HashSet<BmItem> keep = BookmarksList.SelectedItems.OfType<BmItem>().ToHashSet();
		double offset = FindDescendant<ScrollViewer>(BookmarksList)?.VerticalOffset ?? 0.0;
		BmItem anchor = null;
		double anchorY = 0.0;
		Panel itemsPanelRoot = BookmarksList.ItemsPanelRoot;
		if ((object)itemsPanelRoot != null)
		{
			foreach (ListViewItem item2 in itemsPanelRoot.Children.OfType<ListViewItem>())
			{
				double y = item2.TransformToVisual(BookmarksList).TransformPoint(default).Y;
				if (y + item2.ActualHeight > 0.0 && y < BookmarksList.ActualHeight && (anchor == null || y < anchorY))
				{
					anchor = item2.Content as BmItem;
					anchorY = y;
				}
			}
		}
		List<BmItem> list = new List<BmItem>();
		FlattenBookmarks(_bookmarks, 0, list);
		HashSet<BmItem> wanted = list.ToHashSet();
		if (anchor != null && !wanted.Contains(anchor))
		{
			Panel itemsPanelRoot2 = BookmarksList.ItemsPanelRoot;
			if ((object)itemsPanelRoot2 != null)
			{
				anchor = null;
				foreach (ListViewItem item3 in itemsPanelRoot2.Children.OfType<ListViewItem>())
				{
					if (item3.Content is BmItem bmItem && wanted.Contains(bmItem))
					{
						double y2 = item3.TransformToVisual(BookmarksList).TransformPoint(default).Y;
						if (y2 + item3.ActualHeight > 0.0 && y2 < BookmarksList.ActualHeight && (anchor == null || y2 < anchorY))
						{
							anchor = bmItem;
							anchorY = y2;
						}
					}
				}
			}
		}
		if (_bookmarkEditingItem != null && (_bookmarkEditingSession != session || !wanted.Contains(_bookmarkEditingItem)))
		{
			CancelBookmarkRename();
		}
		Button btnBmExpand = BtnBmExpand;
		bool isEnabled = (BtnBmCollapse.IsEnabled = list.Count > 0);
		btnBmExpand.IsEnabled = isEnabled;
		foreach (BmItem item4 in list)
		{
			item4.RefreshBranch();
		}
		if (_bookmarkRows.SequenceEqual(list))
		{
			return;
		}
		if (BookmarksList.ItemsSource != _bookmarkRows)
		{
			BookmarksList.ItemsSource = _bookmarkRows;
		}
		for (int num = _bookmarkRows.Count - 1; num >= 0; num--)
		{
			if (!wanted.Contains(_bookmarkRows[num]))
			{
				_bookmarkRows.RemoveAt(num);
			}
		}
		for (int i = 0; i < list.Count; i++)
		{
			if (i >= _bookmarkRows.Count || _bookmarkRows[i] != list[i])
			{
				int num2 = _bookmarkRows.IndexOf(list[i]);
				if (num2 < 0)
				{
					_bookmarkRows.Insert(i, list[i]);
				}
				else
				{
					_bookmarkRows.Move(num2, i);
				}
			}
		}
		BmItem[] array = (from item2 in BookmarksList.SelectedItems.OfType<BmItem>()
			where !keep.Contains(item2) || !wanted.Contains(item2)
			select item2).ToArray();
		foreach (BmItem item in array)
		{
			BookmarksList.SelectedItems.Remove(item);
		}
		foreach (BmItem item5 in keep.Where(wanted.Contains))
		{
			if (!BookmarksList.SelectedItems.Contains(item5))
			{
				BookmarksList.SelectedItems.Add(item5);
			}
		}
		Restore();
		DispatcherQueue.TryEnqueue(() =>
		{
			if (inputGeneration == _bookmarkViewportInputGeneration)
			{
				Restore();
			}
		});
		Microsoft.UI.Dispatching.DispatcherQueueTimer settle = DispatcherQueue.CreateTimer();
		settle.Interval = TimeSpan.FromMilliseconds(32L);
		int remaining = 2;
		settle.Tick += (Microsoft.UI.Dispatching.DispatcherQueueTimer _, object _) =>
		{
			if (_shutdownRequested || generation != _bookmarkRefreshGeneration || inputGeneration != _bookmarkViewportInputGeneration || session != _s)
			{
				settle.Stop();
			}
			else
			{
				Restore();
				if (--remaining == 0)
				{
					settle.Stop();
				}
			}
		};
		settle.Start();
		void Restore()
		{
			if (!_shutdownRequested && generation == _bookmarkRefreshGeneration && session == _s)
			{
				BookmarksList.UpdateLayout();
				ScrollViewer scrollViewer = FindDescendant<ScrollViewer>(BookmarksList);
				if (!(scrollViewer == null))
				{
					double value = offset;
					if (anchor != null && wanted.Contains(anchor) && BookmarksList.ContainerFromItem(anchor) is ListViewItem listViewItem)
					{
						value = scrollViewer.VerticalOffset + listViewItem.TransformToVisual(BookmarksList).TransformPoint(default).Y - anchorY;
					}
					scrollViewer.ChangeView(null, Math.Clamp(value, 0.0, scrollViewer.ScrollableHeight), null, disableAnimation: true);
				}
			}
		}
	}

	private void BookmarkQuickExpand_Click(object sender, RoutedEventArgs e)
	{
		int num = ((_bookmarkExpansionStage == 0) ? 2 : int.MaxValue);
		SetBookmarkExpansion(num);
		_bookmarkExpansionStage = ((num == 2) ? 1 : 2);
	}

	private void BookmarkCollapseAll_Click(object sender, RoutedEventArgs e)
	{
		SetBookmarkExpansion(1);
		_bookmarkExpansionStage = 0;
	}

	private void SetBookmarkExpansion(int visibleLevels)
	{
		string description;
		if (visibleLevels == 1)
		{
			description = UiText.L("折叠全部书签");
		}
		else
		{
			description = ((visibleLevels == 2) ? UiText.L("展开到二级") : UiText.L("展开全部书签"));
		}
		PdfDocument? doc = _doc;
		if (doc != null && doc.HasSignatures)
		{
			Change();
			RefreshBookmarkList();
		}
		else
		{
			ApplyBookmarkEdit(Change, description);
		}
		bool Change()
		{
			bool changed = false;
			Visit(_bookmarks, 1, ref changed);
			return changed;
		}
		void Visit(IEnumerable<BmItem> nodes, int level, ref bool changed)
		{
			foreach (BmItem node in nodes)
			{
				if (node.Children.Count > 0)
				{
					bool flag = level < visibleLevels;
					if (node.IsOpen != flag)
					{
						node.IsOpen = flag;
						changed = true;
					}
					Visit(node.Children, level + 1, ref changed);
				}
			}
		}
	}

	private void BeginBookmarkRename(BmItem node)
	{
		if (SignedDocumentEditingBlocked() || _doc == null || _s.BookmarkReadOperations > 0 || _s.BookmarkLoadError != null || _bookmarkEditingItem == node || !CommitBookmarkRename())
		{
			return;
		}
		int generation = ++_bookmarkRenameGeneration;
		_bookmarkRenameFocusPending = true;
		_bookmarkEditingItem = node;
		_bookmarkEditingSession = _s;
		node.EditingTitle = node.Title;
		node.IsEditing = true;
		BookmarksList.SelectedItem = node;
		BookmarksList.ScrollIntoView(node);
		DispatcherQueue.TryEnqueue(() =>
		{
			if (generation == _bookmarkRenameGeneration && _bookmarkEditingItem == node)
			{
				BookmarksList.UpdateLayout();
				if (BookmarksList.ContainerFromItem(node) is ListViewItem root)
				{
					TextBox textBox = FindDescendant<TextBox>(root);
					if ((object)textBox != null)
					{
						textBox.Focus(FocusState.Programmatic);
						textBox.SelectAll();
					}
				}
				_bookmarkRenameFocusPending = false;
			}
		});
	}

	private bool CommitBookmarkRename()
	{
		BmItem node = _bookmarkEditingItem;
		if (node == null)
		{
			return true;
		}
		if (_bookmarkEditingSession != _s || !_bookmarks.Any((BmItem root) => ContainsBookmark(root, node)))
		{
			CancelBookmarkRename();
			return true;
		}
		string title = node.EditingTitle.Trim();
		if (title.Length == 0)
		{
			TxtStatus.Text = UiText.L("书签名称不能为空；按 Esc 取消修改。");
			return false;
		}
		_bookmarkRenameGeneration++;
		_bookmarkRenameFocusPending = false;
		_bookmarkEditingItem = null;
		_bookmarkEditingSession = null;
		node.IsEditing = false;
		if (title != node.Title)
		{
			ApplyBookmarkEdit(() =>
			{
				node.Title = title;
				return true;
			}, UiText.L("重命名书签"));
		}
		return true;
	}

	private void CancelBookmarkRename()
	{
		_bookmarkRenameGeneration++;
		_bookmarkRenameFocusPending = false;
		BmItem bookmarkEditingItem = _bookmarkEditingItem;
		if (bookmarkEditingItem != null)
		{
			bookmarkEditingItem.IsEditing = false;
		}
		_bookmarkEditingItem = null;
		_bookmarkEditingSession = null;
	}

	private void BookmarkName_KeyDown(object sender, KeyRoutedEventArgs e)
	{
		VirtualKey key = e.Key;
		if ((key != VirtualKey.Enter && key != VirtualKey.Escape))
		{
			return;
		}
		if (sender is TextBox textBox)
		{
			BmItem bookmarkEditingItem = _bookmarkEditingItem;
			if (bookmarkEditingItem != null)
			{
				bookmarkEditingItem.EditingTitle = textBox.Text;
			}
		}
		if (e.Key == VirtualKey.Escape)
		{
			CancelBookmarkRename();
		}
		else if (!CommitBookmarkRename())
		{
			e.Handled = true;
			return;
		}
		BookmarksList.Focus(FocusState.Programmatic);
		e.Handled = true;
	}

	private void BookmarkName_LostFocus(object sender, RoutedEventArgs e)
	{
		if (_bookmarkRenameFocusPending)
		{
			return;
		}
		TextBox editor = sender as TextBox;
		if ((object)editor == null)
		{
			return;
		}
		object dataContext = editor.DataContext;
		BmItem node = dataContext as BmItem;
		if (node == null || node != _bookmarkEditingItem)
		{
			return;
		}
		int generation = _bookmarkRenameGeneration;
		DispatcherQueue.TryEnqueue(() =>
		{
			if (generation == _bookmarkRenameGeneration && node == _bookmarkEditingItem && !ReferenceEquals(FocusManager.GetFocusedElement(RootGrid.XamlRoot), editor))
			{
				node.EditingTitle = editor.Text;
				CommitBookmarkRename();
			}
		});
	}

	private async Task SetSelectedBookmarkViewAsync()
	{
		if (BookmarksList.SelectedItems.Count != 1)
		{
			return;
		}
		object selectedItem = BookmarksList.SelectedItem;
		BmItem node = selectedItem as BmItem;
		if (node == null)
		{
			return;
		}
		PdfDocument document = _doc;
		if (document == null || document.IsDisposed || SignedDocumentEditingBlocked())
		{
			return;
		}
		TabSession session = _s;
		int pageIndex = _page;
		int version = document.ContentVersion;
		int rotation = NormRot() / 90;
		double zoom = _zoom;
		Rect rect = ReadingViewportRectangle();
		Windows.Foundation.Point point = Scroller.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(rect.X, rect.Y));
		double nx = point.X / Math.Max(1.0, ContentHost.Width);
		double ny = point.Y / Math.Max(1.0, ContentHost.Height);
		try
		{
			double x;
			double y;
			using (await PdfiumGate.EnterAsync())
			{
				if (document.IsDisposed || session != _s || document != _doc || document.ContentVersion != version)
				{
					return;
				}
				nint num = PdfiumNative.FPDF_LoadPageMetadata(document.DocPtr, pageIndex);
				if (num == IntPtr.Zero)
				{
					throw new IOException(UiText.L("无法读取书签目标页面。"));
				}
				try
				{
					if (PdfiumNative.FPDF_DeviceToPage(num, 0, 0, 1000000, 1000000, rotation, (int)Math.Round(nx * 1000000.0), (int)Math.Round(ny * 1000000.0), out x, out y) == 0)
					{
						throw new IOException(UiText.L("书签坐标转换失败。"));
					}
				}
				finally
				{
					PdfiumNative.FPDF_ClosePage(num);
				}
			}
			if (session == _s && document == _doc && _page == pageIndex && document.ContentVersion == version && ApplyBookmarkEdit(() =>
			{
				node.SetLocalView(pageIndex, x, y, zoom);
				return true;
			}, UiText.L("更新书签视图")))
			{
				TxtStatus.Text = UiText.L("书签已关联当前页面、位置及缩放；保存 PDF 后生效。");
			}
		}
		catch (Exception ex)
		{
			TxtStatus.Text = UiText.L("更新书签视图失败：") + ex.Message;
		}
	}

	private async Task NavigateBookmarkAsync(BmItem bookmark)
	{
		if (bookmark.Page != _page && ContinuousNavigationBlocked())
		{
			return;
		}
		CancelBookmarkNavigation();
		TabSession session = _s;
		PdfDocument doc = session.Doc;
		int generation = _bookmarkNavigation;
		if (doc == null)
		{
			return;
		}
		if (bookmark.Page < 0 || bookmark.Page >= doc.PageCount)
		{
			TxtStatus.Text = (string.IsNullOrEmpty(bookmark.ActionType) ? UiText.L("该书签没有有效的页面目标。") : UiText.LF($"已保留 {bookmark.ActionType} 动作；当前仅执行文档内页面跳转。"));
			return;
		}
		ResetContinuousWheelTarget();
		BookmarkDestination destination = bookmark.Destination;
		bool flag = destination == null;
		if (!flag)
		{
			BookmarkView view = destination.View;
			bool flag2 = ((view == BookmarkView.Unknown || view == BookmarkView.Fit));
			flag = flag2;
		}
		if (flag)
		{
			int fitPage = bookmark.Page;
			int rotation = _rotation;
			int fitVersion = doc.ContentVersion;
			_bookmarkPendingGeneration = generation;
			try
			{
				DuringBookmarkPositioning(() =>
				{
					_cancelContinuousPosition?.Invoke();
					GoToFitPage(fitPage);
					RootGrid.UpdateLayout();
				});
				await PositionBookmarkViewAsync(generation, session, doc, fitPage, rotation, fitVersion, new Windows.Foundation.Point(0.5, 0.5), centerX: true, centerY: true, _facingPages);
				if (generation == _bookmarkNavigation && doc == _doc && !doc.IsDisposed && doc.ContentVersion == fitVersion && _page == fitPage)
				{
					TxtStatus.Text = UiText.LF($"跳转到书签：{bookmark.Title}");
				}
				return;
			}
			finally
			{
				if (generation == _bookmarkNavigation)
				{
					_bookmarkPendingGeneration = null;
				}
			}
		}
		int sourcePage = _page;
		int sourceRotation = NormRot() / 90;
		int pageIndex = bookmark.Page;
		int rotation2 = _rotation;
		double previousZoom = _zoom;
		Rect rect = ReadingViewportRectangle();
		Windows.Foundation.Point point = Scroller.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(rect.X, rect.Y));
		Windows.Foundation.Point current = new Windows.Foundation.Point((ContentHost.Width > 0.0) ? (point.X / ContentHost.Width) : 0.0, (ContentHost.Height > 0.0) ? (point.Y / ContentHost.Height) : 0.0);
		_bookmarkPendingGeneration = generation;
		try
		{
			DuringBookmarkPositioning(() =>
			{
				_cancelContinuousPosition?.Invoke();
				CancelTabViewRestore();
				_autoFit = false;
				_anchorPending = false;
				GoToPage(pageIndex);
				RootGrid.UpdateLayout();
			});
			TxtStatus.Text = UiText.LF($"跳转到书签：{bookmark.Title}（正在准备视图…）");
			Windows.Foundation.Point target = default;
			Rect bounds = default;
			int rot = NormRot() / 90;
			bool centerX = false;
			bool centerY = false;
			int fitVersion = doc.ContentVersion;
			await _gate.WaitAsync();
			try
			{
				if (doc.IsDisposed || session != _s || session.Doc != doc || generation != _bookmarkNavigation || _page != pageIndex || fitVersion != doc.ContentVersion || _rotation != rotation2)
				{
					return;
				}
				(target, bounds) = await Task.Run((Func<(Windows.Foundation.Point, Rect)>)(() =>
				{
					BookmarkView view2 = destination.View;
					bool flag3 = (uint)(view2 - 6) <= 2u;
					bool flag4 = flag3;
					nint num9 = PdfiumNative.FPDF_LoadPageMetadata(doc.DocPtr, sourcePage);
					if (num9 == IntPtr.Zero)
					{
						throw new IOException(UiText.L("无法读取书签目标页面。"));
					}
					double pageX;
					double pageY;
					try
					{
						if (PdfiumNative.FPDF_DeviceToPage(num9, 0, 0, 1000000, 1000000, sourceRotation, (int)Math.Round(current.X * 1000000.0), (int)Math.Round(current.Y * 1000000.0), out pageX, out pageY) == 0)
						{
							throw new IOException(UiText.L("书签坐标转换失败。"));
						}
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(num9);
					}
					nint page = (flag4 ? PdfiumNative.FPDF_LoadPage(doc.DocPtr, pageIndex) : PdfiumNative.FPDF_LoadPageMetadata(doc.DocPtr, pageIndex));
					if (page == IntPtr.Zero)
					{
						throw new IOException(UiText.L("无法读取书签目标页面。"));
					}
					try
					{
						PdfiumNative.FPDFPage_GetCropBox(page, out var left, out var bottom, out var right, out var top);
						if (right <= left || top <= bottom)
						{
							PdfiumNative.FPDFPage_GetMediaBox(page, out left, out bottom, out right, out top);
						}
						bounds = MapRect(left, bottom, right, top);
						view2 = destination.View;
						if ((uint)(view2 - 6) <= 2u)
						{
							float num10 = float.PositiveInfinity;
							float num11 = float.PositiveInfinity;
							float num12 = float.NegativeInfinity;
							float num13 = float.NegativeInfinity;
							for (int i = 0; i < PdfiumNative.FPDFPage_CountObjects(page); i++)
							{
								if (PdfiumNative.FPDFPageObj_GetBounds(PdfiumNative.FPDFPage_GetObject(page, i), out var left2, out var bottom2, out var right2, out var top2) != 0)
								{
									num10 = Math.Min(num10, left2);
									num11 = Math.Min(num11, bottom2);
									num12 = Math.Max(num12, right2);
									num13 = Math.Max(num13, top2);
								}
							}
							if (float.IsFinite(num10) && num12 > num10 && num13 > num11)
							{
								bounds = MapRect(num10, num11, num12, num13);
							}
						}
						double[] parameters = destination.Parameters;
						if (destination.View == BookmarkView.FitR && parameters.Length == 4)
						{
							bounds = MapRect(parameters[0], parameters[1], parameters[2], parameters[3]);
						}
						double x = destination.X ?? pageX;
						double y = destination.Y ?? pageY;
						view2 = destination.View;
						if ((view2 == BookmarkView.FitH || view2 == BookmarkView.FitBH))
						{
							y = destination.Y ?? pageY;
						}
						view2 = destination.View;
						if ((view2 == BookmarkView.FitV || view2 == BookmarkView.FitBV))
						{
							x = destination.X ?? pageX;
						}
						target = Map(x, y);
						view2 = destination.View;
						flag3 = (uint)(view2 - 5) <= 1u;
						centerX = (centerY = flag3);
						view2 = destination.View;
						if ((view2 == BookmarkView.FitH || view2 == BookmarkView.FitBH))
						{
							Windows.Foundation.Point point2 = Map(left, bottom);
							Windows.Foundation.Point point3 = Map(left, top);
							centerX = Math.Abs(point2.Y - point3.Y) > Math.Abs(point2.X - point3.X);
							centerY = !centerX;
						}
						else
						{
							view2 = destination.View;
							if ((view2 == BookmarkView.FitV || view2 == BookmarkView.FitBV))
							{
								Windows.Foundation.Point point4 = Map(left, bottom);
								Windows.Foundation.Point point5 = Map(right, bottom);
								centerY = Math.Abs(point4.X - point5.X) > Math.Abs(point4.Y - point5.Y);
								centerX = !centerY;
							}
						}
						if (centerX)
						{
							target = new Windows.Foundation.Point(bounds.X + bounds.Width / 2.0, target.Y);
						}
						if (centerY)
						{
							target = new Windows.Foundation.Point(target.X, bounds.Y + bounds.Height / 2.0);
						}
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page);
					}
					return (target, bounds);
					Windows.Foundation.Point Map(double pageX2, double pageY2)
					{
						if (PdfiumNative.FPDF_PageToDevice(page, 0, 0, 1000000, 1000000, rot, pageX2, pageY2, out var deviceX, out var deviceY) == 0)
						{
							throw new IOException(UiText.L("书签坐标转换失败。"));
						}
						return new Windows.Foundation.Point((double)deviceX / 1000000.0, (double)deviceY / 1000000.0);
					}
					Rect MapRect(double l, double b, double r, double t)
					{
						Windows.Foundation.Point[] source = new Windows.Foundation.Point[4]
						{
							Map(l, b),
							Map(l, t),
							Map(r, b),
							Map(r, t)
						};
						double num14 = source.Min((Windows.Foundation.Point p) => p.X);
						double num15 = source.Min((Windows.Foundation.Point p) => p.Y);
						return new Rect(num14, num15, source.Max((Windows.Foundation.Point p) => p.X) - num14, source.Max((Windows.Foundation.Point p) => p.Y) - num15);
					}
				}));
			}
			finally
			{
				_gate.Release();
			}
			if (!doc.IsDisposed && session == _s && session.Doc == doc && generation == _bookmarkNavigation && _page == pageIndex && NormRot() / 90 == rot && fitVersion == doc.ContentVersion && _rotation == rotation2)
			{
				var (num, num2) = doc.GetPageSize(pageIndex);
				if (rot % 2 != 0)
				{
					double num3 = num2;
					num2 = num;
					num = num3;
				}
				double num4 = num * 1.3333333333333333;
				double num5 = num2 * 1.3333333333333333;
				rect = ReadingViewportRectangle();
				double num6 = Math.Max(1.0, rect.Width - 16.0);
				double num7 = Math.Max(1.0, rect.Height - 16.0);
				double num8;
				switch (destination.View)
				{
				case BookmarkView.XYZ:
				{
					double? zoom = destination.Zoom;
					num8 = ((zoom.HasValue && zoom.GetValueOrDefault() > 0.0) ? destination.Zoom.Value : previousZoom);
					break;
				}
				case BookmarkView.FitH:
				case BookmarkView.FitBH:
					num8 = num6 / Math.Max(1.0, num4 * bounds.Width);
					break;
				case BookmarkView.FitV:
				case BookmarkView.FitBV:
					num8 = num7 / Math.Max(1.0, num5 * bounds.Height);
					break;
				default:
					num8 = Math.Min(num6 / Math.Max(1.0, num4 * bounds.Width), num7 / Math.Max(1.0, num5 * bounds.Height));
					break;
				}
				double scale = num8;
				DuringBookmarkPositioning(() =>
				{
					SetZoom(scale);
					_autoFit = false;
					_anchorPending = false;
					RootGrid.UpdateLayout();
				});
				await PositionBookmarkViewAsync(generation, session, doc, pageIndex, rotation2, fitVersion, target, centerX, centerY);
				if (generation == _bookmarkNavigation && doc == _doc && !doc.IsDisposed && doc.ContentVersion == fitVersion && _page == pageIndex)
				{
					TxtStatus.Text = UiText.LF($"跳转到书签：{bookmark.Title}");
				}
			}
		}
		finally
		{
			if (generation == _bookmarkNavigation)
			{
				_bookmarkPendingGeneration = null;
			}
		}
	}

	private async void BtnBookmarkPageLabels_Click(object sender, RoutedEventArgs e)
	{
		await ShowBookmarkPageLabelsAsync();
	}

	private async Task ShowBookmarkPageLabelsAsync()
	{
		if (SignedDocumentEditingBlocked() || _doc == null || _bookmarkLabelsDialog != null || _bookmarkLabelsOpening)
		{
			return;
		}
		FinishInlineText();
		bool flag = _contentTextEditor != null;
		if (flag)
		{
			flag = !(await CompleteContentTextAsync());
		}
		if (flag || _doc == null || _doc.IsDisposed)
		{
			return;
		}
		TabSession session = _s;
		PdfDocument document = _doc;
		_bookmarkLabelsOpening = true;
		try
		{
			await LoadBookmarksForDocAsync();
			if (session != _s || document.IsDisposed || document != session.Doc)
			{
				return;
			}
			string bookmarkLoadError = session.BookmarkLoadError;
			if (bookmarkLoadError != null)
			{
				TxtStatus.Text = UiText.L("无法编辑书签：") + bookmarkLoadError;
				return;
			}
			await _gate.WaitAsync();
			int version;
			string outlines;
			BookmarkPageLabelPlan plan;
			try
			{
				if (document.IsDisposed || document != session.Doc || session != _s)
				{
					return;
				}
				version = document.ContentVersion;
				List<OutlineItem> list = _bookmarks.Select((BmItem node) => node.ToOutlineItem()).ToList();
				outlines = JsonSerializer.Serialize(list);
				plan = BookmarkPageLabels.Create(Enumerable.Range(0, document.PageCount).Select(document.GetPageLabel).ToArray(), list);
			}
			finally
			{
				_gate.Release();
			}
			ListView listView = new ListView
			{
				SelectionMode = ListViewSelectionMode.None,
				IsItemClickEnabled = false,
				MaxHeight = 290.0,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				Tag = "bookmarkLabelChanges"
			};
			ScrollViewer.SetHorizontalScrollBarVisibility(listView, ScrollBarVisibility.Disabled);
			ScrollViewer.SetVerticalScrollBarVisibility(listView, ScrollBarVisibility.Auto);
			foreach (BookmarkPageLabelChange change in plan.Changes)
			{
				listView.Items.Add(Row((change.PageIndex + 1).ToString(), change.PreviousLabel, change.Label));
			}
			StackPanel stackPanel = new StackPanel
			{
				Spacing = 10.0,
				MinWidth = 440.0,
				MaxWidth = 760.0,
				Tag = "bookmarkLabelsBody"
			};
			InfoBar failure = new InfoBar
			{
				Severity = InfoBarSeverity.Error,
				IsClosable = false,
				IsOpen = false,
				Title = UiText.L("页面标签未更新"),
				Tag = "bookmarkLabelsFailure"
			};
			stackPanel.Children.Add(new TextBlock
			{
				Text = UiText.L("按书签树顺序，将每页第一个有效书签名称作为页面标签；没有对应书签的页面保留现有标签。外部链接和无目标书签会跳过。"),
				TextWrapping = TextWrapping.Wrap
			});
			stackPanel.Children.Add(new TextBlock
			{
				Text = UiText.LF($"将修改 {plan.Changes.Count} 页；同页重复目标 {plan.DuplicateTargets} 个，已跳过 {plan.SkippedBookmarks} 个无效书签。"),
				TextWrapping = TextWrapping.Wrap,
				FontSize = UiTypography.Compact
			});
			stackPanel.Children.Add(Row(UiText.L("页码"), UiText.L("当前页面标签"), UiText.L("更新后页面标签"), heading: true));
			stackPanel.Children.Add(listView);
			stackPanel.Children.Add(failure);
			if (plan.Changes.Count == 0)
			{
				stackPanel.Children.Add(new TextBlock
				{
					Text = UiText.L("没有需要更新的页面标签。请先创建指向本文件页面的书签。"),
					TextWrapping = TextWrapping.Wrap
				});
			}
			stackPanel.Children.Add(new TextBlock
			{
				Text = UiText.L("应用后可撤销、重做；使用 Ctrl+S 保存到 PDF。书签及页面内容保持不变。"),
				TextWrapping = TextWrapping.Wrap,
				FontSize = UiTypography.Caption
			});
			ContentDialog dialog = new ContentDialog
			{
				Title = UiText.L("书签更新为页面标签"),
				Content = stackPanel,
				PrimaryButtonText = UiText.L("更新页面标签"),
				CloseButtonText = UiText.L("取消"),
				IsPrimaryButtonEnabled = (plan.Changes.Count > 0),
				DefaultButton = ContentDialogButton.Primary
			};
			dialog.Resources["ContentDialogMaxWidth"] = 850.0;
			MovableDialog.Enable(dialog, UiText.L("书签更新为页面标签"));
			_bookmarkLabelsDialog = dialog;
			bool applying = false;
			dialog.Closing += (ContentDialog _, ContentDialogClosingEventArgs args) =>
			{
				if (applying)
				{
					args.Cancel = true;
				}
			};
			dialog.PrimaryButtonClick += async (ContentDialog _, ContentDialogButtonClickEventArgs args) =>
			{
				args.Cancel = true;
				if (applying)
				{
					return;
				}
				ContentDialogButtonClickDeferral deferral = args.GetDeferral();
				applying = true;
				failure.IsOpen = false;
				dialog.IsPrimaryButtonEnabled = false;
				try
				{
					if (await ApplyBookmarkPageLabelsAsync(document, session, plan, version, outlines))
					{
						applying = false;
						dialog.Hide();
					}
					else
					{
						failure.Message = TxtStatus.Text;
						failure.IsOpen = true;
					}
				}
				finally
				{
					applying = false;
					dialog.IsPrimaryButtonEnabled = plan.Changes.Count > 0;
					deferral.Complete();
				}
			};
			Logger.Info($"[BOOKMARK-LABELS] preview mapped={plan.MappedPages} changes={plan.Changes.Count} duplicates={plan.DuplicateTargets} skipped={plan.SkippedBookmarks}");
			await DialogHost.ShowAsync(dialog, RootGrid);
		}
		catch (Exception ex)
		{
			TxtStatus.Text = UiText.L("书签更新页面标签未完成：") + ex.Message;
			Logger.Warn("[BOOKMARK-LABELS] " + ex);
		}
		finally
		{
			_bookmarkLabelsDialog = null;
			_bookmarkLabelsOpening = false;
		}
		static Grid Row(string page, string oldLabel, string newLabel, bool heading = false)
		{
			Grid grid = new Grid
			{
				MinHeight = 30.0,
				ColumnSpacing = 12.0,
				HorizontalAlignment = HorizontalAlignment.Stretch
			};
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(60.0)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			int num = 0;
			string[] array = new string[3] { page, oldLabel, newLabel };
			foreach (string text in array)
			{
				TextBlock textBlock = new TextBlock
				{
					Text = text,
					FontSize = UiTypography.Compact,
					VerticalAlignment = VerticalAlignment.Center,
					TextTrimming = TextTrimming.CharacterEllipsis,
					IsTextSelectionEnabled = !heading
				};
				if (heading)
				{
					textBlock.FontWeight = FontWeights.SemiBold;
				}
				ToolTipService.SetToolTip(textBlock, text);
				Grid.SetColumn(textBlock, num++);
				grid.Children.Add(textBlock);
			}
			return grid;
		}
	}

	private async Task ShowRenameThumbnailLabelAsync(TabSession session, PdfDocument document, int page)
	{
		if (DialogHost.IsOpen || document.IsDisposed || SignedDocumentEditingBlocked(document))
			return;

		FinishInlineText();
		if (!CommitBookmarkRename())
			return;
		if (_contentTextEditor != null && !await CompleteContentTextAsync())
			return;
		if (session != _s || document != session.Doc || document.IsDisposed || page < 0 || page >= document.PageCount)
			return;

		int version = document.ContentVersion;
		string initial = ThumbnailLabel(document, page);
		var (dialog, input) = InputDialog.Create(UiText.L("重命名页面标签"), UiText.LF($"第 {page + 1} 页的标签（留空恢复页码）"), initial);
		dialog.Tag = "renameThumbnailLabel";
		if (await DialogHost.ShowAsync(dialog, RootGrid) != ContentDialogResult.Primary)
			return;

		string label = input.Text.Trim();
		if (label.Length == 0)
			label = (page + 1).ToString(CultureInfo.InvariantCulture);
		if (label == initial)
			return;

		var rules = Enumerable.Range(0, document.PageCount).Select(index => new PageLabelRule
		{
			PageIndex = index,
			Prefix = index == page ? label : ThumbnailLabel(document, index)
		}).ToArray();
		await ApplyPageLabelChangesAsync(document, session, rules, 1, version);
	}

	private Task<bool> ApplyBookmarkPageLabelsAsync(PdfDocument document, TabSession session, BookmarkPageLabelPlan plan, int version, string expectedOutlines)
		=> ApplyPageLabelChangesAsync(document, session, plan.Rules, plan.Changes.Count, version, expectedOutlines);

	private async Task<bool> ApplyPageLabelChangesAsync(PdfDocument document, TabSession session, IReadOnlyList<PageLabelRule> rules,
		int changeCount, int version, string? expectedOutlines = null, string? actionName = null,
		CancellationTokenSource? preserveRegionWorkflow = null)
	{
		if (changeCount == 0 || SignedDocumentEditingBlocked(document))
		{
			return false;
		}
		if (_pageEditInFlight || _historyRunning || _saveRunning || _eraseInFlight || _flattenInFlight || _colorWorkflowRunning || _documentOutputBusy || _contentEditBusy)
		{
			TxtStatus.Text = UiText.L("正在处理其他编辑操作，请稍后再试。");
			return false;
		}
		_pageEditInFlight = true;
		nint window = WindowNative.GetWindowHandle(this);
		bool enabled = SaveWindowIsEnabled(window);
		SaveEnableWindow(window, enabled: false);
		string temporary = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lypdf-page-labels-" + Guid.NewGuid().ToString("N") + ".pdf");
		try
		{
			await _gate.WaitAsync();
			DocumentHistoryFrame before;
			DocumentHistoryFrame after;
			try
			{
				if (document.IsDisposed || document != session.Doc || session != _s || _shutdownRequested || document.ContentVersion != version)
				{
					throw new IOException(UiText.L("原文档已改变，请重试。"));
				}
				if (expectedOutlines != null && JsonSerializer.Serialize(_bookmarks.Select((BmItem node) => node.ToOutlineItem()).ToList()) != expectedOutlines)
				{
					throw new IOException(UiText.L("原文档或书签已改变，请重新预览。"));
				}
				before = CaptureDocumentHistoryFrame(session, SnapshotBytes(document) ?? throw new IOException(UiText.L("无法建立撤销快照。")));
				after = await Task.Run(() =>
				{
					using PdfDocument doc2 = EditableSnapshot(document, session);
					AtomicFile.Write(temporary, SnapshotBytes(doc2) ?? throw new IOException(UiText.L("无法准备页面标签快照。")));
					if (!PdfPageLabels.WritePageLabels(temporary, rules.ToList(), document.PageCount))
					{
						throw new IOException(UiText.L("PDF 页面标签写入失败。"));
					}
					byte[] array = File.ReadAllBytes(temporary);
					using PdfDocument pdfDocument = new PdfDocument(array, document.FilePath);
					for (int i = 0; i < pdfDocument.PageCount; i++)
					{
						if (pdfDocument.GetPageLabel(i) != rules[i].Prefix)
						{
							throw new IOException(UiText.L("页面标签写入后校验失败，原文档未修改。"));
						}
					}
					return before with
					{
						Pdf = array,
						PendingBookmarks = null
					};
				});
			}
			finally
			{
				_gate.Release();
			}
			await RestoreDocumentHistoryFrameAsync(session, after, document, version, preserveRegionWorkflow: preserveRegionWorkflow);
			session.Undo.RegisterHeavyType(typeof(BookmarkLabelsHistoryCommand));
			string description = actionName ?? (expectedOutlines == null ? UiText.L("重命名页面标签") : UiText.L("书签更新页面标签"));
			session.Undo.Push(new BookmarkLabelsHistoryCommand(() => RestoreDocumentHistoryFrameAsync(session, after), () => RestoreDocumentHistoryFrameAsync(session, before), description));
			if (session == _s)
			{
				PdfDocument doc = session.Doc;
				if (doc != null)
				{
					RefreshThumbList();
					UpdateStatusBar(doc);
				}
			}
			Logger.Info($"[PAGE-LABELS] applied changes={changeCount} currentPage={session.CurrentPage + 1}");
			SyncTabs();
			TxtStatus.Text = UiText.LF($"已更新 {changeCount} 页的页面标签，可撤销；Ctrl+S 保存。");
			return true;
		}
		catch (Exception ex)
		{
			TxtStatus.Text = actionName != null ? UiText.LF($"{actionName}未完成：{ex.Message}") :
				(expectedOutlines == null ? UiText.L("重命名页面标签未完成：") : UiText.L("书签更新页面标签未完成：")) + ex.Message;
			Logger.Warn("[PAGE-LABELS] " + ex);
			return false;
		}
		finally
		{
			try
			{
				if (File.Exists(temporary))
				{
					File.Delete(temporary);
				}
			}
			catch (Exception ex2) when ((ex2 is IOException || ex2 is UnauthorizedAccessException))
			{
				Logger.Warn("[PAGE-LABELS] temporary cleanup: " + ex2.Message);
			}
			finally
			{
				_pageEditInFlight = false;
				SaveEnableWindow(window, enabled);
			}
		}
	}

	private void RefreshCurrentPageLabel(PdfDocument? document)
	{
		if (PageNavigationBar?.Child is StackPanel stackPanel)
		{
			if (_currentPageLabelText == null)
			{
				_currentPageLabelText = new TextBlock
				{
					Tag = "currentPageLabel",
					VerticalAlignment = VerticalAlignment.Center,
					TextTrimming = TextTrimming.CharacterEllipsis,
					MaxLines = 1,
					Visibility = Visibility.Collapsed,
					Style = (Style)Application.Current.Resources["UiCaptionTextBlockStyle"]
				};
				stackPanel.Children.Insert(Math.Max(0, stackPanel.Children.Count - 1), _currentPageLabelText);
			}
			string text = ((document != null && !document.IsDisposed && _page >= 0 && _page < document.PageCount) ? document.GetPageLabel(_page) : "");
			double num = Math.Clamp(StatusBarArea.ActualWidth * 0.3 - 240.0, 0.0, 180.0);
			_currentPageLabelText.MaxWidth = num;
			_currentPageLabelText.Text = text;
			ToolTipService.SetToolTip(_currentPageLabelText, text);
			_currentPageLabelText.Visibility = ((!(num >= 40.0) || string.IsNullOrEmpty(text) || !(text != (_page + 1).ToString())) ? Visibility.Collapsed : Visibility.Visible);
		}
	}

	private void InitBookmarkRowDrag()
	{
		BookmarksList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(BookmarkRow_Pressed), handledEventsToo: true);
		BookmarksList.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(BookmarkRow_Moved), handledEventsToo: true);
		BookmarksList.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(BookmarkRow_Released), handledEventsToo: true);
		BookmarksList.PointerCanceled += (object _, PointerRoutedEventArgs _) =>
		{
			_bookmarkRowPointer = null;
			CancelBookmarkThumbDrag();
		};
		BookmarksList.PointerCaptureLost += (object _, PointerRoutedEventArgs _) =>
		{
			if (_bookmarkRowPointer != null)
			{
				_bookmarkRowPointer = null;
				CancelBookmarkThumbDrag();
			}
		};
	}

	private void BookmarkRow_Pressed(object sender, PointerRoutedEventArgs e)
	{
		if (!e.GetCurrentPoint(BookmarksList).Properties.IsLeftButtonPressed)
		{
			return;
		}
		DependencyObject cur = e.OriginalSource as DependencyObject;
		if (FindAncestor<Button>(cur) != null || FindAncestor<TextBox>(cur) != null || FindAncestor<Thumb>(cur) != null || !(FindAncestor<ListViewItem>(cur)?.Content is BmItem { IsEditing: false } bmItem))
		{
			return;
		}
		bool flag = BookmarkModifier(VirtualKey.Control) || BookmarkModifier(VirtualKey.Shift);
		_bookmarkRowPointer = new BookmarkRowPointer(bmItem, _s, e.Pointer.PointerId, e.GetCurrentPoint(BookmarksList).Position, !flag);
		if (!flag)
		{
			if (!BookmarksList.SelectedItems.Contains(bmItem))
			{
				BookmarksList.SelectedItem = bmItem;
			}
			e.Handled = true;
		}
	}

	private void BookmarkRow_Moved(object sender, PointerRoutedEventArgs e)
	{
		BookmarkRowPointer bookmarkRowPointer = _bookmarkRowPointer;
		if ((object)bookmarkRowPointer == null || bookmarkRowPointer.Id != e.Pointer.PointerId)
		{
			return;
		}
		if (bookmarkRowPointer.Session != _s)
		{
			_bookmarkRowPointer = null;
			return;
		}
		PointerPoint currentPoint = e.GetCurrentPoint(BookmarksList);
		if (!currentPoint.Properties.IsLeftButtonPressed)
		{
			return;
		}
		if (_bookmarkThumbDrag == null)
		{
			if (Math.Sqrt(Math.Pow(currentPoint.Position.X - bookmarkRowPointer.Start.X, 2.0) + Math.Pow(currentPoint.Position.Y - bookmarkRowPointer.Start.Y, 2.0)) < 6.0)
			{
				return;
			}
			if (SignedDocumentEditingBlocked())
			{
				_bookmarkRowPointer = null;
				return;
			}
			if (!BookmarksList.SelectedItems.Contains(bookmarkRowPointer.Node))
			{
				BookmarksList.SelectedItem = bookmarkRowPointer.Node;
			}
			StartBookmarkDrag(BookmarksList.SelectedItems.OfType<BmItem>().ToArray(), currentPoint.Position);
			BookmarksList.CapturePointer(e.Pointer);
		}
		_bookmarkThumbDrag.Point = currentPoint.Position;
		_bookmarkThumbDrag.Moved = true;
		UpdateBookmarkThumbTarget();
		e.Handled = true;
	}

	private void BookmarkRow_Released(object sender, PointerRoutedEventArgs e)
	{
		BookmarkRowPointer bookmarkRowPointer = _bookmarkRowPointer;
		if ((object)bookmarkRowPointer == null || bookmarkRowPointer.Id != e.Pointer.PointerId)
		{
			return;
		}
		_bookmarkRowPointer = null;
		if (_bookmarkThumbDrag != null)
		{
			FinishBookmarkThumbDrag();
			BookmarksList.ReleasePointerCapture(e.Pointer);
			e.Handled = true;
		}
		else
		{
			if (!bookmarkRowPointer.HandledSelection || bookmarkRowPointer.Session != _s)
			{
				return;
			}
			long tickCount = Environment.TickCount64;
			if (_bookmarkRowTapNode == bookmarkRowPointer.Node && tickCount - _bookmarkRowTapTime < 500)
			{
				BeginBookmarkRename(bookmarkRowPointer.Node);
				_bookmarkRowTapNode = null;
			}
			else
			{
				if (_bookmarkEditingItem != null && !CommitBookmarkRename())
				{
					return;
				}
				BookmarksList.SelectedItem = bookmarkRowPointer.Node;
				_bookmarkRowTapNode = bookmarkRowPointer.Node;
				_bookmarkRowTapTime = tickCount;
				RunWindowCommand(() => NavigateBookmarkAsync(bookmarkRowPointer.Node));
			}
			e.Handled = true;
		}
	}

	private void CancelBookmarkNavigation()
	{
		if (!_bookmarkPositioning)
		{
			_bookmarkNavigation++;
			_bookmarkPendingGeneration = null;
		}
	}

	private void DuringBookmarkPositioning(Action action)
	{
		bool bookmarkPositioning = _bookmarkPositioning;
		_bookmarkPositioning = true;
		try
		{
			action();
		}
		finally
		{
			_bookmarkPositioning = bookmarkPositioning;
		}
	}

	private async Task PositionBookmarkViewAsync(int generation, TabSession session, PdfDocument document, int page, int rotation, int version, Windows.Foundation.Point target, bool centerX, bool centerY, bool fitSpread = false)
	{
		double zoom = _zoom;
		bool continuous = _continuousReading;
		bool facing = _facingPages;
		int stable = 0;
		for (int attempt = 0; attempt < 16; attempt++)
		{
			if (!Current())
			{
				break;
			}
			RootGrid.UpdateLayout();
			if (!Current())
			{
				return;
			}
			if (Scroller.IsLoaded && Scroller.ViewportWidth > 0.0 && Scroller.ViewportHeight > 0.0 && Scroller.ExtentWidth >= WorkspaceHost.Width - 0.5 && Scroller.ExtentHeight >= WorkspaceHost.Height - 0.5)
			{
				Rect rect = ReadingViewportRectangle();
				Grid grid = (fitSpread ? WorkspaceHost : ContentHost);
				Windows.Foundation.Point point = grid.TransformToVisual(Scroller).TransformPoint(new Windows.Foundation.Point(0f, 0f));
				double num = Math.Clamp(Scroller.HorizontalOffset + point.X + target.X * grid.Width - (rect.X + (centerX ? (rect.Width / 2.0) : 0.0)), 0.0, Scroller.ScrollableWidth);
				double num2 = Math.Clamp(Scroller.VerticalOffset + point.Y + target.Y * grid.Height - (rect.Y + (centerY ? (rect.Height / 2.0) : 0.0)), 0.0, Scroller.ScrollableHeight);
				stable = ((Math.Abs(Scroller.HorizontalOffset - num) < 0.5 && Math.Abs(Scroller.VerticalOffset - num2) < 0.5) ? (stable + 1) : 0);
				if (stable >= 2)
				{
					break;
				}
				Scroller.ChangeView(num, num2, null, disableAnimation: true);
			}
			await Task.Delay(16);
		}
		if (Current() & continuous)
		{
			_continuousExplicitPage = page;
			_continuousExplicitH = Scroller.HorizontalOffset;
			_continuousExplicitV = Scroller.VerticalOffset;
		}
		bool Current()
		{
			if (!_shutdownRequested && generation == _bookmarkNavigation && BookmarkPositionPending && !document.IsDisposed && session == _s && document == _doc && document.ContentVersion == version && _page == page && _rotation == rotation && _continuousReading == continuous && _facingPages == facing)
			{
				return Math.Abs(_zoom - zoom) < 1E-09;
			}
			return false;
		}
	}
}
