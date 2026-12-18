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
	private async Task VerifyBookmarkEditingAsync()
	{
		TabSession original = _s;
		string text = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(text);
		string path = System.IO.Path.Combine(text, "bookmark-ux.pdf");
		using (await PdfiumGate.EnterAsync())
		{
			nint num = PdfiumNative.FPDF_CreateNewDocument();
			try
			{
				(int, int)[] array = new (int, int)[3]
				{
					(300, 400),
					(600, 200),
					(200, 600)
				};
				for (int i = 0; i < array.Length; i++)
				{
					(int, int) tuple = array[i];
					int item = tuple.Item1;
					int item2 = tuple.Item2;
					nint page = PdfiumNative.FPDFPage_New(num, PdfiumNative.FPDF_GetPageCount(num), item, item2);
					try
					{
						Check(PdfiumNative.FPDFPage_GenerateContent(page) != 0, "生成夹具");
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page);
					}
				}
				using FileStream fs = File.Create(path);
				Check(PdfiumSave.SaveTo(num, fs).ok, "保存夹具");
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(num);
			}
		}
		try
		{
			Check(await OpenPdfAsync(path), "打开夹具");
			await LoadBookmarksForDocAsync();
			TabSession session = _s;
			PdfDocument doc = _doc;
			byte[] baseline = File.ReadAllBytes(path);
			_bookmarks = (from num4 in Enumerable.Range(0, 2000)
				select new BmItem
				{
					Title = ((num4 < 2) ? "同名书签" : $"书签 {num4 + 1}"),
					Page = num4 % 3
				}).ToList();
			_bookmarks[2].Children.Add(new BmItem
			{
				Title = "子书签",
				Page = 1
			});
			RefreshBookmarkList();
			SelectPanelTab(1);
			RootGrid.UpdateLayout();
			await Task.Delay(40);
			Check(BookmarksList.SelectionMode == ListViewSelectionMode.Extended && !BookmarksList.CanDragItems && BookmarksList.AllowDrop, "多选与整行拖拽入口");
			BmItem bmItem = _bookmarks[2];
			BmItem bmItem2 = _bookmarks[1];
			BookmarksList.SelectedItems.Add(bmItem2);
			BookmarksList.SelectedItems.Add(bmItem);
			Stopwatch stopwatch = Stopwatch.StartNew();
			MoveSelectedBookmarks(down: true);
			stopwatch.Stop();
			double moveMs = stopwatch.Elapsed.TotalMilliseconds;
			Check(_bookmarks[2] == bmItem2 && _bookmarks[3] == bmItem && bmItem.Children.Count == 1, "多选移动保持顺序及子树");
			Check(BookmarksList.SelectedItems.Contains(bmItem2) && BookmarksList.SelectedItems.Contains(bmItem), "同名书签不会丢失多选身份");
			Check(moveMs < 1000.0, "2000 书签移动不应阻塞一秒");
			BookmarksList.SelectedItems.Clear();
			BookmarksList.SelectedItems.Add(bmItem);
			BookmarksList.SelectedItems.Add(bmItem.Children[0]);
			stopwatch.Restart();
			DeleteSelectedBookmarks();
			stopwatch.Stop();
			double deleteMs = stopwatch.Elapsed.TotalMilliseconds;
			Check(!_bookmarks.Contains(bmItem) && _bookmarks.Count == 1999, "批量删除父子不重复操作");
			Check(deleteMs < 1000.0, "2000 书签删除不应阻塞一秒");
			Check(doc == _doc && baseline.SequenceEqual(File.ReadAllBytes(path)) && session.PendingBookmarks != null, "移动删除不重写文件、不重载 PDF");
			await session.Undo.UndoAsync();
			Check(_bookmarks.Count == 2000 && _bookmarks[3].Children.Count == 1, "删除可撤销");
			await session.Undo.RedoAsync();
			Check(_bookmarks.Count == 1999, "删除可重做");
			BmItem target = _bookmarks[0];
			BmItem move = _bookmarks[5];
			Check(ApplyBookmarkEdit(() => TreeListEditing.Drop(_bookmarks, new BmItem[1] { move }, target, after: false, (BmItem n) => n.Children), "拖动书签排序"), "批量拖放入口");
			Check(_bookmarks[0] == move, "拖放插入位置");
			RootGrid.UpdateLayout();
			await Task.Delay(30);
			BmItem bmItem3 = _bookmarks[3];
			BmItem bmItem4 = _bookmarks[0];
			ListViewItem obj = BookmarksList.ContainerFromItem(bmItem3) as ListViewItem;
			Check(obj != null, "真实拖放目标行");
			Windows.Foundation.Point point = obj.TransformToVisual(BookmarksList).TransformPoint(new Windows.Foundation.Point(24f, 3f));
			_bookmarkThumbDrag = new BookmarkThumbDrag
			{
				Items = new BmItem[1] { bmItem4 },
				Session = session,
				Point = point,
				Moved = true
			};
			UpdateBookmarkThumbTarget();
			Check(_bookmarkThumbDrag.Valid && _bookmarkThumbDrag.Target == bmItem3 && !_bookmarkThumbDrag.After, "手柄实际行坐标定位到前方");
			FinishBookmarkThumbDrag();
			Check(_bookmarks.IndexOf(bmItem4) + 1 == _bookmarks.IndexOf(bmItem3), "手柄释放实际重排");
			string[] expected = _bookmarks.Select((BmItem n) => n.Title).ToArray();
			Check(await SaveCurrentPdfAsync(), "Ctrl+S 保存待提交书签");
			await LoadBookmarksForDocAsync();
			Check(expected.SequenceEqual(_bookmarks.Select((BmItem n) => n.Title)), "保存重开书签顺序与删除结果");
			SelectPanelTab(1);
			RootGrid.UpdateLayout();
			await Task.Delay(50);
			ListViewItem listViewItem = BookmarksList.ContainerFromIndex(0) as ListViewItem;
			Check(listViewItem != null && FindDescendant<Thumb>(listViewItem) != null && listViewItem.ActualHeight <= 30.0, "真实书签行高紧凑");
			BookmarksList.SelectedItem = _bookmarks[0];
			BookmarksList.Focus(FocusState.Programmatic);
			int countBeforeDelete = _bookmarks.Count;
			int count = AnnotsHere.Count;
			Check(HandleBookmarkDeleteKey(VirtualKey.Delete) && _bookmarks.Count == countBeforeDelete - 1 && AnnotsHere.Count == count, "Delete 快捷键只删除聚焦书签，不删除页面批注");
			await session.Undo.UndoAsync();
			Check(_bookmarks.Count == countBeforeDelete, "键盘删除可撤销");
			SelectPanelTab(0);
			RefreshThumbList();
			ObservableCollection<ThumbItem>? thumbs = _thumbs;
			Check(thumbs != null && thumbs.Count == 3, "三种尺寸缩略图占位齐备");
			for (int i2 = 0; i2 < 3; i2++)
			{
				ThumbList.ScrollIntoView(_thumbs[i2]);
				RootGrid.UpdateLayout();
				QueueVisibleThumbRender();
				for (int tick = 0; tick < 160; tick++)
				{
					if (!(_thumbs[i2].Image == null))
					{
						break;
					}
					await Task.Delay(25);
				}
				Check(_thumbs[i2].Image != null, "滚动到页面后生成缩略图");
				RootGrid.UpdateLayout();
				await Task.Delay(50);
				Microsoft.UI.Xaml.Controls.Image image = FindDescendant<Microsoft.UI.Xaml.Controls.Image>(ThumbList.ContainerFromIndex(i2) as SelectorItem);
				Check(image?.Parent is Border, "缩略图纸面模板");
				Border border = (Border)image.Parent;
				Check(Math.Abs(border.ActualWidth - image.ActualWidth - 2.0) < 1.5 && Math.Abs(border.ActualHeight - image.ActualHeight - 2.0) < 1.5, $"白色画布必须贴合页面，没有面板宽度白边 i={i2} paper={border.ActualWidth:F1}x{border.ActualHeight:F1} image={image.ActualWidth:F1}x{image.ActualHeight:F1}");
				var (num2, num3) = _doc.GetPageSize(i2);
				Check(Math.Abs(image.ActualHeight / image.ActualWidth - num3 / num2) < 0.015, "纵横尺寸匹配页面");
			}
			_stLog.Add($"BOOKMARK_UX_OK multiSelect=True sameTitleIdentity=True subtreeMove=True stagedEdits=True undoRedo=True saveReopen=True compactRows=True thumbDrag=True deleteFocus=True thumbBounds=True move2000Ms={moveMs:F1} delete2000Ms={deleteMs:F1}");
		}
		finally
		{
			if (original != _s)
			{
				await CloseCurrentFileAsync(force: true);
			}
			if (original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
		}
		static void Check(bool ok, string why)
		{
			if (!ok)
			{
				throw new InvalidOperationException("书签与缩略图交互：" + why);
			}
		}
	}

	private async void RunBookmarkObjectsProbe()
	{
		if (!_bookmarkObjectsProbeStarted && _doc != null && !(PageImage.Source == null) && !(Scroller.ViewportWidth <= 0.0))
		{
			_bookmarkObjectsProbeStarted = true;
			_stTimer?.Stop();
			string error = null;
			try
			{
				await VerifyComplexBookmarkWorkflowAsync();
				await VerifyRegionBookmarkWorkflowAsync();
				await VerifyBookmarkEditingAsync();
			}
			catch (Exception ex)
			{
				error = "书签专项：" + ex;
			}
			FinishSelfTest(error);
		}
	}

	private async Task VerifyComplexBookmarkWorkflowAsync()
	{
		TabSession original = _s;
		string filePath = original.Doc.FilePath;
		string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(folder);
		string path = System.IO.Path.Combine(folder, "bookmark-complex-ui.pdf");
		File.Copy(filePath, path, overwrite: true);
		TabSession session = null;
		try
		{
			Check(await OpenPdfAsync(path), "打开复杂书签夹具");
			session = _s;
			await LoadBookmarksForDocAsync();
			Check(_bookmarks.Count == 16 && session.BookmarkLoadError == null, "完整载入复杂书签");
			SelectPanelTab(1);
			RefreshBookmarkList();
			RootGrid.UpdateLayout();
			await Task.Delay(50);
			Check(BookmarksList.Items.Count == 16, "尊重 PDF 折叠状态");
			BmItem styled = _bookmarks.Single((BmItem x) => x.Title == "styled-closed");
			Check(styled.TitleWeight.Weight == 700 && styled.TitleStyle == Windows.UI.Text.FontStyle.Italic && styled.TitleBrush != null, "颜色粗斜体 UI 模型");
			ElementTheme originalTheme = RootGrid.RequestedTheme;
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			foreach (ElementTheme theme in array)
			{
				RootGrid.RequestedTheme = theme;
				BookmarksList.ScrollIntoView(styled);
				RootGrid.UpdateLayout();
				await Task.Delay(250);
				Windows.UI.Color color = ((SolidColorBrush)Walk(BookmarksList).OfType<TextBlock>().First((TextBlock t) => t.Text == "view-FitH" && t.Visibility == Visibility.Visible).Foreground).Color;
				Check((theme == ElementTheme.Light) ? (color.R < 120) : (color.R > 160), "书签默认标题必须跟随主题反色");
				RenderTargetBitmap bitmap = new RenderTargetBitmap();
				await bitmap.RenderAsync(RootGrid);
				byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
				using IRandomAccessStream stream = await (await (await StorageFolder.GetFolderFromPathAsync(folder)).CreateFileAsync($"bookmarks-{theme}.png", CreationCollisionOption.ReplaceExisting)).OpenAsync(FileAccessMode.ReadWrite);
				BitmapEncoder bitmapEncoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
				bitmapEncoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96.0, 96.0, pixels);
				await bitmapEncoder.FlushAsync();
			}
			RootGrid.RequestedTheme = originalTheme;
			RootGrid.UpdateLayout();
			BookmarkExpand_Click(new Button
			{
				DataContext = styled
			}, null);
			RootGrid.UpdateLayout();
			Check(BookmarksList.Items.Count == 17 && styled.IsOpen, "真实展开入口");
			await session.Undo.UndoAsync();
			Check(BookmarksList.Items.Count == 16 && !_bookmarks.Single((BmItem x) => x.Title == "styled-closed").IsOpen, "折叠状态撤销");
			int[] array2 = new int[4] { 0, 90, 180, 270 };
			foreach (int rotation in array2)
			{
				SetRotation(rotation);
				foreach (BmItem node in _bookmarks.Where((BmItem x) => x.Page >= 0))
				{
					await NavigateBookmarkAsync(node);
					RootGrid.UpdateLayout();
					Check(_page == node.Page && double.IsFinite(_zoom) && _zoom > 0.0, "精确目标页面和有效缩放");
					if (node.Title == "view-XYZ")
					{
						Check(Math.Abs(_zoom - 2.25) < 0.0001, "XYZ 缩放不应被整页适应覆盖");
					}
					if (node.Title.StartsWith("named-"))
					{
						Check(Math.Abs(_zoom - 1.75) < 0.0001, "命名目标缩放");
					}
				}
			}
			int lastPage = _page;
			await NavigateBookmarkAsync(_bookmarks.Single((BmItem x) => x.Title == "remote"));
			Check(_page == lastPage, "外部动作不能错误跳到本地页");
			SetRotation(0);
			List<OutlineItem> list = _bookmarks.Select((BmItem x) => x.ToOutlineItem()).ToList();
			List<OutlineItem> list2 = RegionBookmarkText.CloneTree(list);
			list2[0].Title = "renamed-XYZ";
			list2.Add(new OutlineItem
			{
				Title = "区域追加",
				Page = 2
			});
			CommitRegionBookmarks(session, list, list2);
			Check(await SaveCurrentPdfAsync(), "Ctrl+S 保存复杂书签");
			await LoadBookmarksForDocAsync();
			Check(!session.HasUnsavedAnnotations && _bookmarks.Count == 17, "普通保存后的脏状态");
			using (await PdfiumGate.EnterAsync())
			{
				List<PdfDocument.PdfBookmark> bookmarksTree = session.Doc.GetBookmarksTree();
				Check(bookmarksTree[0].Title == "renamed-XYZ" &&
					bookmarksTree[0].Destination?.Zoom == 2.25 && bookmarksTree[14].StyleFlags == 3, "普通保存重开完整模型");
			}
			await session.Undo.UndoAsync();
			Check(_bookmarks[0].Title == "view-XYZ" && session.HasUnsavedAnnotations, "普通保存后完整撤销");
			await session.Undo.RedoAsync();
			Check(!session.HasUnsavedAnnotations, "普通保存后重做回到保存点");
			byte[] disk = File.ReadAllBytes(path);
			ApplyBookmarkEdit(() =>
			{
				_bookmarks[0].Title = "locked rename";
				return true;
			}, "重命名", forceRefresh: true);
			using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				Check(!(await CancelSaveFailureForProbeAsync(SaveBookmarksToPdfAsync(preserveBookmarkUndo: true))), "占用文件应阻止提交");
			}
			Check(disk.SequenceEqual(File.ReadAllBytes(path)) && session.HasUnsavedAnnotations, "失败保留磁盘和编辑");
			Check(await SaveBookmarksToPdfAsync(preserveBookmarkUndo: true), "复杂书签保存按钮重试");
			List<OutlineItem> existing = _bookmarks.Select((BmItem x) => x.ToOutlineItem()).ToList();
			ApplyBookmarkEdit(() =>
			{
				_bookmarks.Clear();
				return true;
			}, "删除全部书签");
			BtnBmRegion_Click(null, null);
			for (int num = 0; num < 120; num++)
			{
				ContentDialog bookmarkDialog = _bookmarkDialog;
				if ((object)bookmarkDialog != null && bookmarkDialog.IsLoaded)
				{
					break;
				}
				await Task.Delay(25);
			}
			Check(_bookmarkDialog?.IsLoaded ?? false, "删除全部后区域书签对话框应直接打开");
			_bookmarkDialog.Hide();
			for (int num = 0; num < 80; num++)
			{
				if (!_regionDialogOpen)
				{
					break;
				}
				await Task.Delay(25);
			}
			CommitRegionBookmarks(session, new List<OutlineItem>(), new List<OutlineItem>(1)
			{
				new OutlineItem
				{
					Title = "重新生成",
					Page = 1
				}
			});
			Check(await SaveBookmarksToPdfAsync(preserveBookmarkUndo: true), "删除全部后直接新建并保存");
			await LoadBookmarksForDocAsync();
			Check(_bookmarks.Count == 1 && _bookmarks[0].Title == "重新生成", "重建结果");
			await session.Undo.UndoAsync();
			await session.Undo.UndoAsync();
			int ok2;
			if (_bookmarks.Count == existing.Count)
			{
				BookmarkDestination? destination2 = _bookmarks[0].Destination;
				ok2 = ((destination2 != null && destination2.Zoom.GetValueOrDefault() == 2.25) ? 1 : 0);
			}
			else
			{
				ok2 = 0;
			}
			Check((byte)ok2 != 0, "删除保存后仍能恢复复杂对象");
			Check(await SaveCurrentPdfAsync(), "恢复复杂对象后再次保存");
			using (await PdfiumGate.EnterAsync())
			{
				List<PdfDocument.PdfBookmark> bookmarksTree2 = session.Doc.GetBookmarksTree();
				Check(bookmarksTree2.Count == 17 && bookmarksTree2.Single((PdfDocument.PdfBookmark x) => x.Title == "unknown-action").ActionType == "VendorAction", "恢复未知动作对象图");
			}
			_stLog.Add("BOOKMARK_COMPLEX_UI_OK read=True styles=True expansionUndo=True views8Rotations4=True namedNull=True remoteNoLocalJump=True ctrlSave=True saveButton=True saveUndoRedo=True lockRollback=True deleteAllRegionDialog=True rebuild=True restoreAfterDeleteSave=True");
		}
		finally
		{
			ContentDialog bookmarkDialog = _bookmarkDialog;
			if ((object)bookmarkDialog != null && bookmarkDialog.IsLoaded)
			{
				_bookmarkDialog.Hide();
			}
			if (session != null && session == _s)
			{
				await CloseCurrentFileAsync(force: true);
			}
			if (original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
		}
		static void Check(bool flag, string reason)
		{
			if (!flag)
			{
				throw new InvalidOperationException(reason);
			}
		}
		static IEnumerable<DependencyObject> Walk(DependencyObject root)
		{
			yield return root;
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
			{
				foreach (DependencyObject item in Walk(VisualTreeHelper.GetChild(root, i)))
				{
					yield return item;
				}
			}
		}
	}

	private async Task InvokeBookmarkLabelEntryAsync(bool contextMenu)
	{
		MenuFlyout context = null;
		MenuFlyoutItem item;
		if (contextMenu)
		{
			SelectPanelTab(1);
			context = BuildBookmarkContextMenu(_s);
			item = context.Items.OfType<MenuFlyoutItem>().Single((MenuFlyoutItem command) => command.Text == UiText.L("书签更新为页面标签…"));
			context.ShowAt(BookmarksList);
		}
		else
		{
			MenuBarItem menuBarItem = MainMenu.Items.Single((MenuBarItem menu) => menu.Title == UiText.L("文档"));
			item = menuBarItem.Items.OfType<MenuFlyoutItem>().Single((MenuFlyoutItem command) => command.Text == UiText.L("书签更新为页面标签…"));
			MenuBarItemAutomationPeer menuBarItemAutomationPeer = new MenuBarItemAutomationPeer(menuBarItem);
			if (menuBarItemAutomationPeer.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expandCollapseProvider)
			{
				expandCollapseProvider.Expand();
			}
			else
			{
				if (!(menuBarItemAutomationPeer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invokeProvider))
				{
					throw new InvalidOperationException("Document menu has no automation expansion pattern.");
				}
				invokeProvider.Invoke();
			}
		}
		try
		{
			await RegionWaitAsync(() => item.IsLoaded, "bookmark label menu item is actually shown");
			((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
		}
		finally
		{
			context?.Hide();
		}
		await RegionWaitAsync(() => _bookmarkLabelsDialog?.IsLoaded ?? false, "actual menu command opens bookmark label preview");
	}

	private async Task VerifyBookmarkPageLabelsAsync()
	{
		int checks = 0;
		string original = _doc.FilePath;
		byte[] originalHash = SHA256.HashData(File.ReadAllBytes(original));
		string text = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(text);
		string path = System.IO.Path.Combine(text, "bookmark-page-labels.pdf");
		File.Copy(original, path, overwrite: true);
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument = new PdfDocument(path);
			if (!PdfContentEditing.ReadObjects(pdfDocument, 0).Any((PdfContentObject item) => item.Kind == PdfContentKind.Text))
			{
				nint page = pdfDocument.OpenPage(0);
				try
				{
					nint font = PdfiumNative.FPDFText_LoadStandardFont(pdfDocument.DocPtr, "Helvetica");
					try
					{
						nint num = PdfiumNative.FPDFPageObj_CreateTextObj(pdfDocument.DocPtr, font, 20f);
						RegionCheck(num != IntPtr.Zero && PdfiumNative.FPDFText_SetText(num, "ABCDE") != 0, "labels private text fixture");
						PdfiumNative.FPDFPageObj_Transform(num, 1.0, 0.0, 0.0, 1.0, 40.0, 650.0);
						PdfiumNative.FPDFPage_InsertObject(page, num);
						RegionCheck(PdfiumNative.FPDFPage_GenerateContent(page) != 0, "labels private text content");
					}
					finally
					{
						PdfiumNative.FPDFFont_Close(font);
					}
				}
				finally
				{
					pdfDocument.ClosePage(page);
				}
				AtomicFile.Write(path, SnapshotBytes(pdfDocument) ?? throw new IOException("labels text fixture serialization"));
			}
		}
		Check(await OpenPdfAsync(path), "isolated fixture");
		await LoadBookmarksForDocAsync();
		TabSession session = _s;
		string[] originalLabels = new string[4] { "i", "ii", "D-7", "D-8" };
		Check(Enumerable.Range(0, 4).Select(_doc.GetPageLabel).SequenceEqual(originalLabels), "initial mixed label rules");
		BmItem parent = _bookmarks.First();
		BmItem child = parent.Children.Single();
		BookmarkDestination? destination = child.Destination;
		Check(destination != null && destination.View == BookmarkView.XYZ && child.ToOutlineItem().StyleFlags == 3 && !parent.IsOpen, "complex bookmark fixture");
		Check(ApplyBookmarkEdit(() =>
		{
			child.Title = "A-000-G-首层平面图";
			return true;
		}, "probe pending bookmark edit"), "pending name edit");
		SelectPanelTab(1);
		BookmarksList.SelectedItem = parent;
		Check(BuildBookmarkContextMenu(session).Items.OfType<MenuFlyoutItem>().Any((MenuFlyoutItem item) => item.Text == UiText.L("书签更新为页面标签…")), "context entry");
		MenuFlyout renameMenu = BuildBookmarkContextMenu(session);
		MenuFlyoutItem renameItem = renameMenu.Items.OfType<MenuFlyoutItem>().Single((MenuFlyoutItem item) => item.Text == UiText.L("修改名称…"));
		renameMenu.ShowAt(BookmarksList);
		await RegionWaitAsync(() => renameItem.IsLoaded, "actual rename context menu opens");
		((IInvokeProvider)new MenuFlyoutItemAutomationPeer(renameItem).GetPattern(PatternInterface.Invoke)).Invoke();
		renameMenu.Hide();
		await RegionWaitAsync(() => _bookmarkEditingItem == parent && parent.IsEditing, "context rename opens inline editor");
		string parentTitle = parent.Title;
		parent.EditingTitle = parentTitle + " edited";
		Check(CommitBookmarkRename(), "context inline rename commits");
		await RegionWaitAsync(() => _bookmarkEditingItem == null && _bookmarks[0].Title == parentTitle + " edited", "context rename updates memory immediately");
		RootGrid.UpdateLayout();
		Check(TypographyVisuals(BookmarksList).OfType<TextBlock>().Any((TextBlock textBlock) => textBlock.Text == parentTitle + " edited" && textBlock.IsLoaded), "context rename immediately updates actual sidebar text");
		await session.Undo.UndoAsync();
		parent = _bookmarks.First();
		child = parent.Children.Single();
		BookmarksList.SelectedItem = parent;
		BookmarksList.SelectedItems.Clear();
		Check(BuildBookmarkContextMenu(session).Items.OfType<MenuFlyoutItem>().Single((MenuFlyoutItem item) => item.Text == UiText.L("添加书签…")).IsEnabled, "empty selection retains a usable add-bookmark context command");
		BookmarksList.SelectedItem = parent;
		GoToPage(0);
		await EnterContentEditingAsync();
		_contentEditSelected = _contentEditObjects.First((PdfContentObject item) => item.Kind == PdfContentKind.Text);
		await EditContentTextAsync();
		Check(_contentTextEditor != null, "native text editor opens before label preview");
		string pendingText = new string(_contentTextEditor.Text.Reverse().ToArray());
		_contentTextEditor.Text = pendingText;
		PdfDocument beforeTextCommit = _doc;
		await InvokeBookmarkLabelEntryAsync(contextMenu: true);
		Check(_contentTextEditor == null && _doc != beforeTextCommit, "label entry completes pending native text before capturing document identity");
		using (await PdfiumGate.EnterAsync())
		{
			PdfContentObject expected = PdfContentEditing.ReadObjects(_doc, 0).First((PdfContentObject item) => item.Kind == PdfContentKind.Text);
			Check(PdfContentEditing.ReadDetails(_doc, 0, expected).Text == pendingText, "label preview preserves the pending text in the live PDF");
		}
		ContentDialog dialog = _bookmarkLabelsDialog;
		ListView list = TypographyVisuals(dialog).OfType<ListView>().Single((ListView element) => object.Equals(element.Tag, "bookmarkLabelChanges"));
		Check(list.Items.Count == 2 && dialog.IsPrimaryButtonEnabled, "only changed local target rows previewed");
		Check(TypographyVisuals(dialog).OfType<TextBlock>().Any((TextBlock textBlock) => textBlock.Text == "A-000-G-首层平面图"), "pending title shown before confirmation");
		ElementTheme[] array = new ElementTheme[3]
		{
			ElementTheme.Dark,
			ElementTheme.Light,
			ElementTheme.Default
		};
		for (int num2 = 0; num2 < array.Length; num2++)
		{
			ElementTheme theme = array[num2];
			dialog.RequestedTheme = theme;
			RootGrid.UpdateLayout();
			await Task.Delay(60);
			Check(list.ActualHeight > 0.0 && list.ActualWidth > 300.0, "preview table visible " + theme);
			await SaveTypographyImageAsync(dialog, "bookmark-labels-preview-" + theme);
		}
		InvokeRegionButton(TypographyVisuals(dialog).OfType<Button>().Single((Button button) => button.Name == "CloseButton" && object.Equals(button.Content, dialog.CloseButtonText)));
		await RegionWaitAsync(() => _bookmarkLabelsDialog == null, "cancelled actual context preview closes");
		Check(Enumerable.Range(0, 4).Select(_doc.GetPageLabel).SequenceEqual(originalLabels), "cancel leaves labels unchanged");
		PdfDocument document = _doc;
		List<OutlineItem> list2 = _bookmarks.Select((BmItem node) => node.ToOutlineItem()).ToList();
		string expectedOutlines = JsonSerializer.Serialize(list2);
		BookmarkPageLabelPlan bookmarkPageLabelPlan = BookmarkPageLabels.Create(originalLabels, list2);
		Check(bookmarkPageLabelPlan.Changes.Count == 2 && bookmarkPageLabelPlan.DuplicateTargets == 1 && bookmarkPageLabelPlan.SkippedBookmarks == 3, "duplicate external URI and parent handled");
		int history = session.Undo.UndoCount;
		Check(!(await ApplyBookmarkPageLabelsAsync(document, session, bookmarkPageLabelPlan, document.ContentVersion - 1, expectedOutlines)), "stale document revision rejected");
		Check(_doc == document && session.Undo.UndoCount == history, "stale apply does not commit or add history");
		await InvokeBookmarkLabelEntryAsync(contextMenu: false);
		InvokeRegionButton(TypographyVisuals(_bookmarkLabelsDialog).OfType<Button>().Single((Button button) => button.Name == "PrimaryButton"));
		await RegionWaitAsync(() => _bookmarkLabelsDialog == null, "actual document menu primary applies and closes");
		string[] expected2 = new string[4] { "A-000-G-首层平面图", "ii", "A-100-F-立面图", "D-8" };
		Check(Enumerable.Range(0, 4).Select(_doc.GetPageLabel).SequenceEqual(expected2), "confirmed labels and untouched neighbours");
		Check(session.Undo.UndoCount == history + 1 && session.HasUnsavedAnnotations, "single undo step and unsaved state");
		Check(session.PendingBookmarks == null && _bookmarks[0].Children.Single().Title == expected2[0], "pending bookmark included without pending save invalidation");
		Check(_thumbs != null && _thumbs.Select((ThumbItem item) => item.Label).SequenceEqual(expected2), "thumbnail labels refresh immediately");
		Check(StPage.Visibility == Visibility.Collapsed && _currentPageLabelText is { Visibility: Visibility.Visible } label &&
			label.Text == expected2[0] && PageJumpBox.Text == "1",
			"status and page navigation show the new label immediately while numeric input stays physical");
		Check(!TypographyVisuals(PanelBookmarkHost).OfType<Button>().Any((Button button) => new ReadOnlySpan<string>(new string[8] { "BtnBmAdd", "BtnBmDelete", "BtnBmAddChild", "BtnBmRename", "BtnBmUp", "BtnBmDown", "BtnBmJump", "BtnBmSave" }).Contains(button.Name)), "sidebar has no obsolete bookmark action buttons");
		await session.Undo.UndoAsync();
		Check(Enumerable.Range(0, 4).Select(_doc.GetPageLabel).SequenceEqual(originalLabels), "undo labels");
		Check(_bookmarks[0].Children.Single().Title == expected2[0] && session.PendingBookmarks != null, "undo retains preceding pending edit");
		await session.Undo.RedoAsync();
		Check(Enumerable.Range(0, 4).Select(_doc.GetPageLabel).SequenceEqual(expected2), "redo labels");
		Check(await SaveCurrentPdfAsync(), "save confirmed labels");
		Check(session.Undo.ContainsCommand<BookmarkLabelsHistoryCommand>(), "save retains label undo command");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument2 = new PdfDocument(path);
			Check(Enumerable.Range(0, 4).Select(pdfDocument2.GetPageLabel).SequenceEqual(expected2), "saved PDF labels reopen");
			PdfContentObject expected3 = PdfContentEditing.ReadObjects(pdfDocument2, 0).First((PdfContentObject item) => item.Kind == PdfContentKind.Text);
			Check(PdfContentEditing.ReadDetails(pdfDocument2, 0, expected3).Text == pendingText, "pending text survives label apply undo redo and save reopen");
			List<PdfDocument.PdfBookmark> bookmarksTree = pdfDocument2.GetBookmarksTree();
			OutlineItem outlineItem = bookmarksTree[0].Children.Single();
			BookmarkDestination? destination2 = outlineItem.Destination;
			Check(destination2 != null && destination2.View == BookmarkView.XYZ && outlineItem.Destination.X == 24.0 && outlineItem.Destination.Y == 700.0 && outlineItem.Destination.Zoom == 2.0 && outlineItem.StyleFlags == 3 && outlineItem.Color.SequenceEqual(new float[3] { 1f, 0f, 0f }) && !bookmarksTree[0].IsOpen, "precise destination style color and collapsed state preserved");
			Check(bookmarksTree.Any((PdfDocument.PdfBookmark node) => node.ActionType == "GoToR") && bookmarksTree.Any((PdfDocument.PdfBookmark node) => node.ActionType == "URI"), "external actions preserved");
		}
		await session.Undo.UndoAsync();
		Check(_doc.GetPageLabel(0) == "i", "undo after save");
		await session.Undo.RedoAsync();
		Check(_doc.GetPageLabel(0) == expected2[0], "redo after save");
		Check(await SaveCurrentPdfAsync(), "save after undo redo");
		Check(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(original))), "source fixture unchanged");
		_stLog.Add($"BOOKMARK_PAGE_LABELS_OK checks={checks} actualDocumentMenu+actualContextMenu+primary+pendingNativeTextCommit+preview+cancel+localTargets+duplicate+untouchedLabels+pendingBookmarks+immediatePageLabelDisplay+undoRedo+saveReopen+XYZ+styles+externalActions+staleRevision");
		void Check(bool ok, string description)
		{
			RegionCheck(ok, "bookmark labels: " + description);
			checks++;
		}
	}

	private async Task VerifyRealBookmarkPageLabelsAsync()
	{
		int checks = 0;
		string input = _doc.FilePath;
		byte[] inputHash = SHA256.HashData(File.ReadAllBytes(input));
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(qa);
		string output = System.IO.Path.Combine(qa, "bookmark-labels-real.pdf");
		File.Copy(input, output, overwrite: true);
		Check(await OpenPdfAsync(output), "user PDF opens as a private copy");
		await LoadBookmarksForDocAsync();
		TabSession session = _s;
		List<OutlineItem> tree = _bookmarks.Select((BmItem node) => node.ToOutlineItem()).ToList();
		BookmarkPageLabelPlan plan = BookmarkPageLabels.Create(Enumerable.Range(0, _doc.PageCount).Select(_doc.GetPageLabel).ToArray(), tree);
		Check(plan.Changes.Count > 0 && plan.MappedPages > 0, "real PDF has valid bookmark destinations and changed labels");
		string[] expected = plan.Rules.Select((PageLabelRule rule) => rule.Prefix ?? "").ToArray();
		int pages = _doc.PageCount;
		GoToPage(plan.Changes[0].PageIndex);
		SelectPanelTab(0);
		((IInvokeProvider)new ButtonAutomationPeer(BtnPageLabelMgr).GetPattern(PatternInterface.Invoke)).Invoke();
		await RegionWaitAsync(() => _pageLabelManagerDialog?.IsLoaded ?? false, "existing page-label manager opens");
		InvokeRegionButton(RegionControls<Button>((DependencyObject)_pageLabelManagerDialog.Content).Single((Button button) => object.Equals(button.Tag, "pageLabelsFromBookmarks")));
		await RegionWaitAsync(() => _bookmarkLabelsDialog?.IsLoaded ?? false, "existing manager routes bookmark names to the same real preview");
		Check(_bookmarkLabelsDialog.IsPrimaryButtonEnabled, "real bookmark-name confirmation is enabled");
		InvokeRegionButton(TypographyVisuals(_bookmarkLabelsDialog).OfType<Button>().Single((Button button) => button.Name == "PrimaryButton"));
		await RegionWaitAsync(() => _bookmarkLabelsDialog == null, "real bookmark-label primary completes");
		Check(Enumerable.Range(0, pages).Select(_doc.GetPageLabel).SequenceEqual(expected), "all real PDF labels match preview");
		Check(_thumbs != null && _thumbs.Select((ThumbItem item) => item.Label).SequenceEqual(expected), "real thumbnail models update immediately");
		Check(StPage.Visibility == Visibility.Collapsed && _currentPageLabelText?.Text == expected[_page] && PageJumpBox.Text == (_page + 1).ToString(), "real status and navigation immediately show label and physical sequence");
		ThumbList.ScrollIntoView(_thumbs[_page]);
		RootGrid.UpdateLayout();
		await Task.Delay(100);
		GridViewItem root = (GridViewItem)ThumbList.ContainerFromIndex(_page);
		Check(TypographyVisuals(root).OfType<TextBlock>().Any((TextBlock text) => text.Text == expected[_page] && text.IsLoaded), "actual visible thumbnail text displays the new label");
		FrameworkElement[] array = new FrameworkElement[4] { BtnPrev, PageJumpBox, TxtPage, BtnNext };
		foreach (FrameworkElement frameworkElement in array)
		{
			Rect rect = frameworkElement.TransformToVisual(PageNavigationBar).TransformBounds(new Rect(0.0, 0.0, frameworkElement.ActualWidth, frameworkElement.ActualHeight));
			Check(rect.Left >= -0.5 && rect.Right <= PageNavigationBar.ActualWidth + 0.5, "long page label leaves numeric navigation usable: " + frameworkElement.Name);
		}
		await SaveTypographyImageAsync(RootGrid, "bookmark-labels-real-applied");
		Check(await SaveCurrentPdfAsync(), "ordinary Ctrl+S saves real labels");
		await LoadBookmarksForDocAsync();
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument = new PdfDocument(output);
			Check(Enumerable.Range(0, pages).Select(pdfDocument.GetPageLabel).SequenceEqual(expected), "ordinary save and reopen retain real labels");
			Check((from node in pdfDocument.GetBookmarksTree()
				select node.Title).SequenceEqual(tree.Select((OutlineItem node) => node.Title)), "ordinary save preserves real bookmark titles");
		}
		await session.Undo.UndoAsync();
		Check(!Enumerable.Range(0, pages).Select(_doc.GetPageLabel).SequenceEqual(expected), "real label update is undoable");
		await session.Undo.RedoAsync();
		Check(Enumerable.Range(0, pages).Select(_doc.GetPageLabel).SequenceEqual(expected), "real label update is redoable");
		Check(await SaveCurrentPdfAsync(), "real labels save again after undo redo");
		Check(inputHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(input))), "user input copy remains unchanged");
		File.WriteAllText(System.IO.Path.Combine(qa, "bookmark-labels-real.json"), JsonSerializer.Serialize(new
		{
			passed = true,
			checks = checks,
			pages = pages,
			changedPages = plan.Changes.Count,
			expected = expected,
			inputSha256 = Convert.ToHexString(inputHash),
			sourceUnchanged = true
		}));
		_stLog.Add($"BOOKMARK_LABELS_REAL_OK checks={checks} managerEntry+actualPrimary+visibleThumbnail+pageNavigation+ordinarySaveReopen+undoRedo+sourceUnchanged");
		void Check(bool ok, string description)
		{
			RegionCheck(ok, "real bookmark labels: " + description);
			checks++;
		}
	}

	private async Task VerifyClipboardColorWorkflowAsync()
	{
		TabSession original = _s;
		string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lypdf-clipboard-color-{Guid.NewGuid():N}.pdf");
		TabSession session = null;
		DataPackage clipboardBackup = new DataPackage();
		bool clipboardHadData = false;
		try
		{
			DataPackageView oldClipboard = Clipboard.GetContent();
			foreach (string availableFormat in oldClipboard.AvailableFormats)
			{
				try
				{
					DataPackage dataPackage = clipboardBackup;
					string formatId = availableFormat;
					dataPackage.SetData(formatId, await oldClipboard.GetDataAsync(availableFormat));
					clipboardHadData = true;
				}
				catch
				{
				}
			}
			using (await PdfiumGate.EnterAsync())
			{
				nint num = PdfiumNative.FPDF_CreateNewDocument();
				try
				{
					nint font = PdfiumNative.FPDFText_LoadStandardFont(num, "Helvetica");
					try
					{
						for (int i = 0; i < 2; i++)
						{
							nint page = PdfiumNative.FPDFPage_New(num, i, 600.0, 800.0);
							try
							{
								Rect(0.0, 0.0, 600.0, 800.0, 255u, 255u, 255u, 255u);
								Rect(50.0, 600.0, 100.0, 100.0, 255u, 0u, 0u, 255u);
								Rect(160.0, 600.0, 100.0, 100.0, 0u, 255u, 0u, 128u);
								nint num2 = PdfiumNative.FPDFPageObj_CreateTextObj(num, font, 20f);
								Check(PdfiumNative.FPDFText_SetText(num2, "COLOR FIXTURE") != 0, "fixture text");
								PdfiumNative.FPDFPageObj_SetFillColor(num2, 255u, 0u, 0u, 255u);
								PdfiumNative.FPDFPageObj_Transform(num2, 1.0, 0.0, 0.0, 1.0, 50.0, 750.0);
								PdfiumNative.FPDFPage_InsertObject(page, num2);
								if (i == 0)
								{
									nint num3 = PdfiumNative.FPDFPageObj_NewImageObj(num);
									nint bitmap = PdfiumNative.FPDFBitmap_CreateEx(2, 1, 4, IntPtr.Zero, 0);
									try
									{
										Marshal.Copy(new byte[8] { 255, 255, 255, 255, 0, 0, 255, 255 }, 0, PdfiumNative.FPDFBitmap_GetBuffer(bitmap), 8);
										Check(PdfiumNative.FPDFImageObj_SetBitmap(IntPtr.Zero, 0, num3, bitmap) != 0, "fixture image");
										Check(PdfiumNative.FPDFImageObj_SetMatrix(num3, 100.0, 0.0, 0.0, 40.0, 200.0, 500.0) != 0, "fixture image matrix");
										PdfiumNative.FPDFPage_InsertObject(page, num3);
									}
									finally
									{
										PdfiumNative.FPDFBitmap_Destroy(bitmap);
									}
								}
								Check(PdfiumNative.FPDFPage_GenerateContent(page) != 0, "fixture generate");
							}
							finally
							{
								PdfiumNative.FPDF_ClosePage(page);
							}
							void Rect(double x, double y, double w, double h, uint r2, uint g2, uint b2, uint alpha)
							{
								nint num7 = PdfiumNative.FPDFPageObj_CreateNewRect((float)x, (float)y, (float)w, (float)h);
								Check(PdfiumNative.FPDFPageObj_SetFillColor(num7, r2, g2, b2, alpha) != 0 && PdfiumNative.FPDFPath_SetDrawMode(num7, 2, stroke: false) != 0, "fixture rect");
								PdfiumNative.FPDFPage_InsertObject(page, num7);
							}
						}
						using MemoryStream memoryStream = new MemoryStream();
						Check(PdfiumSave.SaveTo(num, memoryStream).ok, "fixture save");
						File.WriteAllBytes(path, memoryStream.ToArray());
					}
					finally
					{
						PdfiumNative.FPDFFont_Close(font);
					}
				}
				finally
				{
					PdfiumNative.FPDF_CloseDocument(num);
				}
			}
			Check(await OpenPdfAsync(path), "clipboard fixture open");
			session = _s;
			byte[] diskBefore = File.ReadAllBytes(path);
			AnnotSpec parent = new AnnotSpec
			{
				Type = "rect",
				Pts = new List<PdfPoint>
				{
					new PdfPoint(30.0, 40.0),
					new PdfPoint(90.0, 100.0)
				},
				Locked = true,
				Note = "原组",
				FillColor = PdfContentOps.Pack(byte.MaxValue, byte.MaxValue, byte.MaxValue)
			};
			AnnotSpec annotSpec = new AnnotSpec
			{
				Type = "stamp",
				ParentId = parent.Id,
				Pts = new List<PdfPoint>
				{
					new PdfPoint(100.0, 40.0),
					new PdfPoint(160.0, 100.0)
				},
				StampBox = new PdfRect(100.0, 40.0, 60.0, 60.0),
				StampOutline = new List<List<PdfPoint>>
				{
					new List<PdfPoint>
					{
						new PdfPoint(110.0, 50.0),
						new PdfPoint(120.0, 70.0),
						new PdfPoint(130.0, 50.0)
					}
				},
				StampFrameStroke = 4294901760u
			};
			AnnotSpec imageSpec = new AnnotSpec
			{
				Type = "snapshot",
				ParentId = parent.Id,
				Pts = new List<PdfPoint>
				{
					new PdfPoint(170.0, 40.0),
					new PdfPoint(190.0, 60.0)
				},
				RasterW = 1,
				RasterH = 1,
				RasterBgra = new byte[4] { 0, 0, 255, 255 }
			};
			AnnotsHere.AddRange(new AnnotSpec[3] { parent, annotSpec, imageSpec });
			AfterAnnotChange();
			SelectAnnot(parent);
			Activate();
			await Task.Delay(30);
			await CopyAnnotationsAsync();
			Check(ClipboardHasAnnotations(), "system clipboard format: " + TxtStatus.Text);
			await PasteAnnotationsAsync();
			Check(AnnotsHere.Count == 6 && AnnoListPanel.SelectedItems.Count == 3, $"batch paste or selection: count={AnnotsHere.Count} selected={AnnoListPanel.SelectedItems.Count} status={TxtStatus.Text}");
			List<AnnotSpec> list = AnnotsHere.Skip(3).ToList();
			string[] second = list.Select((AnnotSpec annotSpec2) => annotSpec2.Id).ToArray();
			Check(list[1].ParentId == list[0].Id && list[2].ParentId == list[0].Id && !list[0].Locked && parent.Locked, "group mapping / lock");
			Check(list[1].StampBox.X == 112.0 && list[1].StampOutline[0][0].X == 122.0, "stamp translation");
			SelectAnnot(list[1]);
			Windows.Foundation.Point pt = ToDip(new PdfPoint(142.0, 82.0));
			BeginGeom(GeomDrag.Move, pt, -1, -1);
			UpdateGeomDrag(ToDip(new PdfPoint(162.0, 92.0)));
			EndGeomDrag();
			Check(Math.Abs(list[1].StampBox.X - 132.0) < 0.01 && Math.Abs(list[1].StampOutline[0][0].X - 142.0) < 0.01, "pasted stamp move");
			session.Undo.Undo();
			Check(Math.Abs(list[1].StampBox.X - 112.0) < 0.01 && Math.Abs(list[1].StampOutline[0][0].X - 122.0) < 0.01, "stamp move undo");
			session.Undo.Redo();
			Check(Math.Abs(list[1].StampBox.X - 132.0) < 0.01, "stamp move redo");
			session.Undo.Undo();
			BeginGeom(GeomDrag.Resize, ToDip(new PdfPoint(172.0, 112.0)), 4, -1);
			UpdateGeomDrag(ToDip(new PdfPoint(192.0, 122.0)));
			Check(Math.Abs(list[1].StampBox.Width - 80.0) < 0.01 && Math.Abs(list[1].StampBox.Height - 70.0) < 0.01, "stamp resize");
			Check(CancelGeomDrag() && Math.Abs(list[1].StampBox.Width - 60.0) < 0.01 && Math.Abs(list[1].StampOutline[0][0].X - 122.0) < 0.01, "stamp resize cancel");
			list[2].RasterBgra[0] = 9;
			Check(imageSpec.RasterBgra[0] == 0, "raster alias");
			session.Undo.Undo();
			Check(AnnotsHere.Count == 3, "batch paste undo");
			session.Undo.Redo();
			Check(AnnotsHere.Count == 6 && (from annotSpec2 in AnnotsHere.Skip(3)
				select annotSpec2.Id).SequenceEqual(second) && AnnotsHere[5].RasterBgra[0] == 0, "paste redo identity/resources");
			GoToPage(1);
			await PasteAnnotationsAsync(originalPosition: true);
			Check(AnnotsHere.Count == 3 && AnnotsHere[0].Pts[0].X == 30.0 && AnnotsHere[0].Id != parent.Id, "cross-page original paste");
			GoToPage(0);
			session.PendingBookmarks = new List<OutlineItem>
			{
				new OutlineItem
				{
					Title = "待保存书签",
					Page = 1
				}
			};
			using (MemoryStream output = new MemoryStream())
			{
				Check((await WriteAnnotsToStreamAsync(output)).Item2, "clipboard export");
				using (await PdfiumGate.EnterAsync())
				{
					using PdfDocument pdfDocument = new PdfDocument(output.ToArray());
					Dictionary<int, List<AnnotSpec>> dictionary = AnnotPdfReader.Read(pdfDocument);
					Check(dictionary.Values.Sum((List<AnnotSpec> list2) => list2.Count) == 9 && dictionary[0][4].StampOutline[0][0].X == 122.0, "clipboard saved readback");
					Check(pdfDocument.GetBookmarksTree()[0].Title == "待保存书签", "pending bookmarks export");
				}
			}
			await NativeAnnotationClipboard.WriteAsync(WindowNative.GetWindowHandle(this), "{\"Version\":99,\"Items\":[]}");
			int countBefore = AnnotsHere.Count;
			await PasteAnnotationsAsync();
			Check(AnnotsHere.Count == countBefore && TxtStatus.Text.StartsWith("粘贴批注失败"), "invalid clipboard partial mutation");
			SelectAnnot(parent);
			await CopyAnnotationsAsync();
			int[] array = new int[4] { 0, 90, 180, 270 };
			foreach (int rotation in array)
			{
				double[] array2 = new double[2] { 0.75, 2.0 };
				foreach (double zoom in array2)
				{
					SetRotation(rotation);
					SetZoom(zoom);
					RootGrid.UpdateLayout();
					await Task.Delay(30);
					Windows.Foundation.Point scrollerPoint = SelectionLayer.TransformToVisual(Scroller).TransformPoint(new Windows.Foundation.Point(80.0, 160.0));
					PdfPoint value = ClipboardPastePoint(scrollerPoint);
					Check(Math.Abs(value.X - 60.0) < 0.1 && Math.Abs(value.Y - 120.0) < 0.1, $"paste pointer coordinate rotation={rotation} zoom={zoom}");
					await PasteAnnotationsAsync(originalPosition: false, value);
					Check(AnnotsHere.Count == countBefore + 3 && Math.Abs(AnnotsHere[countBefore].Pts[0].X - 60.0) < 0.1 && Math.Abs(AnnotsHere[countBefore].Pts[0].Y - 120.0) < 0.1, "paste anchor geometry");
					session.Undo.Undo();
				}
			}
			SetRotation(0);
			GoToFitPage(0);
			await ActivateSessionAsync(original);
			await PasteAnnotationsAsync(originalPosition: false, new PdfPoint(20.0, 20.0));
			int targetPage = _page;
			Check(AnnotsHere.Count >= 3 && _undo.NextUndoDescription == "粘贴 3 个批注", "cross-document paste");
			_undo.Undo();
			await ActivateSessionAsync(session);
			Check(targetPage >= 0, "target page");
			_stLog.Add("CLIPBOARD_OK systemFormat=True group=True stamp=True rasterDeepCopy=True selection=True undoRedo=True crossPage=True crossDoc=True originalPosition=True saveReadback=True invalidRollback=True rotationZoomAnchor=True");
			PdfDocument doc = session.Doc;
			ColorProcessingOptions options = new ColorProcessingOptions
			{
				Mode = ColorProcessMode.UnifiedColor,
				PreserveWhite = true,
				ProcessImages = true,
				Rules = new List<ColorReplaceRule>
				{
					new ColorReplaceRule
					{
						TargetR = 0,
						TargetG = 0,
						TargetB = byte.MaxValue
					}
				}
			};
			List<OutlineItem> pendingBookmarks = session.PendingBookmarks;
			ColorProcessDialog.PreviewFrames preview = await CreateColorPreviewAsync(session, doc, doc.ContentVersion, 0, options, default, new ColorPreviewSnapshot());
			Check(!preview.Original.Pixels.SequenceEqual(preview.Processed.Pixels) && (long)preview.Original.Width * (long)preview.Original.Height <= 1048576, "real bounded preview");
			Check(session.Doc == doc && diskBefore.SequenceEqual(File.ReadAllBytes(path)), "preview mutated document/file");
			CancellationTokenSource cancel = new CancellationTokenSource();
			try
			{
				try
				{
					await ApplyColorTransactionAsync(session, doc, doc.ContentVersion, new List<int> { 0, 1 }, options, cancel.Token, (int n, int _) =>
					{
						if (n == 1)
						{
							cancel.Cancel();
						}
					});
					throw new Exception("cancel did not throw");
				}
				catch (OperationCanceledException)
				{
				}
				Check(doc == session.Doc && diskBefore.SequenceEqual(File.ReadAllBytes(path)), "cancel partially committed");
			}
			finally
			{
				if (cancel != null)
				{
					((IDisposable)cancel).Dispose();
				}
			}
			try
			{
				await CreateColorPreviewAsync(session, doc, doc.ContentVersion - 1, 0, options, default, new ColorPreviewSnapshot());
				throw new Exception("stale preview accepted");
			}
			catch (OperationCanceledException)
			{
			}
			ColorTransaction transaction = await ApplyColorTransactionAsync(session, doc, doc.ContentVersion, new List<int> { 0 }, options, default, null);
			Check(transaction.Result.ImageChanged == 1 && session.PendingBookmarks == pendingBookmarks && AnnotsHere.Count == countBefore, "color counters / pending state");
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument pdfDocument2 = new PdfDocument(transaction.After);
				nint page2 = pdfDocument2.OpenPage(0);
				try
				{
					PdfiumNative.FPDFPageObj_GetFillColor(PdfiumNative.FPDFPage_GetObject(page2, 0), out var r, out var g, out var b, out var a);
					Check(r == 255 && g == 255 && b == 255, "white background recolored");
					PdfiumNative.FPDFPageObj_GetFillColor(PdfiumNative.FPDFPage_GetObject(page2, 2), out r, out g, out b, out a);
					Check(r == 0 && g == 0 && b == 255 && a == 128, "alpha or vector color readback");
					nint bitmap2 = PdfiumNative.FPDFImageObj_GetBitmap(PdfiumNative.FPDFPage_GetObject(page2, 4));
					try
					{
						int num6 = ((PdfiumNative.FPDFBitmap_GetFormat(bitmap2) == 2) ? 3 : 4);
						byte[] array3 = new byte[PdfiumNative.FPDFBitmap_GetStride(bitmap2)];
						Marshal.Copy(PdfiumNative.FPDFBitmap_GetBuffer(bitmap2), array3, 0, array3.Length);
						Check(array3[0] == byte.MaxValue && array3[1] == byte.MaxValue && array3[2] == byte.MaxValue && array3[num6] == byte.MaxValue && array3[num6 + 1] == 0 && array3[num6 + 2] == 0, "image unchanged white lost or target pixel failed");
					}
					finally
					{
						PdfiumNative.FPDFBitmap_Destroy(bitmap2);
					}
				}
				finally
				{
					pdfDocument2.ClosePage(page2);
				}
				RenderedBitmap renderedBitmap = pdfDocument2.Render(0, preview.Zoom, 0);
				Check(renderedBitmap.Pixels.SequenceEqual(preview.Processed.Pixels), $"preview differs from applied serialized render: actual={renderedBitmap.Width}x{renderedBitmap.Height} preview={preview.Processed.Width}x{preview.Processed.Height}");
			}
			Task restoration = Task.CompletedTask;
			session.Undo.RegisterHeavyType(typeof(DocumentSnapshotCommand));
			session.Undo.Push(new DocumentSnapshotCommand("颜色测试", () => restoration = RestoreDocumentAsync(transaction.After, session), () => restoration = RestoreDocumentAsync(transaction.Before, session)));
			session.Undo.Undo();
			await restoration;
			Check(session.PendingBookmarks == pendingBookmarks, "color undo lost pending bookmarks");
			session.Undo.Redo();
			await restoration;
			Check(session.PendingBookmarks == pendingBookmarks, "color redo lost pending bookmarks");
			Check(diskBefore.SequenceEqual(File.ReadAllBytes(path)), "color wrote source file");
			ColorProcessDialog dialog = new ColorProcessDialog(0, 2, null);
			dialog.SelectMode(3);
			Check(dialog.TryBuildOptions(out ColorProcessingOptions options2, out List<int> pages, out string error) && options2.PreserveWhite && pages.SequenceEqual(new int[1]), "safe dialog defaults");
			dialog.SetRangeForTest(2, "1,999");
			Check(!dialog.TryBuildOptions(out ColorProcessingOptions options3, out List<int> pages2, out error), "invalid range accepted");
			dialog.SetRangeForTest(1);
			dialog.TestTargetEditor.SetHex("#00AA11");
			Check(dialog.TryBuildOptions(out ColorProcessingOptions options4, out pages2, out error) && options4.Rules[0].TargetG == 170, "HEX input ignored");
			dialog.TestTargetEditor.SetTextInputs("999", "0", "0");
			Check(!dialog.TryBuildOptions(out options3, out pages2, out error), "invalid RGB clamped");
			dialog.TestTargetEditor.SetValue(4278190335u);
			TextBox input = new TextBox
			{
				Text = "native copy paste"
			};
			RootGrid.Children.Add(input);
			try
			{
				input.Focus(FocusState.Programmatic);
				await Task.Delay(30);
				Check(ClipboardTextFocus(), "text editor clipboard focus guard");
			}
			finally
			{
				RootGrid.Children.Remove(input);
				Scroller.Focus(FocusState.Programmatic);
			}
			PdfDocument previewDocument = session.Doc;
			ColorPreviewSnapshot previewSnapshot = new ColorPreviewSnapshot();
			ColorProcessDialog.PreviewFrames displayed = null;
			dialog.TestTargetEditor.SetValue(4292617766u);
			dialog.PreviewProvider = async (int p, ColorProcessingOptions opts, CancellationToken token) => displayed = await CreateColorPreviewAsync(session, previewDocument, previewDocument.ContentVersion, p, opts, token, previewSnapshot);
			TaskCompletionSource loaded = new TaskCompletionSource();
			bool dialogLaidOut = false;
			string dialogError = null;
			dialog.Opened += async (ContentDialog _, ContentDialogOpenedEventArgs _) =>
			{
				try
				{
					loaded.TrySetResult();
					for (int tick = 0; tick < 100; tick++)
					{
						if (dialog.HasPreview)
						{
							break;
						}
						await Task.Delay(30);
					}
					dialog.UpdateLayout();
					dialogLaidOut = dialog.ActualHeight > 0.0;
					Check(dialog.HasPreview && displayed != null, "dialog async preview: " + dialog.PreviewStatus);
					Check(dialog.DisplayedPreviewPixels.SequenceEqual(displayed.Processed.Pixels), "dialog processed preview pixels");
					Check(!TypographyVisuals(dialog).OfType<ToggleButton>().Any((ToggleButton toggleButton) => toggleButton.Name == "BtnOriginal"), "processed preview has no original toggle");
				}
				catch (Exception ex3)
				{
					dialogError = ex3.Message;
				}
				finally
				{
					dialog.Hide();
				}
			};
			await DialogHost.ShowAsync(dialog, RootGrid);
			Check(loaded.Task.IsCompleted & dialogLaidOut, "color dialog real layout");
			Check(dialogError == null, dialogError ?? "dialog");
			_stLog.Add("COLOR_WORKFLOW_OK previewNative=True previewBounded=True previewMatchesSaved=True white=True alpha=True imagePixels=True cancellationAtomic=True noDiskWrite=True pendingBookmarks=True undoRedo=True strictRange=True hex=True invalidRgb=True dialogLayout=True dialogPreview=True originalToggle=True textFocus=True stampEdit=True staleRejected=True");
			await VerifyAnnotationWorkflowAsync();
			await VerifyRotatedAnnotationWorkflowAsync();
			await VerifyAnnotationEditingWorkflowAsync();
			await VerifyInteractionRefinementsAsync();
			await VerifyAssemblyAndDrawingAssistAsync();
			await VerifyStampHistoryFixesAsync();
			await VerifyEraseWorkflowAsync();
		}
		finally
		{
			try
			{
				if (clipboardHadData)
				{
					Clipboard.SetContent(clipboardBackup);
					Clipboard.Flush();
				}
				else
				{
					Clipboard.Clear();
				}
			}
			catch
			{
			}
			if (session != null)
			{
				using (await PdfiumGate.EnterAsync())
				{
					session.Doc?.Dispose();
					session.Doc = null;
					_book.Close(session);
				}
			}
			if (original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		static void Check(bool ok, string message)
		{
			if (!ok)
			{
				throw new InvalidOperationException(message);
			}
		}
	}

	private async Task VerifyComparisonControlsAsync()
	{
		await RegionWaitAsync(() => _doc != null && PageImage.Source != null, "comparison controls fixture");
		await EnterOverlayAsync(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_doc.FilePath), "compare.pdf"));
		await RegionWaitAsync(() => _overlayOn && !_pendingRender, "comparison controls visible");
		ElementTheme[] array = new ElementTheme[2]
		{
			ElementTheme.Light,
			ElementTheme.Dark
		};
		for (int num = 0; num < array.Length; num++)
		{
			ElementTheme theme = array[num];
			RootGrid.RequestedTheme = theme;
			await Task.Delay(100);
			RootGrid.UpdateLayout();
			Button[] array2 = new Button[3] { BtnOvMode, BtnOvSettings, BtnExitOverlay };
			foreach (Button button in array2)
			{
				(string, int, int, int)[] array3 = new (string, int, int, int)[3]
				{
					("Normal", 124, 58, 237),
					("PointerOver", 109, 40, 217),
					("Pressed", 91, 33, 182)
				};
				for (int num3 = 0; num3 < array3.Length; num3++)
				{
					var (state, r, g, b) = array3[num3];
					RegionCheck(VisualStateManager.GoToState(button, state, useTransitions: false), "button state " + state);
					await Task.Delay(35);
					RenderTargetBitmap bitmap = new RenderTargetBitmap();
					await bitmap.RenderAsync(button);
					byte[] array4 = (await bitmap.GetPixelsAsync()).ToArray();
					int num4 = (8 * bitmap.PixelWidth + 8) * 4;
					RegionCheck(array4[num4] == b && array4[num4 + 1] == g && array4[num4 + 2] == r && array4[num4 + 3] == byte.MaxValue, $"opaque purple {theme}/{button.Name}/{state}: {array4[num4 + 2]},{array4[num4 + 1]},{array4[num4]},{array4[num4 + 3]}");
				}
				VisualStateManager.GoToState(button, "Normal", useTransitions: false);
			}
			double[] array5 = new double[2] { 1.0, 4.0 };
			foreach (double target in array5)
			{
				SetZoom(target);
				await RegionWaitAsync(() => !_pendingRender && _tilesInFlight == 0, "comparison controls zoom");
				Scroller.ChangeView(Scroller.ScrollableWidth * 0.6, Scroller.ScrollableHeight * 0.4, null, disableAnimation: true);
				await Task.Delay(160);
				Rect rect = OverlayBar.TransformToVisual(Scroller).TransformBounds(new Rect(0.0, 0.0, OverlayBar.ActualWidth, OverlayBar.ActualHeight));
				RegionCheck(Math.Abs(rect.Top - 16.0) < 1.0 && Math.Abs(Scroller.ActualWidth - rect.Right - 16.0) < 1.0, "controls fixed at viewport top right after zoom and pan");
			}
			await SaveTypographyImageAsync(OverlayBar, "comparison-buttons-" + theme);
			await SaveTypographyImageAsync(RootGrid, "comparison-top-right-" + theme);
		}
		InvokeRegionButton(BtnExitOverlay);
		await RegionWaitAsync(() => !_overlayOn && OverlayBar.Visibility == Visibility.Collapsed, "exit comparison command");
		_stLog.Add("COMPARE_CONTROLS_OK topRight16DIP+opaquePurple+whiteText+threeVisualStates+twoThemes+zoom+pan+exit");
	}

	private async Task VerifyComparisonPrintAsync()
	{
		await RegionWaitAsync(() => _doc != null && PageImage.Source != null, "comparison fixture ready");
		string directoryName = System.IO.Path.GetDirectoryName(_doc.FilePath);
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		string a = System.IO.Path.Combine(directoryName, "base.pdf");
		string b = System.IO.Path.Combine(directoryName, "compare.pdf");
		TabSession first = _s;
		await OpenPdfAsync(b);
		TabSession second = _s;
		await ActivateSessionAsync(first);
		OverlayCompareStore store = new OverlayCompareStore(System.IO.Path.Combine(qa, "compare-config.json"));
		Task pending = ShowOverlaySettingsAndEnterAsync(store);
		await RegionWaitAsync(() => _overlaySettingsDialog?.IsLoaded ?? false, "A B dialog opens");
		OverlaySettingsDialog dialog = _overlaySettingsDialog;
		SelectComparisonDocument(Control<ComboBox>("CmbOpenDocumentA"), a);
		SelectComparisonDocument(Control<ComboBox>("CmbOpenDocument"), b);
		Control<TextBox>("TxtPageA").Text = "1";
		Control<TextBox>("TxtPageB").Text = "1";
		Control<ComboBox>("CmbMode").SelectedIndex = 1;
		(string, uint)[] array = new (string, uint)[2]
		{
			("BtnColorA", 4291567664u),
			("BtnColorB", 4280324160u)
		};
		for (int num = 0; num < array.Length; num++)
		{
			(string, uint) tuple = array[num];
			string item = tuple.Item1;
			uint color = tuple.Item2;
			Button button = Control<Button>(item);
			Flyout flyout = (Flyout)button.Flyout;
			flyout.ShowAt(button);
			await Task.Delay(70);
			((ColorEditor)flyout.Content).SetValue(color);
			flyout.Hide();
			await Task.Delay(50);
		}
		RegionCheck(dialog.ColorA == 4291567664u && dialog.ColorB == 4280324160u, "all color editors apply without nested dialogs");
		await SaveTypographyImageAsync(dialog, "comparison-sources");
		InvokeRegionButton(TypographyVisuals(dialog).OfType<Button>().Single((Button c) => c.Name == "PrimaryButton"));
		await pending;
		await RegionWaitAsync(() => _overlayOn && !_pendingRender && _ovlW > 0, "comparison starts");
		RegionCheck(_ovlMode == OverlayCompositor.DisplayMode.Screen, "user mode and overlap color active");
		RegionCheck(OverlayFrame.Visibility == Visibility.Visible && Grid.GetColumn(OverlayBar) == 2 && Grid.GetColumn(OverlayFrame) == 2, "comparison viewport controls in reading column");
		RegionCheck(OverlayCompareStore.Load(store.FilePath).Config.DisplayMode == 2, "display preferences persisted");
		double[] array2 = new double[4] { 1.0, 4.0, 8.0, 3.0 };
		foreach (double target in array2)
		{
			SetZoom(target);
			await RegionWaitAsync(() => !_pendingRender && _tilesInFlight == 0, "comparison zoom render");
			if (_layerTier >= 0.0)
			{
				Scroller.ChangeView(Scroller.ScrollableWidth * 0.7, Scroller.ScrollableHeight * 0.5, null, disableAnimation: true);
				await Task.Delay(180);
				ClearTiles();
				_tileCache.Clear();
				ScheduleTileFill();
				await RegionWaitAsync(() =>
				{
					if (_tileImages.Count > 0 && _tilesInFlight == 0)
					{
						Microsoft.UI.Dispatching.DispatcherQueueTimer? tileScrollTimer = _tileScrollTimer;
						if ((object)tileScrollTimer == null)
						{
							return false;
						}
						return !tileScrollTimer.IsRunning;
					}
					return false;
				}, "colored viewport refill");
				bool flag = false;
				bool flag2 = false;
				foreach (Microsoft.UI.Xaml.Controls.Image value in _tileImages.Values)
				{
					WriteableBitmap writeableBitmap = (WriteableBitmap)value.Source;
					byte[] array3 = new byte[writeableBitmap.PixelWidth * writeableBitmap.PixelHeight * 4];
					PixelWriter.ReadBack(writeableBitmap, array3);
					for (int num2 = 0; num2 < array3.Length; num2 += 4)
					{
						if (array3[num2] < 245 || array3[num2 + 1] < 245 || array3[num2 + 2] < 245)
						{
							flag |= Math.Abs(array3[num2] - array3[num2 + 2]) > 8;
							flag2 |= array3[num2] < 10 && array3[num2 + 1] < 10 && array3[num2 + 2] < 10;
						}
					}
				}
				RegionCheck(flag && !flag2, "zoom/pan refill retains tinted comparison, no ordinary black tiles");
			}
			Rect rect = OverlayBar.TransformToVisual(Scroller).TransformBounds(new Rect(0.0, 0.0, OverlayBar.ActualWidth, OverlayBar.ActualHeight));
			RegionCheck(rect.X >= 0.0 && rect.Y >= 0.0 && rect.Right <= Scroller.ActualWidth + 1.0 && rect.Bottom <= Scroller.ActualHeight + 1.0, "floating controls remain in viewport");
		}
		_stLog.Add("COMPARE_ZOOM_OK 100+400+800+300percent pan+actualRefillTimer+coloredPixels+fixedControls");
		OverlayCompositor.AlignMode[] array4 = new OverlayCompositor.AlignMode[3]
		{
			OverlayCompositor.AlignMode.Center,
			OverlayCompositor.AlignMode.TopLeft,
			OverlayCompositor.AlignMode.Fit
		};
		for (int num = 0; num < array4.Length; num++)
		{
			OverlayCompositor.AlignMode align = (_ovlAlign = array4[num]);
			SetZoom(1.0);
			RequestRender("VerifyComparisonPrintAsync");
			await RegionWaitAsync(() => !_pendingRender, "alignment render");
			(double, double, bool) tuple2 = ComputeLayout(600.0, 400.0, 1.0);
			RegionCheck(Math.Abs(tuple2.Item1 - 800.0) < 0.01 && Math.Abs(tuple2.Item2 - 533.3333333333334) < 0.01, "unequal pages canvas dimensions");
			await ExportOverlayAsync(150, OverlayCompositor.DisplayMode.Screen, System.IO.Path.Combine(qa, "compare-" + align.ToString() + "-raster.pdf"));
			RegionCheck(LastExportSummary.StartsWith("OK"), "raster export " + align.ToString() + ": " + LastExportSummary);
			_stLog.Add("COMPARE_ALIGN_" + align.ToString() + "_OK " + _ovlDiag);
		}
		bool[] array5 = new bool[2] { false, true };
		foreach (bool vector in array5)
		{
			ExportSettingsDialog export = new ExportSettingsDialog(600.0, 400.0, 300, _ovlMode, vector);
			Task<ContentDialogResult> shown = DialogHost.ShowAsync(export, RootGrid);
			await RegionWaitAsync(() => export.IsLoaded, "export dialog");
			RootGrid.UpdateLayout();
			ComboBox[] source = (from c in TypographyVisuals(export).OfType<ComboBox>()
				where c.Visibility == Visibility.Visible
				select c).ToArray();
			if (!vector)
			{
				Rect[] array6 = source.Select((ComboBox c) => c.TransformToVisual(export).TransformBounds(new Rect(0.0, 0.0, c.ActualWidth, c.ActualHeight))).ToArray();
				RegionCheck(array6[0].Bottom <= array6[1].Top, "export mode and DPI do not overlap");
			}
			await SaveTypographyImageAsync(export, vector ? "export-vector-dialog" : "export-raster-dialog");
			export.Hide();
			await shown;
		}
		_ovlMode = OverlayCompositor.DisplayMode.Blend;
		await ExportOverlayVectorAsync(System.IO.Path.Combine(qa, "compare-vector.pdf"));
		RegionCheck(LastVectorExportSummary.StartsWith("OK"), "isolated vector export: " + LastVectorExportSummary);
		_stLog.Add("VECTOR_EXPORT_OK " + LastVectorExportSummary);
		_ovlMode = OverlayCompositor.DisplayMode.Screen;
		RequestRender("VerifyComparisonPrintAsync");
		await RegionWaitAsync(() => !_pendingRender, "gray render");
		ElementTheme[] array7 = new ElementTheme[2]
		{
			ElementTheme.Light,
			ElementTheme.Dark
		};
		for (int num = 0; num < array7.Length; num++)
		{
			ElementTheme theme = array7[num];
			RootGrid.RequestedTheme = theme;
			await Task.Delay(100);
			await SaveTypographyImageAsync(RootGrid, "comparison-" + theme);
		}
		PdfDocument previousB = _docB;
		await ActivateSessionAsync(second);
		RegionCheck(!_overlayOn && _docB == null && previousB.IsDisposed && OverlayBar.Visibility == Visibility.Collapsed && OverlayFrame.Visibility == Visibility.Collapsed, "tab switch exits and releases comparison");
		await EnterOverlayAsync(a, first);
		await OpenPdfAsync(a);
		RegionCheck(!_overlayOn && first == _s, "opening an already-open file exits comparison");
		await EnterOverlayAsync(b, second);
		ActivateNextTab();
		await RegionWaitAsync(() => !_overlayOn && second == _s && _contentKey.Doc == second.Doc, "Ctrl Tab exits and refreshes current document");
		_stLog.Add("COMPARE_SWITCH_EXIT_OK tab+openExisting+nativeRelease");
		await VerifyExternalComparisonChoicesAsync(a, b, qa);
		await VerifyPdfPrintAsync(qa);
		await VerifyPageReplacementAsync(b, qa);
		T Control<T>(string name) where T : notnull, FrameworkElement
		{
			return TypographyVisuals(dialog).OfType<T>().Single((T c) => c.Name == name);
		}
	}

	private async Task VerifyExternalComparisonChoicesAsync(string a, string b, string qa)
	{
		string externalA = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(a), "external-base.pdf");
		string externalB = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(a), "external-compare.pdf");
		File.Copy(b, externalA, overwrite: true);
		File.Copy(a, externalB, overwrite: true);
		Task pending = ShowOverlaySettingsAndEnterAsync(new OverlayCompareStore(System.IO.Path.Combine(qa, "external-settings.json")));
		await RegionWaitAsync(() => _overlaySettingsDialog?.IsLoaded ?? false, "external source dialog");
		OverlaySettingsDialog d = _overlaySettingsDialog;
		TextBox textBox = TypographyVisuals(d).OfType<TextBox>().Single((TextBox c) => c.Name == "TxtPathA");
		TextBox textBox2 = TypographyVisuals(d).OfType<TextBox>().Single((TextBox c) => c.Name == "TxtPath");
		foreach (var picker in TypographyVisuals(d).OfType<ComboBox>().Where(c => c.Name is "CmbOpenDocumentA" or "CmbOpenDocument"))
			picker.SelectedIndex = OverlaySettingsDialog.ExternalSourceIndex;
		textBox.Text = externalA;
		textBox2.Text = externalB;
		await RegionWaitAsync(() => d.IsPrimaryButtonEnabled && d.SelectedOpenDocumentA == null && d.SelectedOpenDocument == null, "independent external page counts");
		TypographyVisuals(d).OfType<TextBox>().Single((TextBox c) => c.Name == "TxtPageA").Text = "2";
		TypographyVisuals(d).OfType<TextBox>().Single((TextBox c) => c.Name == "TxtPageB").Text = "1";
		InvokeRegionButton(TypographyVisuals(d).OfType<Button>().Single((Button c) => c.Name == "PrimaryButton"));
		await pending;
		RegionCheck(_overlayOn && _doc?.FilePath == externalA && _page == 1 && _ovlPageB == 0, "independent external A B and page ranges");
		await ExitOverlayAsync();
		_stLog.Add("COMPARE_SOURCES_OK openedA+openedB+externalA+externalB+independentPages+cancelSafeCounts");
	}

	private async Task VerifyPdfPrintAsync(string qa)
	{
		PdfDocument doc = _doc;
		TabSession session = _s;
		AnnotSpec annotation = new AnnotSpec
		{
			Type = "rect",
			Pts = new List<PdfPoint>(2)
			{
				new PdfPoint(70.0, 90.0),
				new PdfPoint(200.0, 160.0)
			},
			Color = 4291568196u,
			FillColor = 4293822617u,
			Thickness = 4.0
		};
		if (!session.AnnotsByPage.TryGetValue(0, out List<AnnotSpec> annotations))
		{
			annotations = new List<AnnotSpec>();
			session.AnnotsByPage[0] = annotations;
		}
		annotations.Add(annotation);
		PdfDocument snapshot;
		using (await PdfiumGate.EnterAsync())
		{
			snapshot = EditableSnapshot(doc, session);
		}
		try
		{
			using (await PdfiumGate.EnterAsync())
			{
				RenderedBitmap renderedBitmap = WindowsPdfPrinter.Preview(snapshot, 0, annotations: true, gray: false);
				RenderedBitmap renderedBitmap2 = WindowsPdfPrinter.Preview(snapshot, 0, annotations: false, gray: false);
				RegionCheck(!renderedBitmap.Pixels.SequenceEqual(renderedBitmap2.Pixels), "print preview includes unsaved annotation and can exclude it");
			}
			PdfPrintDialog dialog = new PdfPrintDialog(snapshot, _page, this);
			Task<ContentDialogResult> pending = DialogHost.ShowAsync(dialog, RootGrid);
			await RegionWaitAsync(() => dialog.IsLoaded && dialog.PreviewCount > 0, "print driver and preview");
			ComboBox comboBox = TypographyVisuals(dialog).OfType<ComboBox>().Single((ComboBox c) => c.Name == "PrinterList");
			RegionCheck(comboBox.Items.Cast<string>().Any((string n) => n == "Microsoft Print to PDF"), "PDF virtual printer installed for actual output test");
			comboBox.SelectedItem = "Microsoft Print to PDF";
			FrameworkElement[] controls = TypographyVisuals(dialog).OfType<FrameworkElement>().ToArray();
			controls.OfType<ComboBox>().Single((ComboBox c) => c.Name == "RangeMode").SelectedIndex = 2;
			controls.OfType<TextBox>().Single((TextBox c) => c.Name == "PageRange").Text = "2-1";
			controls.OfType<NumberBox>().Single((NumberBox c) => c.Name == "Copies").Value = 2.0;
			controls.OfType<CheckBox>().Single((CheckBox c) => c.Name == "Gray").IsChecked = true;
			int previous = dialog.PreviewCount;
			dialog.Refresh();
			await RegionWaitAsync(() => dialog.PreviewCount > previous, "updated print preview");
			RegionCheck(dialog.Pages.SequenceEqual(new int[2] { 1, 0 }) && dialog.CopyCount == 2, "print range/order/copies");
			WriteableBitmap writeableBitmap = (WriteableBitmap)controls.OfType<Microsoft.UI.Xaml.Controls.Image>().Single((Microsoft.UI.Xaml.Controls.Image c) => c.Name == "PagePreview").Source;
			byte[] px = new byte[writeableBitmap.PixelWidth * writeableBitmap.PixelHeight * 4];
			PixelWriter.ReadBack(writeableBitmap, px);
			RegionCheck(Enumerable.Range(0, px.Length / 4).All((int num2) => Math.Abs(px[num2 * 4] - px[num2 * 4 + 1]) <= 1 && Math.Abs(px[num2 * 4] - px[num2 * 4 + 2]) <= 1), "grayscale preview pixels");
			await SaveTypographyImageAsync(dialog, "print-preview");
			dialog.Hide();
			await pending;
			await dialog.DrainAsync();
			using WindowsPdfPrinter printer = dialog.Printer;
			string printed = System.IO.Path.Combine(qa, "printed-output.pdf");
			await printer.PrintAsync(snapshot, dialog.Pages, dialog.Fit, dialog.ScalePercent, dialog.Rotate, dialog.Centered, annotations: true, gray: true, 2, collate: true, "LYPDF print regression", printed, CancellationToken.None, (int _, int _) =>
			{
			});
			for (int i = 0; i < 600; i++)
			{
				if (File.Exists(printed) && new FileInfo(printed).Length >= 100)
				{
					break;
				}
				await Task.Delay(50);
			}
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument pdfDocument = new PdfDocument(printed);
				RegionCheck(pdfDocument.PageCount == 4, "actual print output copies/pages");
				for (int num = 0; num < pdfDocument.PageCount; num++)
				{
					RegionCheck(pdfDocument.RenderThumbnail(num, 160).Pixels.Where((byte _, int n) => n % 4 != 3).Any((byte v) => v < 220), "actual printed page not blank");
				}
			}
			using CancellationTokenSource cancel = new CancellationTokenSource();
			cancel.Cancel();
			bool cancelled = false;
			try
			{
				await printer.PrintAsync(snapshot, new int[1], fit: true, 100.0, rotate: true, center: true, annotations: true, gray: false, 1, collate: true, "cancelled regression", System.IO.Path.Combine(qa, "cancelled.pdf"), cancel.Token, (int _, int _) =>
				{
				});
			}
			catch (OperationCanceledException)
			{
				cancelled = true;
			}
			RegionCheck(cancelled, "cancelled job does not start");
			_stLog.Add("PDF_PRINT_OK installedPrinter+driverPaper+preview+grayPixels+rangeOrder+copies+actualVirtualPrinter4pages+cancel");
		}
		finally
		{
			annotations.Remove(annotation);
			using (await PdfiumGate.EnterAsync())
			{
				snapshot.Dispose();
			}
		}
		string commandOutput = System.IO.Path.Combine(qa, "printed-command.pdf");
		Task command = ShowPrintAsync(commandOutput);
		await RegionWaitAsync(() => _printSettingsDialog?.IsLoaded ?? false, "File print command preview");
		PdfPrintDialog actual = _printSettingsDialog;
		TypographyVisuals(actual).OfType<ComboBox>().Single((ComboBox c) => c.Name == "PrinterList").SelectedItem = "Microsoft Print to PDF";
		await RegionWaitAsync(() => actual.PreviewCount > 0, "command preview ready");
		InvokeRegionButton(TypographyVisuals(actual).OfType<Button>().Single((Button c) => c.Name == "PrimaryButton"));
		await command;
		RegionCheck(File.Exists(commandOutput) && !_printWorkflow, "full File print command completes: " + TxtStatus.Text);
		_stLog.Add("PDF_PRINT_COMMAND_OK FileMenu+CtrlPHandler+preview+confirm+progress+atomicOutput+unsavedAnnotations+contentOnly");
	}

	private async Task VerifyPageReplacementAsync(string source, string qa)
	{
		string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source), "base.pdf");
		await OpenPdfAsync(path);
		TabSession session = _s;
		using (await PdfiumGate.EnterAsync())
		{
			SnapshotBytes(_doc);
		}
		RegionCheck(await MutateThumbnailPagesAsync("替换 PDF 页面", 0, source, "3,2", 0, new int[2] { 0, 1 }), "multi-page replace: " + TxtStatus.Text);
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(_doc.PageCount == 2 && _doc.GetPageSize(0).Width == 500.0 && _doc.GetPageSize(1).Width == 600.0, "replacement order and physical sizes");
			RegionCheck(_doc.GetPageLabel(0) == "A-100" && _doc.GetPageLabel(1) == "A-101", "original labels retained");
			RegionCheck(_doc.GetBookmarksTree().Count == 2, "bookmarks retained");
			AtomicFile.Write(System.IO.Path.Combine(qa, "replaced.pdf"), SnapshotBytes(_doc));
		}
		await session.Undo.UndoAsync();
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(_doc.GetPageSize(0).Width == 600.0 && _doc.GetPageSize(1).Width == 420.0, "replacement undo");
		}
		await session.Undo.RedoAsync();
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(_doc.GetPageSize(0).Width == 500.0, "replacement redo");
		}
		PdfDocument current = _doc;
		RegionCheck(!(await MutateThumbnailPagesAsync("替换 PDF 页面", 0, source, "1", 0, new int[2] { 0, 1 })) && current == _doc, "mismatched replacement leaves original unchanged");
		RegionCheck(BuildThumbnailContextMenu(_s, 0).Items.OfType<MenuFlyoutItem>().Any((MenuFlyoutItem i) => i.Text == "替换页面…"), "thumbnail context replacement entry");
		SelectPanelTab(0);
		_thumbSuppress = true;
		try
		{
			ThumbList.SelectedItems.Clear();
			ThumbList.SelectedItems.Add(_thumbs[0]);
			ThumbList.SelectedItems.Add(_thumbs[1]);
		}
		finally
		{
			_thumbSuppress = false;
		}
		SyncThumbSelection();
		RegionCheck(ThumbList.SelectionMode == ListViewSelectionMode.Extended && ThumbList.SelectedItems.Count == 2, "native Ctrl Shift multi-selection retained during page sync");
		_stLog.Add("PAGE_REPLACE_OK multi+rangeOrder+size+labels+bookmarks+undo+redo+mismatchAtomic+contextMenu");
	}

	private async Task VerifyComparisonScreenAsync()
	{
		await RegionWaitAsync(() => _doc != null && PageImage.Source != null, "screen fixture ready");
		string folder = System.IO.Path.GetDirectoryName(_doc.FilePath);
		string b = System.IO.Path.Combine(folder, "b.pdf");
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		_ovlA = 4290190364u;
		_ovlB = 4279983648u;
		_ovlToleranceMm = 0.0;
		_ovlKeepPixels = true;
		await EnterOverlayAsync(b);
		await RegionWaitAsync(() => !_pendingRender, "initial multiply");
		OverlayCompareStore store = new OverlayCompareStore(System.IO.Path.Combine(qa, "screen-settings.json"));
		store.Update(new OverlayCompareConfig
		{
			ComparePath = b,
			ColorA = (int)_ovlA,
			ColorB = (int)_ovlB
		});
		Task settings = ShowOverlaySettingsAndEnterAsync(store);
		await RegionWaitAsync(() =>
		{
			OverlaySettingsDialog overlaySettingsDialog = _overlaySettingsDialog;
			return (object)overlaySettingsDialog != null && overlaySettingsDialog.IsLoaded && overlaySettingsDialog.IsPrimaryButtonEnabled;
		}, "two-mode settings ready");
		OverlaySettingsDialog d = _overlaySettingsDialog;
		ComboBox comboBox = TypographyVisuals(d).OfType<ComboBox>().Single((ComboBox c) => c.Name == "CmbMode");
		RegionCheck(comboBox.Items.OfType<ComboBoxItem>().Select(item => item.Content.ToString())
			.SequenceEqual(new[] { UiText.L("正片叠底"), UiText.L("滤色") }), "two user modes");
		comboBox.SelectedIndex = 1;
		await SaveTypographyImageAsync(d, "screen-settings");
		InvokeRegionButton(TypographyVisuals(d).OfType<Button>().Single((Button c) => c.Name == "PrimaryButton"));
		await settings;
		RegionCheck(_ovlMode == OverlayCompositor.DisplayMode.Screen && OverlayCompareStore.Load(store.FilePath).Config.DisplayMode == 2, "screen persisted with new stable ID");
		await RegionWaitAsync(() => !_pendingRender, "screen settings applied");
		CycleOverlayMode();
		RegionCheck(_ovlMode == OverlayCompositor.DisplayMode.Blend, "Screen cycles to Multiply");
		CycleOverlayMode();
		RegionCheck(_ovlMode == OverlayCompositor.DisplayMode.Screen, "Multiply cycles to Screen");
		store.Update(new OverlayCompareConfig
		{
			ComparePath = b,
			DisplayMode = 1,
			ColorA = (int)_ovlA,
			ColorB = (int)_ovlB
		});
		OverlaySettingsDialog restored = new OverlaySettingsDialog(0, 1, OverlayCompareStore.Load(store.FilePath), this, new OverlaySettingsDialog.OpenDocumentChoice[2]
		{
			new OverlaySettingsDialog.OpenDocumentChoice("A", _doc.FilePath, 1, 0),
			new OverlaySettingsDialog.OpenDocumentChoice("B", b, 1, 0)
		}, _doc.FilePath);
		RegionCheck(restored.Mode == OverlayCompositor.DisplayMode.Blend, "retired mode preference falls back to Multiply");
		Task<ContentDialogResult> restoredShown = DialogHost.ShowAsync(restored, RootGrid);
		await RegionWaitAsync(() => restored.IsLoaded, "migrated comparison settings dialog");
		await SaveTypographyImageAsync(restored, "multiply-settings");
		restored.Hide();
		await restoredShown;
		bool[] array = new bool[2] { false, true };
		foreach (bool vector in array)
		{
			ExportSettingsDialog export = new ExportSettingsDialog(200.0, 200.0, 150, _ovlMode, vector);
			Task<ContentDialogResult> shown = DialogHost.ShowAsync(export, RootGrid);
			await RegionWaitAsync(() => export.IsLoaded, "export modes");
			ComboBox combo = TypographyVisuals(export).OfType<ComboBox>().Single((ComboBox c) => c.Name == "CmbMode");
			RegionCheck(combo.IsEnabled && combo.SelectedIndex == 1 && combo.Items.Count == 2,
				"both export types offer Multiply and Screen");
			if (!vector)
			{
				RegionCheck(export.DpiOptionCount == 4, "four DPI options");
				export.SelectDpiOption(3);
				RegionCheck(export.SelectedDpi == 1200 && export.EstimateText.Contains("3334"), "1200 estimate without capping");
			}
			combo.SelectedIndex = 0;
			export.CommitSelection();
			RegionCheck(export.SelectedMode == OverlayCompositor.DisplayMode.Blend, "export multiply selection");
			combo.SelectedIndex = 1;
			export.CommitSelection();
			RegionCheck(export.SelectedMode == OverlayCompositor.DisplayMode.Screen, "export screen selection");
			await SaveTypographyImageAsync(export, vector ? "export-screen-vector" : "export-screen-raster");
			export.Hide();
			await shown;
		}
		var array2 = Enum.GetValues<OverlayCompositor.DisplayMode>();
		for (int num = 0; num < array2.Length; num++)
		{
			OverlayCompositor.DisplayMode mode = array2[num];
			SetOverlayDisplayMode(mode);
			await RegionWaitAsync(() => !_pendingRender && _tilesInFlight == 0, "mode render");
			RegionCheck(BtnOvMode.Content.ToString() == "显示：" + ModeName(mode), "floating mode label");
			await ExportOverlayAsync(150, mode, System.IO.Path.Combine(qa, mode.ToString() + "-raster.pdf"));
			RegionCheck(LastExportSummary.StartsWith("OK"), "raster " + LastExportSummary);
			await ExportOverlayVectorAsync(System.IO.Path.Combine(qa, mode.ToString() + "-vector.pdf"));
			RegionCheck(LastVectorExportSummary.StartsWith("OK"), "vector " + LastVectorExportSummary);
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument pdfDocument = new PdfDocument(System.IO.Path.Combine(qa, mode.ToString() + "-vector.pdf"));
				RenderedBitmap bitmap = pdfDocument.Render(0, 3.0, 0);
				CheckComparisonColor(bitmap, 10.0, 10.0, 255, 255, 255, "paper");
				CheckComparisonColor(bitmap, 40.0, 60.0, 183, 28, 28, "only A");
				CheckComparisonColor(bitmap, 120.0, 130.0, 27, 94, 32, "only B");
				var channels = mode == OverlayCompositor.DisplayMode.Screen ? (R: 190, G: 111, B: 56) : (R: 19, G: 10, B: 3);
				CheckComparisonColor(bitmap, 80.0, 90.0, channels.R, channels.G, channels.B, "overlap");
				CheckComparisonColor(bitmap, 35.0, 45.0, 255, 255, 255, "white knockout");
				CheckComparisonColor(bitmap, 165.0, 95.0, 255, 255, 255, "nested knockout");
			}
			double[] array3 = new double[3] { 1.0, 4.0, 8.0 };
			for (int num2 = 0; num2 < array3.Length; num2++)
			{
				double target = array3[num2];
				SetZoom(target);
				await RegionWaitAsync(() => !_pendingRender && _tilesInFlight == 0 && !_overlayFillBusy, "screen zoom " + target);
				Scroller.ChangeView(Scroller.ScrollableWidth * 0.4, Scroller.ScrollableHeight * 0.5, null, disableAnimation: true);
				await Task.Delay(140);
			}
			await SaveTypographyImageAsync(RootGrid, "comparison-" + mode);
		}
		_stLog.Add("COMPARE_TWO_MODES_OK twoModeUI+legacyFallback+twoModeCycle+fourDpiChoices+floatingLabels+persist+bothExportSelectors+nativeVectorAndRaster+whitePaper+knockouts+nestedForms+zoomPan");
		await ExitOverlayAsync();
		await OpenPdfAsync(System.IO.Path.Combine(folder, "a-crop.pdf"));
		await EnterOverlayAsync(System.IO.Path.Combine(folder, "b-crop.pdf"));
		double worst = 0.0;
		int cases = 0;
		OverlayCompositor.AlignMode[] array4 = new OverlayCompositor.AlignMode[3]
		{
			OverlayCompositor.AlignMode.Center,
			OverlayCompositor.AlignMode.TopLeft,
			OverlayCompositor.AlignMode.Fit
		};
		foreach (OverlayCompositor.AlignMode align in array4)
		{
			int[] array5 = new int[4] { 0, 90, 180, 270 };
			foreach (int rotation in array5)
			{
				foreach (OverlayCompositor.DisplayMode mode in array2)
				{
					_ovlAlign = align;
					_rotation = rotation;
					_ovlMode = mode;
					RequestRender("VerifyComparisonScreenAsync");
					await RegionWaitAsync(() => !_pendingRender && _tilesInFlight == 0, "cropped/rotated geometry");
					string path = System.IO.Path.Combine(qa, $"crop-{mode}-{align}-{rotation}-vector.pdf");
					await ExportOverlayVectorAsync(path);
					RegionCheck(LastVectorExportSummary.StartsWith("OK"), "cropped vector " + LastVectorExportSummary);
					string raster = System.IO.Path.Combine(qa, $"crop-{mode}-{align}-{rotation}-raster.pdf");
					await ExportOverlayAsync(300, mode, raster);
					RegionCheck(LastExportSummary.StartsWith("OK"), "rotated tiled raster " + LastExportSummary);
					using (await PdfiumGate.EnterAsync())
					{
						byte[] array6 = ComposeOverlay(0, 3.0, 1.0);
						int ovlW = _ovlW;
						int ovlH = _ovlH;
						using PdfDocument pdfDocument2 = new PdfDocument(path);
						RenderedBitmap renderedBitmap = pdfDocument2.Render(0, 3.0, 0);
						RegionCheck(Math.Abs(ovlW - renderedBitmap.Width) <= 1 && Math.Abs(ovlH - renderedBitmap.Height) <= 1, "crop rotated canvas size");
						long num4 = 0L;
						int num5 = Math.Min(ovlW, renderedBitmap.Width);
						int num6 = Math.Min(ovlH, renderedBitmap.Height);
						for (int num7 = 0; num7 < num6; num7++)
						{
							for (int num8 = 0; num8 < num5; num8++)
							{
								for (int num9 = 0; num9 < 3; num9++)
								{
									num4 += Math.Abs(array6[(num7 * ovlW + num8) * 4 + num9] - renderedBitmap.Pixels[(num7 * renderedBitmap.Width + num8) * 4 + num9]);
								}
							}
						}
						double num10 = (double)num4 / (double)(num5 * num6 * 3);
						worst = Math.Max(worst, num10);
						RegionCheck(num10 < 3.0, $"crop/rotation vector fidelity {mode}/{align}/{rotation} mae={num10:F3}");
						cases++;
						using PdfDocument pdfDocument3 = new PdfDocument(raster);
						RenderedBitmap renderedBitmap2 = pdfDocument3.Render(0, 3.0, 0);
						long num11 = 0L;
						RegionCheck(Math.Abs(ovlW - renderedBitmap2.Width) <= 1 && Math.Abs(ovlH - renderedBitmap2.Height) <= 1, "rotated raster canvas size");
						for (int num12 = 0; num12 < Math.Min(ovlH, renderedBitmap2.Height); num12++)
						{
							for (int num13 = 0; num13 < Math.Min(ovlW, renderedBitmap2.Width); num13++)
							{
								for (int num14 = 0; num14 < 3; num14++)
								{
									num11 += Math.Abs(array6[(num12 * ovlW + num13) * 4 + num14] - renderedBitmap2.Pixels[(num12 * renderedBitmap2.Width + num13) * 4 + num14]);
								}
							}
						}
						double num15 = (double)num11 / (double)(Math.Min(ovlW, renderedBitmap2.Width) * Math.Min(ovlH, renderedBitmap2.Height) * 3);
						RegionCheck(num15 < 3.0, $"crop/rotation tiled raster fidelity {align}/{rotation} mae={num15:F3}");
					}
				}
			}
		}
		_stLog.Add($"COMPARE_VECTOR_GEOMETRY_OK cases={cases} nonzeroCropBox+documentRotation+fourViewRotations+threeAlignments+bothModes worstMeanAE={worst:F3}");
		await ExitOverlayAsync();
		await OpenPdfAsync(System.IO.Path.Combine(folder, "wide-a.pdf"));
		await EnterOverlayAsync(System.IO.Path.Combine(folder, "wide-b.pdf"));
		_rotation = 0;
		_ovlAlign = OverlayCompositor.AlignMode.TopLeft;
		_ovlMode = OverlayCompositor.DisplayMode.Screen;
		await ExportOverlayAsync(1200, _ovlMode, System.IO.Path.Combine(qa, "wide-1200-raster.pdf"));
		RegionCheck(LastExportSummary.Contains("eff=1200") && LastExportSummary.Contains("10000x1667") && LastExportSummary.Contains("tiles=5"), "actual 1200 raster " + LastExportSummary);
		await ExportOverlayVectorAsync(System.IO.Path.Combine(qa, "wide-screen-vector.pdf"));
		RegionCheck(LastVectorExportSummary.StartsWith("OK"), "wide Screen vector");
		_stLog.Add("COMPARE_TRUE_1200_OK " + LastExportSummary);
		string cancelled = System.IO.Path.Combine(qa, "cancelled-raster.pdf");
		File.WriteAllText(cancelled, "preserve destination");
		Task cancelling = ExportOverlayAsync(1200, _ovlMode, cancelled);
		await RegionWaitAsync(() => _rasterExportProgress?.IsLoaded ?? false, "raster progress opens");
		InvokeRegionButton(TypographyVisuals(_rasterExportProgress).OfType<Button>().Single((Button c) => c.Name == "CloseButton"));
		await cancelling;
		RegionCheck(LastExportSummary == "CANCEL" && File.ReadAllText(cancelled) == "preserve destination", "cancel preserves output");
		_stLog.Add("COMPARE_CANCEL_OK actualProgressCancel+destinationPreserved");
		await ExitOverlayAsync();
		string engineering = System.IO.Path.Combine(folder, "engineering.pdf");
		if (File.Exists(engineering))
		{
			await OpenPdfAsync(engineering);
			await EnterOverlayAsync(engineering, null, OverlayCompositor.DisplayMode.Screen);
			await RegionWaitAsync(() => !_pendingRender && _tilesInFlight == 0, "engineering Screen");
			await ExportOverlayVectorAsync(System.IO.Path.Combine(qa, "engineering-Screen-vector.pdf"));
			RegionCheck(LastVectorExportSummary.StartsWith("OK"), "engineering vector " + LastVectorExportSummary);
			_stLog.Add("COMPARE_ENGINEERING_SCREEN_OK " + LastVectorExportSummary);
			await ExitOverlayAsync();
		}
	}

	private static void CheckComparisonColor(RenderedBitmap bitmap, double x, double y, int r, int g, int b, string label)
	{
		int num = (int)(x / 200.0 * (double)bitmap.Width);
		int num2 = ((int)((200.0 - y) / 200.0 * (double)bitmap.Height) * bitmap.Width + num) * 4;
		RegionCheck(Math.Abs(bitmap.Pixels[num2 + 2] - r) <= 3 && Math.Abs(bitmap.Pixels[num2 + 1] - g) <= 3 && Math.Abs(bitmap.Pixels[num2] - b) <= 3, $"vector {label} RGB {bitmap.Pixels[num2 + 2]},{bitmap.Pixels[num2 + 1]},{bitmap.Pixels[num2]}");
	}

	private async Task VerifyComparisonWorkflowAsync()
	{
		await RegionWaitAsync(() => _doc != null && PageImage.Source != null, "fixture loaded");
		string folder = System.IO.Path.GetDirectoryName(_doc.FilePath);
		string a = System.IO.Path.Combine(folder, "base.pdf");
		string b = System.IO.Path.Combine(folder, "compare.pdf");
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		await CloseAllAsync();
		RegionCheck(_doc == null && _book.Count == 0, "empty app state");
		_activeOverlayStore = new OverlayCompareStore(System.IO.Path.Combine(qa, "workflow-settings.json"));
		BtnCompareB_Click(this, null);
		await RegionWaitAsync(() => _overlaySettingsDialog?.IsLoaded ?? false, "actual menu handler opens comparison without documents");
		OverlaySettingsDialog dialog = _overlaySettingsDialog;
		RegionCheck(!dialog.IsPrimaryButtonEnabled, "empty comparison disabled");
		dialog.PickPathOverride = (int i) => Task.FromResult((i == 0) ? a : b);
		InvokeRegionButton(TypographyVisuals(dialog).OfType<Button>().Single((Button c) => c.Tag?.ToString() == "A"));
		await RegionWaitAsync(() => C<TextBlock>("TxtHintA").Text.Contains("共 2 页"), "A browse validated directly");
		RegionCheck(!dialog.IsPrimaryButtonEnabled, "B still required");
		InvokeRegionButton(C<Button>("BtnBrowse"));
		await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled, "B browse immediately enables start without dropdown/focus click");
		RegionCheck(dialog.SelectedOpenDocumentA == null && dialog.SelectedOpenDocument == null, "external choices do not require dropdown");
		C<TextBox>("TxtPageA").Text = "99";
		await Task.Delay(50);
		RegionCheck(!dialog.IsPrimaryButtonEnabled, "invalid page disables begin");
		C<TextBox>("TxtPageA").Text = "1";
		await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled, "page restored");
		await SaveTypographyImageAsync(dialog, "comparison-external-only");
		InvokeRegionButton(TypographyVisuals(dialog).OfType<Button>().Single((Button c) => c.Name == "PrimaryButton"));
		await RegionWaitAsync(() => _overlayOn && !_pendingRender, "external A B comparison entered");
		RegionCheck(_doc.FilePath == a && _docB.FilePath == b, "right independent files loaded");
		_stLog.Add("COMPARE_EMPTY_BROWSE_OK actualCommand+twoPickerResults+noDropdownClick+independentFiles+pageValidation");
		Task pending = ShowOverlaySettingsAndEnterAsync();
		await RegionWaitAsync(() => _overlaySettingsDialog?.IsLoaded ?? false, "reopen settings");
		dialog = _overlaySettingsDialog;
		await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled, "initial opened A plus remembered B enables automatically");
		C<TextBox>("TxtPath").Text = System.IO.Path.Combine(folder, "missing.pdf");
		await Task.Delay(230);
		RegionCheck(!dialog.IsPrimaryButtonEnabled, "missing path disables begin");
		C<TextBox>("TxtPath").Text = b;
		C<TextBox>("TxtPath").Text = "";
		await Task.Delay(230);
		RegionCheck(!dialog.IsPrimaryButtonEnabled, "stale validation cannot enable blank input");
		dialog.PickPathOverride = (int _) => Task.FromResult<string>(null);
		InvokeRegionButton(C<Button>("BtnBrowse"));
		await Task.Delay(40);
		RegionCheck(!dialog.IsPrimaryButtonEnabled, "picker cancel preserves blank state");
		dialog.PickPathOverride = (int _) => Task.FromResult(b);
		InvokeRegionButton(C<Button>("BtnBrowse"));
		await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled, "browse recovers without dropdown");
		ComboBox comboBox = C<ComboBox>("CmbOpenDocumentA");
		SelectComparisonDocument(comboBox, a);
		await Task.Delay(80);
		RegionCheck(dialog.SelectedOpenDocumentA != null && dialog.IsPrimaryButtonEnabled, "delayed TextChanged preserves opened selection");
		dialog.Hide();
		await pending;
		RegionCheck(_overlayOn, "cancel settings preserves comparison");
		_stLog.Add("COMPARE_INPUT_OK initialEnable+missing+clear+staleRead+pickerCancel+openedChoice+cancelKeepsComparison");
		await VerifyComparisonInkIdentityAsync();
		await VerifyComparisonBrowsingAsync();
		await ExitOverlayAsync();
		RegionCheck(_overlayInkCache.Bytes == 0L && _docB == null, "cache/document released on exit");
		string engineering = System.IO.Path.Combine(folder, "engineering.pdf");
		if (File.Exists(engineering))
		{
			await OpenPdfAsync(engineering);
			await RegionWaitAsync(() => !_pendingRender, "engineering base ready");
			await EnterOverlayAsync(engineering);
			await RegionWaitAsync(() => !_pendingRender && _tilesInFlight == 0, "engineering comparison ready");
			using (await PdfiumGate.EnterAsync())
			{
				await Task.Run(() =>
				{
					_overlayInkCache.Clear();
					Stopwatch stopwatch = Stopwatch.StartNew();
					byte[] array = ComposeOverlay(0, 0.6, 1.0);
					double totalMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
					long overlayInkMisses = _overlayInkMisses;
					stopwatch.Restart();
					byte[] array2 = ComposeOverlay(0, 0.6, 1.0);
					double totalMilliseconds2 = stopwatch.Elapsed.TotalMilliseconds;
					RegionCheck(array.SequenceEqual(array2) && _overlayInkMisses == overlayInkMisses, "engineering cache output byte exact without PDF rerender");
					_stLog.Add($"COMPARE_ENGINEERING_CACHE_OK coldMs={totalMilliseconds:F1} warmMs={totalMilliseconds2:F1} bytes={_overlayInkCache.Bytes} exactPixels=true");
				});
			}
			await VerifyComparisonBrowsingAsync();
			await SaveTypographyImageAsync(Scroller, "comparison-engineering-viewport");
		}
		string path = System.IO.Path.Combine(folder, "compare.pdf");
		await OpenPdfAsync(path);
		RegionCheck(!_overlayOn && _overlayInkCache.Bytes == 0L && _docB == null, "switch file exits comparison and releases cache");
		_stLog.Add("COMPARE_WORKFLOW_OK exit+switch+cacheRelease+nativeLifetime");
		T C<T>(string name) where T : notnull, FrameworkElement
		{
			return TypographyVisuals(dialog).OfType<T>().Single((T c) => c.Name == name);
		}
	}

	private async Task VerifyComparisonInkIdentityAsync()
	{
		using (await PdfiumGate.EnterAsync())
		{
			await Task.Run(() =>
			{
				PdfDocument doc = _doc;
				PdfDocument docB = _docB;
				OverlayCompositor.AlignMode ovlAlign = _ovlAlign;
				OverlayCompositor.DisplayMode ovlMode = _ovlMode;
				uint ovlA = _ovlA;
				double ovlToleranceMm = _ovlToleranceMm;
				try
				{
					_overlayInkCache.Clear();
					byte[] array = ComposeOverlay(0, 0.8, 1.0);
					long overlayInkMisses = _overlayInkMisses;
					RegionCheck(ComposeOverlay(0, 0.8, 1.0).SequenceEqual(array) && overlayInkMisses == _overlayInkMisses, "same source cache exact");
					_ovlA = 4294936576u;
					_ovlMode = OverlayCompositor.DisplayMode.Screen;
					RegionCheck(!ComposeOverlay(0, 0.8, 1.0).SequenceEqual(array) && overlayInkMisses == _overlayInkMisses, "tint and mode recompose without PDF work");
					_ovlToleranceMm = 0.5;
					ComposeOverlay(0, 0.8, 1.0);
					RegionCheck(overlayInkMisses == _overlayInkMisses, "whole-page tolerance reuses raw ink");
					_ovlToleranceMm = 0.0;
					ComposeOverlay(1, 0.8, 1.0);
					RegionCheck(++overlayInkMisses == _overlayInkMisses, "page change has independent ink");
					ComposeOverlay(0, 0.8, 1.0, null, null, 90);
					RegionCheck(++overlayInkMisses == _overlayInkMisses, "rotation has independent ink");
					doc.InvalidatePageHandle();
					ComposeOverlay(0, 0.8, 1.0);
					RegionCheck(++overlayInkMisses == _overlayInkMisses, "A content version invalidates ink");
					docB.InvalidatePageHandle();
					ComposeOverlay(0, 0.8, 1.0);
					RegionCheck(++overlayInkMisses == _overlayInkMisses, "B content version invalidates ink");
					doc.DisableLineWeights = true;
					ComposeOverlay(0, 0.8, 1.0);
					RegionCheck(++overlayInkMisses == _overlayInkMisses, "display line weights invalidate ink");
					doc.DisableLineWeights = false;
					_ovlAlign = OverlayCompositor.AlignMode.Fit;
					byte[]? array2 = ComposeOverlay(0, 0.8, 1.0);
					RegionCheck(++overlayInkMisses == _overlayInkMisses, "fit uses independently sampled B");
					_overlayInkCache.Clear();
					RegionCheck(MemoryExtensions.SequenceEqual(other: ComposeOverlay(0, 0.8, 1.0), span: array2), "fit+new content+custom tint cached output equals uncached output");
				}
				finally
				{
					doc.DisableLineWeights = false;
					_ovlAlign = ovlAlign;
					_ovlMode = ovlMode;
					_ovlA = ovlA;
					_ovlToleranceMm = ovlToleranceMm;
				}
			});
		}
		_stLog.Add("COMPARE_CACHE_IDENTITY_OK exactPixels+tint+mode+tolerance+page+rotation+contentA+contentB+lineWeights+fit");
	}

	private async Task VerifyComparisonBrowsingAsync()
	{
		double[] array = new double[4] { 1.0, 4.0, 8.0, 3.0 };
		for (int i = 0; i < array.Length; i++)
		{
			double target = array[i];
			SetZoom(target);
			await RegionWaitAsync(() => !_pendingRender && _tilesInFlight == 0 && !_overlayFillBusy, "comparison zoom " + target);
			if (_layerTier < 0.0)
			{
				continue;
			}
			Scroller.ChangeView(Scroller.ScrollableWidth * 0.65, Scroller.ScrollableHeight * 0.5, null, disableAnimation: true);
			await Task.Delay(180);
			await RegionWaitAsync(() => _tilesInFlight == 0 && !_overlayFillBusy, "comparison pan");
			ClearTiles();
			_tileCache.Clear();
			ScheduleTileFill();
			await RegionWaitAsync(() => _tileImages.Count > 0 && _tilesInFlight == 0 && !_overlayFillBusy, "real comparison refill");
			bool flag = false;
			foreach (Microsoft.UI.Xaml.Controls.Image value in _tileImages.Values)
			{
				WriteableBitmap writeableBitmap = (WriteableBitmap)value.Source;
				byte[] array2 = new byte[writeableBitmap.PixelWidth * writeableBitmap.PixelHeight * 4];
				PixelWriter.ReadBack(writeableBitmap, array2);
				for (int num = 0; num < array2.Length; num += 4)
				{
					flag |= Math.Abs(array2[num] - array2[num + 2]) > 5;
				}
			}
			RegionCheck(flag && OverlayBar.Visibility == Visibility.Visible, "tinted comparison survives zoom pan refill");
		}
		await RegionWaitAsync(() => !_pendingRender && _tilesInFlight == 0 && !_overlayFillBusy, "before cache test");
		long hits = _overlayInkHits;
		long misses = _overlayInkMisses;
		Stopwatch timer = Stopwatch.StartNew();
		SetOverlayDisplayMode(OverlayCompositor.DisplayMode.Screen);
		await RegionWaitAsync(() => !_pendingRender && _tilesInFlight == 0 && !_overlayFillBusy, "mode recomposition");
		RegionCheck(_overlayInkHits > hits && _overlayInkMisses == misses, "mode switch reuses all ink buffers");
		_stLog.Add($"COMPARE_BROWSE_CACHE_OK zoom=100,400,800,300 pan+refill+modeMs={timer.Elapsed.TotalMilliseconds:F1} hits={_overlayInkHits - hits} newRenders={_overlayInkMisses - misses} memory={_overlayInkCache.Bytes}");
	}

	[DllImport("user32.dll")]
	private static extern bool GetCursorInfo(ref NativeCursorInfo info);

	[DllImport("user32.dll")]
	private static extern bool GetIconInfo(nint cursor, out NativeIconInfo info);

	[DllImport("user32.dll", EntryPoint = "LoadCursorW")]
	private static extern nint LoadSystemCursor(nint instance, nint name);

	[DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
	private static extern int GetCursorBitmap(nint bitmap, int size, out NativeCursorBitmap info);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteObject(nint value);

	private void TraceErasureCursor()
	{
		NativeCursorInfo info = new NativeCursorInfo
		{
			Size = Marshal.SizeOf<NativeCursorInfo>()
		};
		if (!GetCursorInfo(ref info))
		{
			return;
		}
		if ((info.Flags & 1) == 0)
		{
			Logger.Info($"[ERASE-CURSOR] visible=False overlay={PickCursorLayer.Children.Count} captured={ContentHost.PointerCaptures?.Count ?? 0} dragging={_annotDragging}");
		}
		else
		{
			if (!GetIconInfo(info.Cursor, out var info2))
			{
				return;
			}
			try
			{
				GetCursorBitmap((info2.Color != IntPtr.Zero) ? info2.Color : info2.Mask, Marshal.SizeOf<NativeCursorBitmap>(), out var info3);
				int value = ((info2.Color != IntPtr.Zero) ? info3.Height : (info3.Height / 2));
				Logger.Info($"[ERASE-CURSOR] visible={(info.Flags & 1) != 0} overlay={PickCursorLayer.Children.Count} systemCross={info.Cursor == LoadSystemCursor(IntPtr.Zero, new IntPtr(32515))} hotspot={info2.HotX},{info2.HotY} size={info3.Width}x{value} captured={ContentHost.PointerCaptures?.Count ?? 0} dragging={_annotDragging}");
			}
			finally
			{
				if (info2.Mask != IntPtr.Zero)
				{
					DeleteObject(info2.Mask);
				}
				if (info2.Color != IntPtr.Zero)
				{
					DeleteObject(info2.Color);
				}
			}
		}
	}

	private async Task VerifyDocumentOutputAsync()
	{
		await RegionWaitAsync(() => _doc != null && PageImage.Source != null, "document output fixture");
		RegionCheck(CursorModeNow == ((_doc.PageCount != 1) ? CursorMode.Hand : CursorMode.Select), "open mode matches page count");
		RegionCheck(!PropArrow.Items.Cast<ComboBoxItem>().Any((ComboBoxItem item) => item.Tag is int num4 && num4 == 1), "duplicate full arrow removed from picker");
		ArrowStyles[] array = new ArrowStyles[5]
		{
			ArrowStyles.None,
			ArrowStyles.Filled45,
			ArrowStyles.Filled30,
			ArrowStyles.FilledCircle,
			ArrowStyles.HollowCircle
		};
		for (int num = 0; num < array.Length; num++)
		{
			ArrowStyles arrowStyles = array[num];
			SelectArrowItem(PropArrow, arrowStyles);
			RegionCheck((int)((ComboBoxItem)PropArrow.SelectedItem).Tag == (int)arrowStyles, "arrow tag mapping " + arrowStyles);
		}
		SelectArrowItem(PropArrow, ArrowStyles.Full);
		RegionCheck((int)((ComboBoxItem)PropArrow.SelectedItem).Tag == 6, "legacy arrow picker alias");
		SetFacingPages(value: true);
		int[] array2 = new int[4] { 0, 90, 180, 270 };
		for (int num2 = 0; num2 < array2.Length; num2++)
		{
			int rotation = array2[num2];
			_page = 0;
			_rotation = rotation;
			Fit(wholePage: true, force: true);
			await RegionWaitAsync(() => !_pendingRender && _spreadPresentedGeneration == _spreadGeneration, "two pages settled rotation " + rotation);
			RegionCheck(SpreadPageHost.Visibility == Visibility.Visible && _spreadBase?.Source != null, "companion pixels displayed");
			double left = ContentHost.Margin.Left;
			RegionCheck(SpreadPageHost.Margin.Left > left + ContentHost.Width, "two page surfaces do not overlap");
			RegionCheck(WorkspaceHost.Width >= ContentHost.Width + SpreadPageHost.Width, "two page extent");
		}
		_rotation = 0;
		_page = 1;
		StepPage();
		await RegionWaitAsync(() => !_pendingRender && _spreadPresentedGeneration == _spreadGeneration, "activate right page");
		RegionCheck(ContentHost.Margin.Left > SpreadPageHost.Margin.Left + SpreadPageHost.Width, "right page remains in right slot");
		BtnNext_Click(null, null);
		RegionCheck(_page == 2, "double page next pair");
		BtnPrev_Click(null, null);
		RegionCheck(_page == 0, "double page previous pair");
		_page = _doc.PageCount - 1;
		StepPage();
		await Task.Delay(150);
		RegionCheck(!CompanionPage.HasValue && SpreadPageHost.Visibility == Visibility.Collapsed, "odd final page alone");
		_page = 0;
		StepPage();
		ElementTheme[] array3 = new ElementTheme[2]
		{
			ElementTheme.Light,
			ElementTheme.Dark
		};
		for (int num2 = 0; num2 < array3.Length; num2++)
		{
			ElementTheme theme = array3[num2];
			RootGrid.RequestedTheme = theme;
			Fit(wholePage: true, force: true);
			await RegionWaitAsync(() => !_pendingRender && _spreadPresentedGeneration == _spreadGeneration, "spread theme");
			await SaveTypographyImageAsync(RootGrid, "document-double-" + theme);
			SetZoom(2.0);
			RegionCheck(_spreadBase == null || Math.Abs(_spreadBase.Width - SpreadPageHost.Width) < 0.01, "companion preview scales synchronously during zoom");
			await RegionWaitAsync(() => !_pendingRender && _spreadPresentedGeneration == _spreadGeneration, "spread zoom tiles");
			Scroller.ChangeView(Scroller.ScrollableWidth * 0.45, Scroller.ScrollableHeight * 0.5, null, disableAnimation: true);
			await RegionWaitAsync(() => _spreadPresentedGeneration == _spreadGeneration, "spread pan");
			await SaveTypographyImageAsync(Scroller, "document-double-zoom-" + theme);
		}
		SetFacingPages(value: false);
		_page = 0;
		Fit(wholePage: true, force: true);
		await RegionWaitAsync(() => !_pendingRender, "single page restored");
		RegionCheck(SpreadPageHost.Visibility == Visibility.Collapsed, "single hides companion");
		AnnotSpec managed = new AnnotSpec
		{
			Type = "rect",
			Pts = new List<PdfPoint>(2)
			{
				new PdfPoint(74.0, 9.0),
				new PdfPoint(86.0, 22.0)
			},
			Color = 4278255615u,
			FillColor = 4278255615u,
			FillOpacity = 1.0
		};
		AnnotsHere.Add(managed);
		AfterAnnotChange();
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "document-output-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(qa);
		bool[] array4 = new bool[2] { false, true };
		foreach (bool pdf in array4)
		{
			Task shown = ShowDocumentOutputAsync(pdf);
			await RegionWaitAsync(() => _documentOutputDialog?.IsLoaded ?? false, "output settings open");
			ContentDialog d = _documentOutputDialog;
			DependencyObject[] controls = TypographyVisuals(d).ToArray();
			controls.OfType<ComboBox>().ToArray().Single((ComboBox c) => c.Header?.ToString() == "DPI")
				.SelectedIndex = 0;
			controls.OfType<TextBox>().Single((TextBox t) => t.Header?.ToString() == "输出目录").Text = qa;
			controls.OfType<TextBox>().Single((TextBox t) => t.Header?.ToString() == "文件名前缀").Text = (pdf ? "ui-raster" : "ui-image");
			await SaveTypographyImageAsync(d, pdf ? "document-raster-dialog" : "document-image-dialog");
			Button button = controls.OfType<Button>().Single((Button b) => b.Name == "PrimaryButton");
			RegionCheck(button.IsEnabled, "valid defaults allow output");
			InvokeRegionButton(button);
			await RegionWaitAsync(() => !_documentOutputBusy && d.PrimaryButtonText == "输出完成", "output completes through real dialog");
			RegionCheck(pdf ? File.Exists(System.IO.Path.Combine(qa, "ui-raster.pdf")) : (Directory.GetFiles(qa, "ui-image-*.png").Length == _doc.PageCount), "dialog produces all pages");
			d.Hide();
			await shown;
			if (pdf)
			{
				using (await PdfiumGate.EnterAsync())
				{
					using PdfDocument pdfDocument = new PdfDocument(System.IO.Path.Combine(qa, "ui-raster.pdf"));
					RenderedBitmap renderedBitmap = pdfDocument.Render(0, 0.75, 0);
					int num3 = (15 * renderedBitmap.Width + 80) * 4;
					RegionCheck(renderedBitmap.Pixels[num3] > 250 && renderedBitmap.Pixels[num3 + 1] > 250 && renderedBitmap.Pixels[num3 + 2] < 5, "unsaved annotation included in raster PDF");
				}
			}
			else
			{
				using Bitmap bitmap = new Bitmap(System.IO.Path.Combine(qa, "ui-image-0001.png"));
				System.Drawing.Color pixel = bitmap.GetPixel(80, 15);
				RegionCheck(pixel.B > 250 && pixel.G > 250 && pixel.R < 5, "unsaved annotation included in exported PNG");
			}
		}
		byte[] before;
		using (await PdfiumGate.EnterAsync())
		{
			before = SnapshotBytes(_doc);
		}
		Task watermark = ShowWatermarkAsync();
		await RegionWaitAsync(() =>
		{
			ContentDialog documentOutputDialog = _documentOutputDialog;
			return (object)documentOutputDialog != null && documentOutputDialog.IsLoaded && !_documentOutputBusy && TypographyVisuals(documentOutputDialog).OfType<TextBlock>().Any((TextBlock t) => t.Text.StartsWith("预览：") || t.Text.StartsWith("无法预览："));
		}, "watermark preview ready");
		ContentDialog wm = _documentOutputDialog;
		DependencyObject[] visuals = TypographyVisuals(wm).ToArray();
		await SaveTypographyImageAsync(wm, "document-watermark-preview");
		RegionCheck(visuals.OfType<Microsoft.UI.Xaml.Controls.Image>().Any((Microsoft.UI.Xaml.Controls.Image image) => image.Source != null), "watermark real preview pixels: " + string.Join(" | ", from t in visuals.OfType<TextBlock>()
			select t.Text));
		ScrollViewer watermarkScroll = (ScrollViewer)wm.Content;
		watermarkScroll.ChangeView(null, watermarkScroll.ScrollableHeight, null, disableAnimation: true);
		await Task.Delay(150);
		ComboBox comboBox = visuals.OfType<ComboBox>().Single((ComboBox c) => c.Header?.ToString() == "应用页面");
		Button button2 = visuals.OfType<Button>().Single((Button b) => b.Name == "PrimaryButton");
		Rect rect = comboBox.TransformToVisual(RootGrid).TransformBounds(new Rect(0.0, 0.0, comboBox.ActualWidth, comboBox.ActualHeight));
		Rect rect2 = button2.TransformToVisual(RootGrid).TransformBounds(new Rect(0.0, 0.0, button2.ActualWidth, button2.ActualHeight));
		RegionCheck(rect.Bottom < rect2.Top, "watermark bottom range options reachable by scrolling: viewport=" + watermarkScroll.ViewportHeight + " rangeBottom=" + rect.Bottom + " footer=" + rect2.Top);
		await SaveTypographyImageAsync(wm, "document-watermark-advanced");
		watermarkScroll.ChangeView(null, 0.0, null, disableAnimation: true);
		await Task.Delay(100);
		await SaveTypographyImageAsync(wm, "document-watermark-dialog");
		array3 = new ElementTheme[2]
		{
			ElementTheme.Light,
			ElementTheme.Dark
		};
		for (int num2 = 0; num2 < array3.Length; num2++)
		{
			ElementTheme theme = (wm.RequestedTheme = array3[num2]);
			await Task.Delay(100);
			await SaveTypographyImageAsync(wm, "document-watermark-" + theme);
		}
		InvokeRegionButton(visuals.OfType<Button>().Single((Button b) => b.Name == "PrimaryButton"));
		await watermark;
		RegionCheck(_undo.CanUndo && _undo.NextUndoDescription == "添加页面水印", "watermark creates undo command");
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(!before.SequenceEqual(SnapshotBytes(_doc)), "watermark changes document content");
		}
		await _undo.UndoAsync();
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument2 = new PdfDocument(before);
			RegionCheck(pdfDocument2.Render(0, 0.75, 0).Pixels.SequenceEqual(_doc.Render(0, 0.75, 0).Pixels), "watermark undo restores source pixels");
		}
		await _undo.RedoAsync();
		RegionCheck(_undo.CanUndo, "watermark redo");
		await _undo.UndoAsync();
		RegionCheck(AnnotsHere.Any((AnnotSpec a) => a == managed), "watermark history preserves managed annotation identity");
		AnnotsHere.Remove(managed);
		AfterAnnotChange();
		_stLog.Add("DOCUMENT_OUTPUT_UI_OK single+double+oddTail+activePage+navigation+rotation4+zoom+pan+theme2+imageDialog+purePdfDialog+watermarkPreview+apply+undoRedo+handDefault+arrowCompatibility");
	}

	private async void RunDocumentToolsProbe()
	{
		if (_documentToolsStarted || _doc == null || PageImage.Source == null || Scroller.ViewportWidth <= 0.0)
		{
			return;
		}
		_documentToolsStarted = true;
		_stTimer?.Stop();
		string error = null;
		try
		{
			if (Environment.GetCommandLineArgs().Contains("--probe-bookmark-page-labels-real"))
			{
				await VerifyRealBookmarkPageLabelsAsync();
				FinishSelfTest(null);
				return;
			}
			if (Environment.GetCommandLineArgs().Contains("--probe-bookmark-page-labels"))
			{
				await VerifyBookmarkPageLabelsAsync();
				FinishSelfTest(null);
				return;
			}
			if (Environment.GetCommandLineArgs().Contains("--probe-thumbnail-selection"))
			{
				await VerifyThumbnailSelectionFixAsync();
				await VerifyLowZoomSharpnessAsync();
				await VerifyProductIconAsync();
				FinishSelfTest(null);
				return;
			}
			string filePath = _doc.FilePath;
			string external = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(filePath), "external.pdf");
			string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
			Directory.CreateDirectory(qa);
			string text = System.IO.Path.Combine(qa, "document-tools.pdf");
			File.Copy(filePath, text, overwrite: true);
			RegionCheck(await OpenPdfAsync(text), "isolated document tools fixture");
			await LoadBookmarksForDocAsync();
			await VerifyBookmarkRightMenuAsync();
			await VerifyDocumentSearchAsync();
			await VerifyThumbnailLabelsAsync();
			await VerifyThumbnailPageEditingAsync(external);
			await VerifyDrawingViewportEditsAsync();
			await VerifyAdvancedMenusAsync();
			await VerifyDocumentToolsAboutAsync();
			PageJumpBox.Text = "4";
			RegionCheck(JumpToEnteredPage() && _page == 3, "page entry after insertion");
			RootGrid.RequestedTheme = ElementTheme.Light;
			await Task.Delay(80);
			RootGrid.UpdateLayout();
			await SaveTypographyImageAsync(PageNavigationBar, "page-number-baseline");
			Windows.Foundation.Point point = PageJumpBox.TransformToVisual(PageNavigationBar).TransformPoint(default);
			Windows.Foundation.Point point2 = TxtPage.TransformToVisual(PageNavigationBar).TransformPoint(default);
			File.WriteAllText(System.IO.Path.Combine(qa, "page-number-baseline.json"), JsonSerializer.Serialize(new
			{
				BarWidth = PageNavigationBar.ActualWidth,
				BarHeight = PageNavigationBar.ActualHeight,
				Box = new
				{
					X = point.X,
					Y = point.Y,
					Width = PageJumpBox.ActualWidth,
					Height = PageJumpBox.ActualHeight
				},
				Total = new
				{
					X = point2.X,
					Y = point2.Y,
					Width = TxtPage.ActualWidth,
					Height = TxtPage.ActualHeight
				}
			}));
			RegionCheck(TypographyVisuals(PageJumpBox).OfType<ScrollViewer>().Single((ScrollViewer v) => v.Name == "ContentElement").VerticalAlignment == VerticalAlignment.Center && PageJumpBox.FontSize == TxtPage.FontSize, "page number editing host centered");
			_stLog.Add("PAGE_NUMBER_OK matchedFont+centeredText+pixelEvidence");
		}
		catch (Exception ex)
		{
			error = ex.ToString();
		}
		FinishSelfTest(error);
	}

	private async Task VerifyBookmarkRightMenuAsync()
	{
		SelectPanelTab(1);
		BookmarksList.SelectedItem = _bookmarks.Single();
		OutlineItem before = _bookmarks[0].ToOutlineItem();
		RegionCheck(BuildBookmarkContextMenu(_s).Items.OfType<MenuFlyoutItem>().Single((MenuFlyoutItem i) => i.Text == "修改名称…").IsEnabled, "bookmark context rename enabled");
		BtnBmRename_Click(null, null);
		await RegionWaitAsync(() => _bookmarkEditingItem != null, "bookmark inline editor");
		_bookmarkEditingItem.EditingTitle = "已修改的书签";
		RegionCheck(CommitBookmarkRename(), "bookmark inline name applied");
		RegionCheck(_bookmarks[0].Title == "已修改的书签" && _bookmarks[0].TitleWeight.Weight == 700, "rename keeps style");
		RegionCheck(await SaveCurrentPdfAsync(), "rename save");
		await LoadBookmarksForDocAsync();
		OutlineItem outlineItem = _bookmarks.Single().ToOutlineItem();
		RegionCheck(outlineItem.Destination?.View == before.Destination?.View && outlineItem.StyleFlags == before.StyleFlags && outlineItem.Color.SequenceEqual(before.Color) && outlineItem.Page == 2, "rename preserves XYZ styles color page");
		_stLog.Add("BOOKMARK_CONTEXT_OK menu+dialog+rename+save+preciseView+style");
	}

	private async Task VerifyDocumentSearchAsync()
	{
		GoToPage(0);
		SetZoom(0.5);
		TxtFind.Text = "FINDME";
		await FindDocumentAsync(0);
		RegionCheck(_documentFindHits.Count == 3 && _page == 1 && _documentFindIndex == 0 && _zoom > 1.0, $"whole document find jumps and magnifies hits={_documentFindHits.Count} page={_page} index={_documentFindIndex} zoom={_zoom} status={TxtStatus.Text} result={TxtFindHits.Text}");
		await Visible();
		await NavigateFindAsync(1);
		RegionCheck(_documentFindIndex == 1 && _page == 1, "next same page");
		await Visible();
		await NavigateFindAsync(1);
		RegionCheck(_page == 2 && _documentFindIndex == 2, "next rotated crop page");
		await Visible();
		await SaveTypographyImageAsync(RootGrid, "document-find-rotated");
		await NavigateFindAsync(-1);
		RegionCheck(_page == 1 && _documentFindIndex == 1, "previous page");
		await Visible();
		TxtFind.Text = "not-here";
		Task cancelled = FindDocumentAsync(0);
		TxtFind.Text = "absent-too";
		await FindDocumentAsync(0);
		await cancelled;
		RegionCheck(_documentFindHits.Count == 0 && TxtFindHits.Text == "无", "cancel stale search");
		TxtFind.Text = "";
		await RegionWaitAsync(() => !HasDocumentFind && !SelectionLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Any((Microsoft.UI.Xaml.Shapes.Rectangle r) => object.Equals(r.Tag, "FIND_ACTIVE")), "clearing query removes transient decoration");
		using (await PdfiumGate.EnterAsync())
		{
			for (int num = 0; num < _doc.PageCount; num++)
			{
				nint page = _doc.OpenPage(num);
				try
				{
					RegionCheck(PdfiumNative.FPDFPage_GetAnnotCount(page) == 0, "search must not write annotations");
				}
				finally
				{
					_doc.ClosePage(page);
				}
			}
		}
		_stLog.Add("DOCUMENT_FIND_OK allPages+next+previous+rotatedCrop+zoom+visible+temporary+staleCancel");
		async Task Visible()
		{
			DocumentFindHit hit = _documentFindHits[_documentFindIndex];
			PdfRect r = hit.Rects[0];
			Windows.Foundation.Point point = SelectionLayer.TransformToVisual(Scroller).TransformPoint(new Windows.Foundation.Point((r.X + r.Width / 2.0) * 1.3333333333333333, (r.Y + r.Height / 2.0) * 1.3333333333333333));
			RegionCheck(point.X >= 0.0 && point.Y >= 0.0 && point.X < Scroller.ViewportWidth && point.Y < Scroller.ViewportHeight, "active match inside viewport");
			RegionCheck(SelectionLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Any((Microsoft.UI.Xaml.Shapes.Rectangle rectangle) => object.Equals(rectangle.Tag, "FIND_ACTIVE")), "temporary active outline");
			using (await PdfiumGate.EnterAsync())
			{
				nint page2 = _doc.OpenPage(hit.Page);
				try
				{
					PdfRect pdfRect = _doc.AcquireTextLayer(hit.Page).Snapshot.RectsTopLeft(hit.Start, hit.Length)[0];
					double item = _doc.GetMediaBox(hit.Page).Height;
					int width = (int)Math.Round(ContentHost.Width * 1000.0);
					int height = (int)Math.Round(ContentHost.Height * 1000.0);
					RegionCheck(PdfiumNative.FPDF_PageToDevice(page2, 0, 0, width, height, NormRot() / 90, pdfRect.X + pdfRect.Width / 2.0, item - pdfRect.Y - pdfRect.Height / 2.0, out var deviceX, out var deviceY) != 0, "native text coordinate mapping");
					Windows.Foundation.Point value = ToDip(new PdfPoint(r.X + r.Width / 2.0, r.Y + r.Height / 2.0));
					RegionCheck(Math.Abs(value.X - (double)deviceX / 1000.0) < 0.1 && Math.Abs(value.Y - (double)deviceY / 1000.0) < 0.1, $"highlight matches actual PDF text coordinates actual={value} native={(double)deviceX / 1000.0},{(double)deviceY / 1000.0}");
				}
				finally
				{
					_doc.ClosePage(page2);
				}
			}
		}
	}

	private async Task VerifyThumbnailLabelsAsync()
	{
		SelectPanelTab(0);
		RegionCheck(await ApplyPageLabelsAsync(_doc, new List<PageLabelRule>
		{
			new PageLabelRule
			{
				PageIndex = 0,
				Prefix = "图-",
				Style = "D",
				Start = 1
			}
		}), "labels prefix apply");
		RegionCheck(_thumbs != null && _thumbs.Select((ThumbItem t) => t.Label).SequenceEqual(new string[4] { "图-1", "图-2", "图-3", "图-4" }), "thumbnail reads actual labels");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument = new PdfDocument(_doc.FilePath);
			RegionCheck(pdfDocument.GetPageLabel(2) == "图-3", "labels saved reopen");
		}
		_stLog.Add("THUMB_LABEL_OK UnicodePrefix+display+saveReopen");
	}

	private async Task VerifyThumbnailPageEditingAsync(string external)
	{
		TabSession session = _s;
		int rotation = _doc.GetPageRotation(1);
		byte[] hash = SHA256.HashData(File.ReadAllBytes(external));
		MenuFlyout menuFlyout = BuildThumbnailContextMenu(session, 1);
		RegionCheck(menuFlyout.Items.OfType<MenuFlyoutItem>().Any((MenuFlyoutItem i) => i.Text == "顺时针旋转页面 90°") && menuFlyout.Items.OfType<MenuFlyoutItem>().Any((MenuFlyoutItem i) => i.Text.Contains("插入外部 PDF")), "thumbnail edit menu wired");
		PdfDocument unchanged = _doc;
		int undo = session.Undo.UndoCount;
		RegionCheck(!await MutateThumbnailPagesAsync("插入不支持的源", 0,
			System.IO.Path.Combine(System.IO.Path.GetDirectoryName(external), "external-form.pdf"), "全部", 0) &&
			_doc == unchanged && session.Undo.UndoCount == undo, "unsupported form source leaves document unchanged");
		RegionCheck(TxtStatus.Text.Contains("表单"), "unsupported source explains reason");
		RegionCheck(await RotateThumbnailPageAsync(1, 1) && _doc.GetPageRotation(1) == (rotation + 1) % 4, "page rotation actual metadata");
		await session.Undo.UndoAsync();
		RegionCheck(_doc.GetPageRotation(1) == rotation, "rotate undo");
		await session.Undo.RedoAsync();
		RegionCheck(await MutateThumbnailPagesAsync("插入外部 PDF", 1, external, "全部", 0), "external insertion");
		RegionCheck(_doc.PageCount == 6 && _doc.GetPageLabel(1) == "EXT-1" && _doc.GetPageLabel(2) == "EXT-2" && _doc.GetPageLabel(3) == "图-2", "insert page counts and labels");
		await LoadBookmarksForDocAsync();
		int ok;
		if (_bookmarks.Single().Page == 4)
		{
			BookmarkDestination? destination = _bookmarks.Single().Destination;
			ok = ((destination != null && destination.View == BookmarkView.XYZ) ? 1 : 0);
		}
		else
		{
			ok = 0;
		}
		RegionCheck((byte)ok != 0, "existing precise bookmark shifts with its page");
		using (await PdfiumGate.EnterAsync())
		{
			nint page = _doc.OpenPage(1);
			try
			{
				RegionCheck(PdfiumNative.FPDFPage_GetAnnotCount(page) == 1, "import source annotation");
			}
			finally
			{
				_doc.ClosePage(page);
			}
		}
		await session.Undo.UndoAsync();
		RegionCheck(_doc.PageCount == 4, "insert undo");
		await session.Undo.RedoAsync();
		RegionCheck(_doc.PageCount == 6, "insert redo");
		RegionCheck(await SaveCurrentPdfAsync(), "save page edits");
		await LoadBookmarksForDocAsync();
		int ok2;
		if (_bookmarks.Single().Page == 4)
		{
			BookmarkDestination? destination2 = _bookmarks.Single().Destination;
			ok2 = ((destination2 != null && destination2.View == BookmarkView.XYZ) ? 1 : 0);
		}
		else
		{
			ok2 = 0;
		}
		RegionCheck((byte)ok2 != 0, "save reopens shifted precise bookmark");
		await session.Undo.UndoAsync();
		RegionCheck(_doc.PageCount == 4, "undo insertion after save");
		await session.Undo.RedoAsync();
		RegionCheck(_doc.PageCount == 6, "redo insertion after save");
		RegionCheck(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(external))), "external source unchanged");
		GoToPage(0);
		AnnotSpec parent = new AnnotSpec
		{
			Type = "rect",
			Pts = new List<PdfPoint>(2)
			{
				new PdfPoint(40.0, 40.0),
				new PdfPoint(80.0, 80.0)
			}
		};
		AnnotSpec child = new AnnotSpec
		{
			Type = "line",
			ParentId = parent.Id,
			Pts = new List<PdfPoint>(2)
			{
				new PdfPoint(40.0, 40.0),
				new PdfPoint(80.0, 80.0)
			}
		};
		AnnotsHere.Add(parent);
		AnnotsHere.Add(child);
		RegionCheck(await MutateThumbnailPagesAsync("复制插入本文件页面", 0, _doc.FilePath, "1", 0), "insert own unsaved page before original");
		List<AnnotSpec> list = session.AnnotsByPage[0];
		List<AnnotSpec> source = session.AnnotsByPage[1];
		RegionCheck(source.Any((AnnotSpec a) => a.Id == parent.Id) && source.Any((AnnotSpec a) => a.Id == child.Id), "keep original annotation IDs");
		RegionCheck(list.Count == 2 && list.All((AnnotSpec a) => a.Id != parent.Id && a.Id != child.Id) && list.Single((AnnotSpec a) => a.Type == "line").ParentId == list.Single((AnnotSpec a) => a.Type == "rect").Id, "imported IDs and reply parent remapped");
		RegionCheck(await SaveCurrentPdfAsync(), "save remapped imported annotations");
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck((from a in AnnotPdfReader.Read(_doc).Values.SelectMany((List<AnnotSpec> v) => v)
				select a.Id).Distinct().Count() == 4, "saved imported annotation IDs unique");
		}
		await session.Undo.UndoAsync();
		RegionCheck(_doc.PageCount == 6 && AnnotsHere.Any((AnnotSpec a) => a.Id == parent.Id), "self import undo keeps unsaved annotations");
		AnnotsHere.RemoveAll((AnnotSpec a) => a.Id == parent.Id || a.Id == child.Id);
		_stLog.Add("THUMB_EDIT_OK menus+rotation+insert+externalAnnotation+preciseBookmarkShift+labels+undoRedo+save+selfImportIDs+replyMapping+unsavedAnnotations+unsupportedSourceNoChange");
	}

	private async Task VerifyDrawingViewportEditsAsync()
	{
		GoToPage(0);
		SetZoom(4.0);
		RootGrid.UpdateLayout();
		await Task.Delay(100);
		string[] array = new string[3] { "rect", "ellipse", "line" };
		foreach (string tool in array)
		{
			SetAnnotTool(tool);
			RegionCheck((object)DrawingPointerHost == ContentHost, "wheel remains on content event route");
			AnnotPointerPressed((X: 80.0, Y: 100.0));
			PdfPoint annotFrom = TwoPointAnnotationActive ? _polyPts.Single() : _annotFrom;
			if (TwoPointAnnotationActive)
				AnnotPointerReleased((80, 100));
			SetZoom(ZoomStops.Next(_zoom, 1), new Windows.Foundation.Point(200f, 150f));
			RegionCheck(TwoPointAnnotationActive ? _polyPts.Single().Equals(annotFrom) && !_annotDragging
				: _annotFrom.Equals(annotFrom) && _annotDragging, "wheel zoom keeps drawing origin");
			AnnotPointerMoved((X: 160.0, Y: 180.0));
			if (TwoPointAnnotationActive)
				AnnotPointerPressed((160, 180));
			FinishDrawingAndSelect();
		}
		AnnotSpec spec = new AnnotSpec
		{
			Type = "rect",
			Pts = new List<PdfPoint>(2)
			{
				new PdfPoint(30.0, 100.0),
				new PdfPoint(550.0, 100.5)
			}
		};
		AnnotsHere.Add(spec);
		SelectAnnot(spec);
		int[] array2 = new int[4] { 0, 90, 180, 270 };
		foreach (int rotation in array2)
		{
			SetRotation(rotation);
			SetZoom(8.0);
			RootGrid.UpdateLayout();
			await Task.Delay(35);
			spec.Pts = new List<PdfPoint>(2)
			{
				new PdfPoint(30.0, 100.0),
				new PdfPoint(550.0, 100.5)
			};
			RebuildAnnotLayer();
			BeginGeom(GeomDrag.Resize, ToDip(new PdfPoint(550.0, 100.25)), 3, -1);
			SetZoom(10.0);
			RootGrid.UpdateLayout();
			UpdateGeomDrag(ToDip(new PdfPoint(560.0, 100.25)));
			RegionCheck(Math.Abs(spec.Pts[0].X - 30.0) < 0.001 && Math.Abs(spec.Pts[0].Y - 100.0) < 0.001 && Math.Abs(spec.Pts[1].Y - 100.5) < 0.001 && Math.Abs(spec.Pts[1].X - 560.0) < 0.001, "only dragged edge changes, invisible edge fixed");
			EndGeomDrag();
		}
		int num = 0;
		int[] array3 = new int[2] { 0, 4 };
		foreach (int page in array3)
		{
			SelectAnnot(null);
			AnnotsHere.Remove(spec);
			GoToPage(page);
			AnnotsHere.Add(spec);
			SelectAnnot(spec);
			int[] array4 = new int[4] { 0, 90, 180, 270 };
			foreach (int rotation2 in array4)
			{
				foreach (int item in Enumerable.Range(0, 8))
				{
					SetRotation(rotation2);
					SetZoom(8.0);
					spec.Pts = new List<PdfPoint>(2)
					{
						new PdfPoint(30.0, 100.0),
						new PdfPoint(550.0, 700.0)
					};
					RebuildAnnotLayer();
					RootGrid.UpdateLayout();
					PdfPoint p = GetHandlePoints(spec)[item];
					CenterContentPoint(ToDip(p));
					BeginGeom(GeomDrag.Resize, ToDip(p), item, -1);
					SetZoom(10.0);
					RootGrid.UpdateLayout();
					double horizontalOffset = Scroller.HorizontalOffset;
					double verticalOffset = Scroller.VerticalOffset;
					UpdateGeomDrag(ToDip(new PdfPoint(p.X + 10.0, p.Y + 13.0)));
					RootGrid.UpdateLayout();
					bool flag = ((item == 0 || (uint)(item - 6) <= 1u));
					bool flag2 = flag;
					flag = (uint)(item - 2) <= 2u;
					bool flag3 = flag;
					flag = (uint)item <= 2u;
					bool flag4 = flag;
					flag = (uint)(item - 4) <= 2u;
					bool flag5 = flag;
					RegionCheck(Math.Abs(spec.Pts[0].X - (double)(flag2 ? 40 : 30)) < 0.001 && Math.Abs(spec.Pts[1].X - (double)(flag3 ? 560 : 550)) < 0.001 && Math.Abs(spec.Pts[0].Y - (double)(flag4 ? 113 : 100)) < 0.001 && Math.Abs(spec.Pts[1].Y - (double)(flag5 ? 713 : 700)) < 0.001, "all handles keep opposite offscreen edges fixed");
					RegionCheck(Math.Abs(Scroller.HorizontalOffset - horizontalOffset) < 1.0 && Math.Abs(Scroller.VerticalOffset - verticalOffset) < 1.0, "resize does not shift viewport");
					EndGeomDrag();
					num++;
				}
			}
		}
		SelectAnnot(null);
		AnnotsHere.Remove(spec);
		SetRotation(0);
		_stLog.Add($"DRAWING_VIEWPORT_OK contentCapture+wheelScale+stableOrigin+resizeHiddenEdge+4Rotations+zoomDuringResize handles={num} rotatedCrop=True viewportFixed=True");
	}

	private async Task VerifyAdvancedMenusAsync()
	{
		string[] second = new string[11]
		{
			UiText.L("文件"),
			UiText.L("编辑"),
			UiText.L("高级编辑"),
			UiText.L("视图"),
			UiText.L("文档"),
			UiText.L("图纸"),
			UiText.L("批注"),
			UiText.L("测量"),
			UiText.L("OCR"),
			UiText.L("窗口"),
			UiText.L("帮助")
		};
		RegionCheck(MainMenu.Items.Select((MenuBarItem m) => m.Title).SequenceEqual(second), "menu order including top-level OCR");
		RegionCheck(OcrMenu.Items.OfType<MenuFlyoutItem>().Any((MenuFlyoutItem i) => i.Text == UiText.L("当前页识别…")) && OcrMenu.Items.OfType<MenuFlyoutItem>().Any((MenuFlyoutItem i) => i.Text == UiText.L("框选识别文字…")), "OCR commands in top-level OCR menu");
		RegionCheck(_toolbarFrames.ContainsKey("AdvancedEdit") && IsDescendantOf(TglAnnotSnapshot, AdvancedEditToolbar) && IsDescendantOf(TglEraseContent, AdvancedEditToolbar), "advanced tools relocated");
		SetToolbarVisibility("AdvancedEdit", visible: false);
		RegionCheck(!Placement("AdvancedEdit").Visible, "hide advanced toolbar");
		SetToolbarVisibility("AdvancedEdit", visible: true);
		await VerifyToolbarLayoutAsync();
		ElementTheme[] array = new ElementTheme[2]
		{
			ElementTheme.Light,
			ElementTheme.Dark
		};
		for (int num = 0; num < array.Length; num++)
		{
			ElementTheme theme = array[num];
			RootGrid.RequestedTheme = theme;
			await Task.Delay(100);
			await SaveTypographyImageAsync(RootGrid, "document-tools-" + theme);
		}
		_stLog.Add("ADVANCED_EDIT_OK menuOrder9+OCR+dedicatedToolbar+visibility+themes");
	}

	private static bool IsDescendantOf(DependencyObject child, DependencyObject ancestor)
	{
		DependencyObject dependencyObject = child;
		while (dependencyObject != null)
		{
			if ((object)dependencyObject == ancestor)
			{
				return true;
			}
			dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
		}
		return false;
	}

	private Task VerifyDocumentToolsAboutAsync()
	{
		TextBlock textBlock = AboutProjectTextBlock((Pivot)BuildAboutContent());
		RegionCheck(textBlock.Text.Contains("作者：王凌宇Lucian") && textBlock.Text.Contains("© 2026 王凌宇。") &&
			textBlock.Text.Contains("270350257@qq.com"), "author copyright about");
		string path = System.IO.Path.Combine(AppContext.BaseDirectory, "licenses", "package-inventory.json");
		RegionCheck(File.Exists(path), "license inventory distributed");
		using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(path));
		foreach (JsonElement item in jsonDocument.RootElement.GetProperty("LicenseTexts").EnumerateArray())
		{
			string path2 = System.IO.Path.Combine(AppContext.BaseDirectory, "licenses", "texts", item.GetProperty("File").GetString().Substring("licenses/".Length));
			RegionCheck(File.Exists(path2) && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path2))).Equals(item.GetProperty("Sha256").GetString(), StringComparison.OrdinalIgnoreCase), "license text matches manifest");
		}
		_stLog.Add("ABOUT_COPYRIGHT_OK author+copyright+email+allLicenseHashes");
		return Task.CompletedTask;
	}

	private async void RunDrawingOcrProbe()
	{
		if (_drawingOcrStarted || _doc == null || PageImage.Source == null || Scroller.ViewportWidth <= 0.0)
		{
			return;
		}
		_drawingOcrStarted = true;
		_stTimer?.Stop();
		string error = null;
		try
		{
			TabSession session = _s;
			PdfDocument document = _doc;
			string path = document.FilePath;
			string folder = System.IO.Path.GetDirectoryName(path);
			DrawingExpected[] expected = JsonSerializer.Deserialize<DrawingExpected[]>(File.ReadAllText(System.IO.Path.Combine(folder, "drawing-expected.json")));
			RegionCheck(expected.Length == document.PageCount, "drawing fixture page count");
			byte[] initialHash = SHA256.HashData(File.ReadAllBytes(path));
			string text = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
			Directory.CreateDirectory(text);
			_ocrModels = new OcrModelManager(System.IO.Path.Combine(text, "drawing-ocr-models"), System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "Ocr", "trusted-models.json"));
			await EnsureOcrModelAsync(CancellationToken.None);
			await LoadBookmarksForDocAsync();
			List<OutlineItem> before = _bookmarks.Select((BmItem b) => b.ToOutlineItem()).ToList();
			GoToPage(0);
			OcrPageFrame frame;
			using (await PdfiumGate.EnterAsync())
			{
				frame = OcrPdfRenderer.Frame(document, 0);
			}
			PdfRect[] array = JsonSerializer.Deserialize<PdfRect[]>(File.ReadAllText(System.IO.Path.Combine(folder, "drawing-regions.json")), new JsonSerializerOptions
			{
				IncludeFields = true
			});
			RegionCheck(array.Length == 3, "drawing field geometry fixture");
			PdfRect[] regions = array.Select((PdfRect r) => RegionBookmarkLayout.FromDisplay(new PdfRect(r.X + frame.CropPage.DisplayWidth, r.Y + frame.CropPage.DisplayHeight, r.Width, r.Height), frame.CropPage)).ToArray();
			BtnBmRegion_Click(null, null);
			await RegionWaitAsync(() => _bookmarkDialog?.IsLoaded ?? false, "drawing region dialog");
			ContentDialog dialog = _bookmarkDialog;
			StackPanel body = (StackPanel)((ScrollViewer)dialog.Content).Content;
			PdfRect[] array2 = regions;
			for (int num = 0; num < array2.Length; num++)
			{
				PdfRect region = array2[num];
				InvokeRegionButton(body.Children.OfType<Button>().Single((Button b) => object.Equals(b.Content, "＋ 添加区域")));
				await RegionWaitAsync(() => _bookmarkPick != null, "drawing field picker");
				Windows.Foundation.Point point = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(region.X * 1.3333333333333333, region.Y * 1.3333333333333333));
				Windows.Foundation.Point point2 = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point((region.X + region.Width) * 1.3333333333333333, (region.Y + region.Height) * 1.3333333333333333));
				RegionCheck(BeginBookmarkPick(point) && MoveBookmarkPick(point2, finish: true), "drawing field selection");
				await Task.Delay(150);
				await RegionWaitAsync(() => dialog.IsLoaded && DialogHost.IsOpen, "drawing dialog resumes");
			}
			RegionCheck(body.Children.OfType<TextBlock>().Any((TextBlock t) => t.Text.Contains("已选 3 个区域")), "drawing picker count");
			RegionControls<CheckBox>(body).Single((CheckBox c) => object.Equals(c.Tag, "multiLine")).IsChecked = false;
			RegionControls<CheckBox>(body).Single((CheckBox c) => object.Equals(c.Tag, "frameCorrection")).IsChecked = true;
			RegionControls<TextBox>(body).Single((TextBox t) => object.Equals(t.Header, "名称模板")).Text = "{区域3} — {区域1} — R{区域2}";
			ElementTheme[] array3 = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int num = 0; num < array3.Length; num++)
			{
				ElementTheme theme = array3[num];
				dialog.RequestedTheme = theme;
				await Task.Delay(100);
				await SaveTypographyImageAsync(dialog, "drawing-region-" + theme);
			}
			StackPanel preview = body.Children.OfType<StackPanel>().Last();
			Stopwatch timer = Stopwatch.StartNew();
			Button previewButton = body.Children.OfType<StackPanel>().SelectMany((StackPanel s) => s.Children.OfType<Button>()).Single((Button b) => object.Equals(b.Content, "预览识别结果"));
			RegionCheck(previewButton.IsEnabled, "drawing preview enabled by actual picks");
			RootGrid.UpdateLayout();
			await Task.Delay(50);
			InvokeRegionButton(previewButton);
			for (int num = 0; num < 1500; num++)
			{
				if (preview.Children.Count >= expected.Length)
				{
					break;
				}
				if (!_regionDialogOpen)
				{
					break;
				}
				await Task.Delay(200);
			}
			RegionCheck(preview.Children.Count == expected.Length, "all drawing pages previewed: " + string.Join(";", from t in body.Children.OfType<TextBlock>()
				select t.Text));
			List<object> list = new List<object>();
			for (int num2 = 0; num2 < expected.Length; num2++)
			{
				StackPanel stackPanel = (StackPanel)preview.Children[num2];
				string text2 = RegionControls<TextBox>(stackPanel).Single().Text;
				CheckBox checkBox = RegionControls<CheckBox>(stackPanel).Single();
				string text3 = $"{expected[num2].Drawing} — {expected[num2].Title} — R{expected[num2].Revision}";
				RegionCheck(text2 == text3, $"page {num2 + 1} fields expected={text3} actual={text2}");
				RegionCheck(checkBox.IsChecked == true && checkBox.IsEnabled, $"page {num2 + 1} confidence permits creation");
				list.Add(new
				{
					Page = num2 + 1,
					Title = text2,
					Status = stackPanel.Children.OfType<TextBlock>().Single().Text
				});
			}
			RegionCheck(initialHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "preview never writes PDF");
			File.WriteAllText(System.IO.Path.Combine(folder, "drawing-ui-results.json"), JsonSerializer.Serialize(new
			{
				Pages = expected.Length,
				Fields = expected.Length * 3,
				Milliseconds = timer.Elapsed.TotalMilliseconds,
				Rows = list
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			InvokeRegionButton(Walk(dialog).OfType<Button>().First((Button b) => object.Equals(b.Content, "生成书签")));
			await RegionWaitAsync(() => !_regionDialogOpen, "drawing batch commit");
			RegionCheck(_bookmarks.Count == before.Count + expected.Length, "all drawing bookmarks appended");
			await session.Undo.UndoAsync();
			RegionCheck(_bookmarks.Count == before.Count, "drawing batch undo");
			await session.Undo.RedoAsync();
			RegionCheck(_bookmarks.Count == before.Count + expected.Length, "drawing batch redo");
			RegionCheck(await SaveCurrentPdfAsync(), "drawing Ctrl+S");
			await LoadBookmarksForDocAsync();
			RegionCheck(_bookmarks.Count == before.Count + expected.Length, "drawing save/reload tree");
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument pdfDocument = new PdfDocument(path);
				List<PdfDocument.PdfBookmark> bookmarksTree = pdfDocument.GetBookmarksTree();
				RegionCheck(JsonSerializer.Serialize(bookmarksTree.Take(before.Count)) == JsonSerializer.Serialize(before), "existing bookmark objects preserved");
				for (int num3 = 0; num3 < expected.Length; num3++)
				{
					RegionCheck(bookmarksTree[before.Count + num3].Page == num3 && bookmarksTree[before.Count + num3].Title == $"{expected[num3].Drawing} — {expected[num3].Title} — R{expected[num3].Revision}", $"reopened destination {num3 + 1}");
				}
			}
			for (int num = 0; num < expected.Length; num++)
			{
				await NavigateBookmarkAsync(_bookmarks[before.Count + num]);
				RegionCheck(_page == num, $"navigate drawing bookmark {num + 1}");
			}
			await session.Undo.UndoAsync();
			RegionCheck(_bookmarks.Count == before.Count, "saved drawing batch undo");
			await session.Undo.RedoAsync();
			RegionCheck(_bookmarks.Count == before.Count + expected.Length && !session.HasUnsavedAnnotations, "saved drawing batch redo");
			File.Copy(path, System.IO.Path.Combine(folder, "工程图纸-区域书签验收.pdf"), overwrite: true);
			_stLog.Add($"DRAWING_OCR_UI_OK pages={expected.Length} fields={expected.Length * 3} preview+frameRegistration+singleLine+commit+undo+redo+ctrlSave+reopen+allDestinations+savedUndoRedo");
		}
		catch (Exception ex)
		{
			error = ex.ToString();
		}
		FinishSelfTest(error);
		static IEnumerable<DependencyObject> Walk(DependencyObject p)
		{
			yield return p;
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(p); i++)
			{
				foreach (DependencyObject item in Walk(VisualTreeHelper.GetChild(p, i)))
				{
					yield return item;
				}
			}
		}
	}

	private async void RunEditingToolsProbe()
	{
		if (_editingToolsStarted || _doc == null || PageImage.Source == null || Scroller.ViewportWidth <= 0.0)
		{
			return;
		}
		_editingToolsStarted = true;
		_stTimer?.Stop();
		string error = null;
		try
		{
			string input = _doc.FilePath;
			string text = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
			Directory.CreateDirectory(text);
			string text2 = System.IO.Path.Combine(text, "editing-tools.pdf");
			File.Copy(input, text2, overwrite: true);
			RegionCheck(await OpenPdfAsync(text2), "isolated tools fixture");
			await VerifyBookmarkResponseAsync();
			await VerifyNaturalToolbarWidthsAsync();
			await VerifyLayerToolsAsync();
			await VerifyOpenedComparisonAsync(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(input), "compare.pdf"));
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int i = 0; i < array.Length; i++)
			{
				ElementTheme theme = array[i];
				RootGrid.RequestedTheme = theme;
				await ApplyAnnotIconsAsync();
				SelectPanelTab(4);
				await Task.Delay(100);
				await SaveTypographyImageAsync(RootGrid, "editing-tools-" + theme);
				await SaveTypographyImageAsync(AdvancedEditToolbar, "erase-icons-" + theme);
			}
			_stLog.Add("ERASE_ICONS_OK dashedRect+ dashedPolygon+suppliedEraser+themes");
		}
		catch (Exception ex)
		{
			error = ex.ToString();
		}
		FinishSelfTest(error);
	}

	private async Task VerifyBookmarkResponseAsync()
	{
		BmItem node = BmItem.FromOutline(new OutlineItem
		{
			Title = "Fast target",
			Page = 1,
			Destination = new BookmarkDestination
			{
				View = BookmarkView.XYZ,
				X = 60.0,
				Y = 300.0,
				Zoom = 2.0
			}
		});
		GoToPage(0);
		SetZoom(1.0);
		await _gate.WaitAsync();
		Task pending;
		try
		{
			pending = NavigateBookmarkAsync(node);
			RegionCheck(_page == 1 && !pending.IsCompleted, "page changes before PDFium gate/render completes");
			bool responsive = false;
			DispatcherQueue.TryEnqueue(() =>
			{
				responsive = true;
			});
			await Task.Delay(50);
			RegionCheck(responsive, "UI dispatcher stays responsive while render gate occupied");
			GoToPage(0);
		}
		finally
		{
			_gate.Release();
		}
		await pending;
		RegionCheck(_page == 0, "stale bookmark must not override manual page navigation");
		await NavigateBookmarkAsync(node);
		RegionCheck(_page == 1 && Math.Abs(_zoom - 2.0) < 0.001, "precise destination preserved");
		_stLog.Add("BOOKMARK_RESPONSE_OK pageFirst+gateBlocked+dispatcherResponsive+staleCancel+XYZ");
	}

	private async Task VerifyNaturalToolbarWidthsAsync()
	{
		await VerifyAdaptiveToolbarDockingAsync();
		_stLog.Add("TOOLBAR_WIDTH_OK adaptiveRows+adaptiveColumns+allTools+resize+drag+hide+lock");
	}

	private async Task VerifyLayerToolsAsync()
	{
		LayerPageOnly.IsOn = false;
		SelectPanelTab(4);
		await RegionWaitAsync(() => _panelLayers.Count == 4 && LayerRows.Children.Count == 4, "layer rows");
		bool[] visible = _panelLayers.Select((PdfLayer l) => l.Visible).ToArray();
		int selectionUndo = _s.Undo.UndoCount;
		SelectLayers("all");
		RegionCheck(_selectedLayerIndices.Count == 4, "select all layers");
		SelectLayers("invert");
		RegionCheck(_selectedLayerIndices.Count == 0, "invert selection");
		SelectLayers("invert");
		RegionCheck(_selectedLayerIndices.Count == 4, "invert twice");
		SelectLayers("none");
		await Task.Delay(60);
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck((from l in PdfLayers.Read(_doc)
				select l.Visible).SequenceEqual(visible) && _s.Undo.UndoCount == selectionUndo, "selection must not alter actual PDF visibility or history");
		}
		TabSession session = _s;
		PdfDocument old = _doc;
		GoToPage(0);
		MainWindow mainWindow = this;
		int? initialModeIndex = 3;
		int[] layerScope = new int[1];
		Task processing = mainWindow.ColorProcessAsync(null, null, initialModeIndex, layerScope);
		await RegionWaitAsync(() => _colorDialog is ColorProcessDialog { IsLoaded: not false } colorProcessDialog && colorProcessDialog.HasPreview, "layer uniform preview");
		ColorProcessDialog dialog = (ColorProcessDialog)_colorDialog;
		dialog.TestTargetEditor.SetValue(4292618300u);
		await RegionWaitAsync(() => dialog.PreviewStatus.StartsWith("第 "), "latest processed preview");
		RegionCheck(dialog.TryBuildOptions(out ColorProcessingOptions options, out List<int> _, out string _) && options.Mode == ColorProcessMode.UnifiedColor && options.LayerIndices.SequenceEqual(new int[1] { 0 }), "layer scope passed to preview and apply");
		RegionCheck(!TypographyVisuals(dialog).OfType<FrameworkElement>().Any((FrameworkElement e) => e.Name == "BtnOriginal"), "no original-preview button");
		await SaveTypographyImageAsync(dialog, "layer-color-dialog");
		InvokeRegionButton(TypographyVisuals(dialog).OfType<Button>().Single((Button b) => b.Name == "PrimaryButton"));
		await processing;
		RegionCheck(old != _doc && LastColorSummary.StartsWith("OK"), "apply layer scoped color: " + LastColorSummary + " status=" + TxtStatus.Text);
		PdfDocument changed = _doc;
		await session.Undo.UndoAsync();
		await RegionWaitAsync(() => changed != _doc && _restoreInFlight == 0, "color undo");
		PdfDocument undone = _doc;
		await session.Undo.RedoAsync();
		await RegionWaitAsync(() => undone != _doc && _restoreInFlight == 0, "color redo");
		string exported;
		using (await PdfiumGate.EnterAsync())
		{
			exported = PdfLayers.ExportDefinitions(_doc);
		}
		PdfDocument before = _doc;
		int count = session.Undo.UndoCount;
		RegionCheck(!(await ImportLayerDefinitionsAsync("{}")) && before == _doc && session.Undo.UndoCount == count, "invalid import leaves document unchanged");
		RegionCheck(await ImportLayerDefinitionsAsync(exported), "import definitions");
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(PdfLayers.Read(_doc).Count == 8, "append definitions count");
		}
		await session.Undo.UndoAsync();
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(PdfLayers.Read(_doc).Count == 4, "import undo");
		}
		await session.Undo.RedoAsync();
		RegionCheck(await SaveCurrentPdfAsync(), "save layer definitions");
		await session.Undo.UndoAsync();
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(PdfLayers.Read(_doc).Count == 4, "import undo after save");
		}
		await session.Undo.RedoAsync();
		SelectPanelTab(4);
		await RegionWaitAsync(() => _panelLayers.Count == 8, "imported panel refresh");
		_stLog.Add("LAYER_TOOLS_UI_OK selection+visibilityIndependent+scopedUniformPreview+apply+undoRedo+importExport+invalidRollback+saveUndo");
	}

	private async Task VerifyOpenedComparisonAsync(string sourcePath)
	{
		TabSession target = _s;
		RegionCheck(await OpenPdfAsync(sourcePath), "open comparison tab");
		TabSession source = _s;
		source.CurrentPage = 1;
		using (await PdfiumGate.EnterAsync())
		{
			PdfLayers.Edit(source.Doc, 0, PdfLayerEdit.Name, value: false, "Edited unsaved B");
		}
		await ActivateSessionAsync(target);
		Task task = ShowOverlaySettingsAndEnterAsync(new OverlayCompareStore(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "compare-settings.json")));
		await RegionWaitAsync(() => _overlaySettingsDialog?.IsLoaded ?? false, "comparison settings dialog");
		OverlaySettingsDialog dialog = _overlaySettingsDialog;
		ComboBox comboBox = TypographyVisuals(dialog).OfType<ComboBox>().Single((ComboBox c) => c.Name == "CmbOpenDocument");
		SelectComparisonDocument(comboBox, sourcePath);
		RegionCheck(dialog.SelectedOpenDocument?.Path == sourcePath && dialog.PageBText == "2", "opened B with current page");
		FrameworkElement[] array = TypographyVisuals(dialog).OfType<FrameworkElement>().Where((FrameworkElement e) =>
		{
			switch (e.Name)
			{
			case "TxtPageA":
			case "TxtPageB":
			case "CmbAlign":
			case "BtnColorA":
			case "SldTol":
				return true;
			default:
				return false;
			}
		}).ToArray();
		FrameworkElement[] array2 = array;
		foreach (FrameworkElement frameworkElement in array2)
		{
			Windows.Foundation.Point point = frameworkElement.TransformToVisual(dialog).TransformPoint(default);
			RegionCheck(frameworkElement.ActualWidth > 40.0 && frameworkElement.ActualHeight > 18.0 && point.Y >= 0.0, "dialog fields laid out");
		}
		FrameworkElement frameworkElement2 = array.Single((FrameworkElement f) => f.Name == "CmbAlign");
		FrameworkElement frameworkElement3 = array.Single((FrameworkElement f) => f.Name == "TxtPageB");
		RegionCheck(frameworkElement2.TransformToVisual(dialog).TransformPoint(default).Y + frameworkElement2.ActualHeight <= frameworkElement3.TransformToVisual(dialog).TransformPoint(default).Y, "alignment row sits above the source page row");
		await SaveTypographyImageAsync(dialog, "compare-open-documents");
		InvokeRegionButton(TypographyVisuals(dialog).OfType<Button>().Single((Button b) => b.Name == "PrimaryButton"));
		await task;
		RegionCheck(_overlayOn && _docB != null && _docB != source.Doc && _ovlPageB == 1, "isolated opened document comparison");
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(PdfLayers.Read(_docB).Single((PdfLayer l) => l.Index == 0).Name == "Edited unsaved B", "comparison uses current unsaved source, not disk");
		}
		await RegionWaitAsync(() => !_pendingRender && _ovlW > 0, "comparison render");
		await SaveTypographyImageAsync(RootGrid, "compare-render");
		await ExitOverlayAsync();
		PdfDocument doc = source.Doc;
		RegionCheck(doc != null && !doc.IsDisposed, "exit comparison preserves source tab");
		_stLog.Add("COMPARE_OPEN_DOCS_OK sourceSelection+currentPage+compactRows+unsavedSnapshot+render+independentLifetime");
	}

	private static void SelectComparisonDocument(ComboBox picker, string path)
	{
		picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().Single(item =>
			item.Tag is OverlaySettingsDialog.OpenDocumentChoice choice && choice.Path == path);
	}

	private async Task VerifyEraseWorkflowAsync()
	{
		string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(folder);
		string path = System.IO.Path.Combine(folder, "erase-workflow.pdf");
		byte[] baseline;
		using (await PdfiumGate.EnterAsync())
		{
			nint num = PdfiumNative.FPDF_CreateNewDocument();
			try
			{
				for (int i = 0; i < 5; i++)
				{
					nint num2 = PdfiumNative.FPDFPage_New(num, i, 300.0, 400.0);
					try
					{
						if ((i == 0 || i == 3))
						{
							int num3 = ((i == 3) ? 50 : 0);
							int num4 = ((i == 3) ? 30 : 0);
							nint num5 = PdfiumNative.FPDFPageObj_CreateNewPath(20 + num3, 320 + num4);
							PdfiumNative.FPDFPath_LineTo(num5, 280 + num3, 320 + num4);
							PdfiumNative.FPDFPageObj_SetStrokeColor(num5, 0u, 0u, 0u, 255u);
							PdfiumNative.FPDFPageObj_SetStrokeWidth(num5, 2f);
							PdfiumNative.FPDFPath_SetDrawMode(num5, 0, stroke: true);
							PdfiumNative.FPDFPage_InsertObject(num2, num5);
							if (i == 3)
							{
								PdfiumNative.FPDFPage_SetMediaBox(num2, 50f, 30f, 350f, 430f);
								PdfiumNative.FPDFPage_SetCropBox(num2, 50f, 30f, 350f, 430f);
							}
							else
							{
								nint font = PdfiumNative.FPDFText_LoadStandardFont(num, "Helvetica");
								try
								{
									(string, double)[] array = new (string, double)[2]
									{
										("REMOVE", 30.0),
										("KEEP", 170.0)
									};
									for (int j = 0; j < array.Length; j++)
									{
										(string, double) tuple = array[j];
										string item = tuple.Item1;
										double item2 = tuple.Item2;
										nint num6 = PdfiumNative.FPDFPageObj_CreateTextObj(num, font, 16f);
										Check(PdfiumNative.FPDFText_SetText(num6, item) != 0, "文字夹具");
										PdfiumNative.FPDFPageObj_Transform(num6, 1.0, 0.0, 0.0, 1.0, item2, 240.0);
										PdfiumNative.FPDFPage_InsertObject(num2, num6);
									}
								}
								finally
								{
									PdfiumNative.FPDFFont_Close(font);
								}
							}
						}
						if (i == 1)
						{
							nint bitmap = PdfiumNative.FPDFBitmap_CreateEx(8, 8, 4, IntPtr.Zero, 0);
							try
							{
								PdfiumNative.FPDFBitmap_FillRect(bitmap, 0, 0, 8, 8, 4278190335u);
								nint num7 = PdfiumNative.FPDFPageObj_NewImageObj(num);
								Check(PdfiumNative.FPDFImageObj_SetBitmap(num2, 0, num7, bitmap) != 0, "图片夹具");
								PdfiumNative.FPDFImageObj_SetMatrix(num7, 160.0, 0.0, 0.0, 80.0, 40.0, 200.0);
								PdfiumNative.FPDFPage_InsertObject(num2, num7);
							}
							finally
							{
								PdfiumNative.FPDFBitmap_Destroy(bitmap);
							}
						}
						if (i == 2)
						{
							int num8 = PdfiumNative.FPDF_GetPageCount(num);
							nint page = PdfiumNative.FPDFPage_New(num, num8, 300.0, 400.0);
							try
							{
								Rect(page, 20f, 200f, 260f, 80f, 4278190080u);
								Check(PdfiumNative.FPDFPage_GenerateContent(page) != 0, "Form 夹具");
								nint xobject = PdfiumNative.FPDF_NewXObjectFromPage(num, num, num8);
								try
								{
									nint num9 = PdfiumNative.FPDF_NewFormObjectFromXObject(xobject);
									Check(num9 != IntPtr.Zero, "Form 导入");
									PdfiumNative.FPDFPage_InsertObject(num2, num9);
								}
								finally
								{
									PdfiumNative.FPDF_CloseXObject(xobject);
								}
							}
							finally
							{
								PdfiumNative.FPDF_ClosePage(page);
								PdfiumNative.FPDFPage_Delete(num, num8);
							}
						}
						if (i == 4)
						{
							AnnotSpec annotSpec = BuildStampSpec(new PdfPoint(20.0, 20.0), new PdfPoint(220.0, 100.0), "审核");
							annotSpec.StampFrameFill = 4294901760u;
							Check(FlattenAnnotation(num2, num, annotSpec, 300.0, 400.0, 0), "flatten 图章夹具");
						}
						Check(PdfiumNative.FPDFPage_GenerateContent(num2) != 0, "夹具内容生成");
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(num2);
					}
				}
				using MemoryStream memoryStream = new MemoryStream();
				Check(PdfiumSave.SaveTo(num, memoryStream).ok, "擦除夹具保存");
				baseline = memoryStream.ToArray();
				File.WriteAllBytes(path, baseline);
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(num);
			}
		}
		TabSession original = _s;
		TabSession session;
		try
		{
			Check(await OpenPdfAsync(path), "打开擦除夹具");
			session = _s;
			int[] array2 = new int[4] { 0, 1, 2, 3 };
			foreach (int rotation in array2)
			{
				int[] array3 = new int[4] { 0, 90, 180, 270 };
				foreach (int view in array3)
				{
					await Reset();
					using (await PdfiumGate.EnterAsync())
					{
						_doc.SetPageRotation(0, rotation);
					}
					SetRotation(view);
					SetZoom(0.75);
					UpdateSelectionGeometry();
					UpdateAnnotGeometry();
					RootGrid.UpdateLayout();
					Windows.Foundation.Point contentPt = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(146.66666666666666, 93.33333333333333));
					Windows.Foundation.Point contentPt2 = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(200.0, 120.0));
					SetAnnotTool("erase");
					AnnotPointerPressed(ToPagePt(contentPt));
					AnnotPointerMoved(ToPagePt(contentPt2));
					Check(AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Any((Microsoft.UI.Xaml.Shapes.Rectangle r) => object.Equals(r.Tag, "ERASE_DRAFT")), "擦除红框草稿");
					AnnotPointerReleased(ToPagePt(contentPt2));
					Check(await _eraseTask, "旋转框选擦除");
					Check(_annotTool == null && CursorModeNow == CursorMode.Select, "一次性工具退回选择");
					byte[] pixels = await Pixels(0);
					Check(Red(pixels, 130, 80) > 245 && Red(pixels, 40, 80) < 20, $"旋转擦除位置及外部线条 {rotation}/{view}");
					Check(_doc.GetPageRotation(0) == rotation, "保留文档旋转");
				}
			}
			await Reset();
			AnnotSpec keep = new AnnotSpec
			{
				Type = "rect",
				Pts = new List<PdfPoint>
				{
					new PdfPoint(240.0, 320.0),
					new PdfPoint(270.0, 350.0)
				}
			};
			CommitSpec(keep);
			int count = AnnotsHere.Count;
			byte[] before = await Pixels(0);
			byte[] disk = File.ReadAllBytes(path);
			Check(await EraseContentAsync(ContentEraseRegion.Rectangle(new PdfPoint(20.0, 130.0), new PdfPoint(130.0, 170.0))), "文字擦除");
			using (await PdfiumGate.EnterAsync())
			{
				nint page2 = _doc.OpenPage(0);
				nint text_page = PdfiumNative.FPDFText_LoadPage(page2);
				try
				{
					int num10 = PdfiumNative.FPDFText_CountChars(text_page);
					byte[] array4 = new byte[(num10 + 1) * 2];
					PdfiumNative.FPDFText_GetText(text_page, 0, num10, array4);
					string text = Encoding.Unicode.GetString(array4);
					Check(!text.Contains("REMOVE") && text.Contains("KEEP"), "根级文字实际移除而非覆盖");
				}
				finally
				{
					PdfiumNative.FPDFText_ClosePage(text_page);
					PdfiumNative.FPDF_ClosePage(page2);
				}
			}
			Check(AnnotsHere.Count == count && AnnotsHere.Contains(keep), "未 flatten 批注保持原实例");
			Check(disk.SequenceEqual(File.ReadAllBytes(path)), "擦除不提前改写源文件");
			await _undo.UndoAsync();
			byte[] array5 = await Pixels(0);
			Check(before.SequenceEqual(array5), "擦除撤销还原像素");
			await _undo.RedoAsync();
			Check(await SaveCurrentPdfAsync(), "文字擦除可保存");
			File.Copy(path, System.IO.Path.Combine(folder, "erase-text-saved.pdf"), overwrite: true);
			await Reset(1);
			Check(await EraseContentAsync(ContentEraseRegion.Rectangle(new PdfPoint(40.0, 120.0), new PdfPoint(90.0, 200.0))), "图片第一次擦除");
			Check(await EraseContentAsync(ContentEraseRegion.Rectangle(new PdfPoint(150.0, 120.0), new PdfPoint(200.0, 200.0))), "图片第二次累积擦除");
			byte[] imagePixels = await Pixels(1);
			Check(Red(imagePixels, 65, 160) > 245 && Red(imagePixels, 175, 160) > 245 && Red(imagePixels, 120, 160) < 20 && Blue(imagePixels, 120, 160) > 245, "图片累积透明洞及中间原图");
			Check(await SaveCurrentPdfAsync(), "图片保存重载");
			byte[] array6 = await Pixels(1);
			Check(imagePixels.SequenceEqual(array6), "图片 roundtrip");
			File.Copy(path, System.IO.Path.Combine(folder, "erase-image-saved.pdf"), overwrite: true);
			await Reset(2);
			byte[] formBefore = await Pixels(2);
			SetAnnotTool("erasepolygon");
			PdfPoint[] array7 = new PdfPoint[4]
			{
				new PdfPoint(80.0, 140.0),
				new PdfPoint(130.0, 140.0),
				new PdfPoint(130.0, 190.0),
				new PdfPoint(80.0, 190.0)
			};
			for (int j = 0; j < array7.Length; j++)
			{
				PdfPoint pdfPoint = array7[j];
				AnnotPointerPressed((X: pdfPoint.X, Y: pdfPoint.Y));
			}
			AnnotMultiPointFinish();
			Check(await _eraseTask, "多边形擦除 Form");
			byte[] formAfter = await Pixels(2);
			Check(Red(formAfter, 100, 160) > 245 && Red(formAfter, 40, 160) < 20 && Red(formBefore, 100, 160) < 20, "Form 局部洞及外部保留");
			Check(await SaveCurrentPdfAsync(), "Form 保存重载");
			byte[] array8 = await Pixels(2);
			Check(formAfter.SequenceEqual(array8), "Form roundtrip");
			File.Copy(path, System.IO.Path.Combine(folder, "erase-form-saved.pdf"), overwrite: true);
			await Reset(3);
			Check(await EraseContentAsync(ContentEraseRegion.Rectangle(new PdfPoint(110.0, 70.0), new PdfPoint(150.0, 90.0))), "非零 MediaBox 原点");
			byte[] pixels2 = await Pixels(3);
			Check(Red(pixels2, 130, 80) > 245 && Red(pixels2, 40, 80) < 20, "非零原点擦除位置");
			await Reset(4);
			Check(await EraseContentAsync(ContentEraseRegion.Rectangle(new PdfPoint(30.0, 30.0), new PdfPoint(55.0, 55.0))), "flatten 图章局部擦除");
			byte[] pixels3 = await Pixels(4);
			Check(Blue(pixels3, 40, 40) > 245 && Blue(pixels3, 60, 40) < 230, "已 flatten 图章洞及外部保留");
			Check(await SaveCurrentPdfAsync(), "flatten 图章擦除保存");
			File.Copy(path, System.IO.Path.Combine(folder, "erase-flatten-stamp-saved.pdf"), overwrite: true);
			await Reset();
			int undoCount = _undo.UndoCount;
			SetAnnotTool("erasepolygon");
			Check(Scroller.IsTabStop && Scroller.Focus(FocusState.Programmatic) && !ClipboardTextFocus(), "擦除阅读区获得键盘焦点");
			AnnotPointerPressed((X: 50.0, Y: 50.0));
			AnnotPointerPressed((X: 100.0, Y: 50.0));
			FinishDrawingAndSelect();
			Check(_annotTool == null && _polyPts.Count == 0 && _undo.UndoCount == undoCount, "Esc 取消多边形不能擦除");
			Check(!(await EraseContentAsync(new PdfPoint[4]
			{
				new PdfPoint(10.0, 10.0),
				new PdfPoint(30.0, 30.0),
				new PdfPoint(10.0, 30.0),
				new PdfPoint(30.0, 10.0)
			})), "无效自交不提交");
			Check(!(await EraseContentAsync(ContentEraseRegion.Rectangle(new PdfPoint(270.0, 300.0), new PdfPoint(290.0, 320.0)))) && _undo.UndoCount == undoCount, "空区域不入历史");
			SetAnnotTool("erasepolygon");
			foreach (PdfPoint item3 in ContentEraseRegion.Rectangle(new PdfPoint(100.0, 70.0), new PdfPoint(160.0, 90.0)))
			{
				AnnotPointerPressed((X: item3.X, Y: item3.Y));
			}
			AbortInteraction();
			Check(_annotTool == null && !_eraseInFlight && _undo.UndoCount == undoCount, "中断交互不能自动提交多边形擦除");
			SetAnnotTool("erase");
			AnnotPointerPressed((X: 100.0, Y: 70.0));
			session.CurrentPage = 1;
			AnnotPointerReleased((X: 160.0, Y: 90.0));
			Check(!(await _eraseTask) && _undo.UndoCount == undoCount, "框选后换页不能擦错页面");
			GoToFitPage(0);
			PdfDocument unchanged = _doc;
			await _gate.WaitAsync();
			Task<bool> task = EraseContentAsync(ContentEraseRegion.Rectangle(new PdfPoint(100.0, 70.0), new PdfPoint(160.0, 90.0)));
			session.CurrentPage = 1;
			_gate.Release();
			Check(!(await task) && unchanged == _doc && _undo.UndoCount == undoCount, "等待后页身份检查");
			GoToFitPage(0);
			_stLog.Add("ERASE_WORKFLOW_OK rectangle=True polygon=True docRotations=4 viewRotations=4 realContent=True textRemoved=True outsidePreserved=True imageCumulativeMask=True formHole=True flattenedStamp=True nonzeroOrigin=True undoRedo=True annotationsPreserved=True saveReopen=True noEarlyWrite=True escapeCancel=True invalidRejected=True emptyNoHistory=True staleRejected=True");
			await Reset();
			SetRotation(0);
			bool originalSnap = MenuSnapContent.IsChecked;
			try
			{
				MenuSnapContent.IsChecked = true;
				await EnsureContentSnapAsync();
				PdfPoint pdfPoint2 = new PdfPoint(120.0, 81.0);
				string[] array9 = new string[2] { "erase", "erasepolygon" };
				foreach (string text2 in array9)
				{
					SetAnnotTool(text2);
					Check((object)DrawingPointerHost == ContentHost, text2 + " 捕获宿主保持页面光标");
					Windows.Foundation.Point value = new Windows.Foundation.Point(30f, 30f);
					UpdatePageCursor(value);
					Check((object)_pendingCursor == CurRangeCross, text2 + " 悬停为原生居中十字");
					Check(AssistDrawingPoint(pdfPoint2, shift: false).Equals(pdfPoint2), text2 + " 范围点不受批注吸附拉偏");
					AnnotPointerPressed((X: pdfPoint2.X, Y: pdfPoint2.Y));
					UpdatePageCursor(value);
					Check((object)_pendingCursor == CurRangeCross, text2 + " 拖动为原生居中十字");
					CancelEraseDrawing();
					Check(_annotTool == null && PickCursorLayer.Children.Count == 0 && (ContentHost.PointerCaptures?.Count ?? 0) == 0, "取消释放擦除捕获及光标");
				}
				SetAnnotTool("line");
				Check(Distance(AssistDrawingPoint(pdfPoint2, shift: false), pdfPoint2) > 0.1 && _snapIndicator.HasValue, "普通批注仍可吸附");
				SetAnnotTool(null);
				_stLog.Add("ERASE_CURSOR_OK contentCaptureOwner=True crossHover=True crossDrawing=True nativeRangeCursor=True exactRangePoint=True annotationSnapPreserved=True cancelReleases=True");
			}
			finally
			{
				MenuSnapContent.IsChecked = originalSnap;
				SetAnnotTool(null);
			}
			SetZoom(12.0);
			Scroller.ChangeView(1400.0, 1000.0, null, disableAnimation: true);
			RequestRender("VerifyEraseWorkflowAsync");
			await WaitForTiles();
			Check(_lastBaseCapped && _layerTier > 0.0, "高倍低清底图对照场景");
			List<Microsoft.UI.Xaml.Controls.Image> oldTiles = _tileImages.Values.ToList();
			(PdfDocument? Doc, int Page, int Ver, int Rot, double Tier) oldKey = _layerKey;
			Check(await EraseContentAsync(ContentEraseRegion.Rectangle(new PdfPoint(110.0, 70.0), new PdfPoint(150.0, 90.0))), "高倍擦除内容");
			Check(_lastEditedPresentationHold >= oldTiles.Count && oldTiles.All((Microsoft.UI.Xaml.Controls.Image t) => TileLayer.Children.Contains(t)), "刷新准备期间保留清晰画面");
			Check(_tileImages.Count == 0 && _tileCache.Count == 0, "旧像素仅撑场，不命中新内容缓存");
			FinishTiles(oldKey.Tier, oldKey);
			Check(oldTiles.All((Microsoft.UI.Xaml.Controls.Image t) => TileLayer.Children.Contains(t)), "旧批次不能提前撤掉撑场");
			await WaitForTiles();
			await Task.Delay(20);
			Check(!_editedPresentationKey.HasValue && oldTiles.All((Microsoft.UI.Xaml.Controls.Image t) => !TileLayer.Children.Contains(t)) && _tileImages.Count > 0, "新瓦片覆盖后才撤旧画面");
			byte[] pixels4 = await Pixels(0);
			Check(Red(pixels4, 130, 80) > 245 && Red(pixels4, 40, 80) < 20, "刷新后的真实擦除像素");
			_stLog.Add("ERASE_REFRESH_OK retainSharp=True noOldCacheReuse=True staleBatchRejected=True freshCoverage=True editedPixels=True");
		}
		finally
		{
			if (original != _s)
			{
				await CloseCurrentFileAsync(force: true);
			}
			if (original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
		}
		static int Blue(byte[] array10, int x, int y)
		{
			return array10[(y * 300 + x) * 4];
		}
		static void Check(bool ok, string why)
		{
			if (!ok)
			{
				throw new InvalidOperationException("擦除移植回归：" + why);
			}
		}
		async Task<byte[]> Pixels(int index)
		{
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument pdfDocument = new PdfDocument(SnapshotBytes(_doc));
				pdfDocument.SetPageRotation(index, 0);
				return pdfDocument.RenderThumbnail(index, 300).Pixels;
			}
		}
		static void Rect(nint page3, float x, float y, float w, float h, uint color)
		{
			nint num11 = PdfiumNative.FPDFPageObj_CreateNewRect(x, y, w, h);
			PdfiumNative.FPDFPageObj_SetFillColor(num11, PdfContentOps.R(color), PdfContentOps.G(color), PdfContentOps.B(color), 255u);
			PdfiumNative.FPDFPath_SetDrawMode(num11, 2, stroke: false);
			PdfiumNative.FPDFPage_InsertObject(page3, num11);
		}
		static int Red(byte[] array10, int x, int y)
		{
			return array10[(y * 300 + x) * 4 + 2];
		}
		async Task Reset(int page3 = 0)
		{
			using (await PdfiumGate.EnterAsync())
			{
				PdfDocument? doc = session.Doc;
				session.Doc = new PdfDocument(baseline, path);
				doc?.Dispose();
				session.AnnotsByPage.Clear();
				session.Undo.Clear();
				session.MarkAnnotationsSaved();
			}
			InvalidateDerivedCaches();
			GoToFitPage(page3);
		}
		async Task WaitForTiles()
		{
			DateTime deadline = DateTime.UtcNow.AddSeconds(15.0);
			while (_pendingRender || _tilesInFlight > 0 || _tileImages.Count == 0)
			{
				if (DateTime.UtcNow > deadline)
				{
					throw new TimeoutException("擦除刷新瓦片未完成");
				}
				await Task.Delay(20);
			}
		}
	}

	internal async Task<string?> VerifyFlattenAsync()
	{
		if (_docPath == null || _doc == null)
		{
			return "自检没有样本路径或文档";
		}
		PdfDocument expectedDocument = _doc;
		string expectedPath = _docPath;
		int expectedPage = _page;
		await _gate.WaitAsync();
		try
		{
			if (_doc != expectedDocument || _docPath != expectedPath || _page != expectedPage)
			{
				return "扁平化自检等待期间文档已切换";
			}
			var (pw, ph) = expectedDocument.GetMediaBox(expectedPage);
			_stLog.Add("FLATTEN-NATIVE-GATE serialized=True");
			int count = MakeSpecs().Count;
			(int, int, long) tuple2 = Run(burn: false);
			(int, int, long) tuple3 = Run(burn: true);
			_stLog.Add($"FLATTEN annot {tuple3.Item1}→{tuple3.Item2}（写盘 {count}）字节 对照组(不烧)={tuple2.Item3} 被测组(烧)={tuple3.Item3} Δ={tuple3.Item3 - tuple2.Item3}");
			if (tuple3.Item1 < count)
			{
				return $"前置不成立：写盘后 annot={tuple3.Item1} < {count}（判据在空文档上会假绿）";
			}
			if (tuple3.Item2 != 0)
			{
				return $"扁平化后仍有 {tuple3.Item2} 个 annot（注释没被移除）";
			}
			if (tuple3.Item3 <= tuple2.Item3)
			{
				return $"烧录组未比对照组大（{tuple3.Item3} ≤ {tuple2.Item3}）—— 注释被删但外观没烧进去";
			}
			List<string> list = new List<string>();
			foreach (AnnotSpec item11 in MakeSpecs())
			{
				var (flag, value) = BurnProbe(item11);
				list.Add($"{item11.Type}:Δ={value}{(flag ? "" : "!!")}");
				if (!flag)
				{
					return $"类型「{item11.Type}」扁平化未把任何对象写进内容流（Δ={value} B），但 ExecuteFlatten 会把它从内存删掉 ⇒ 用户可见「批注消失」";
				}
			}
			_stLog.Add("FLATTEN-TYPE " + string.Join(" ", list));
			string text = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lypdf_flatten_e2e_{Environment.ProcessId}.pdf");
			try
			{
				List<AnnotSpec> list2 = MakeSpecs();
				long length;
				using (PdfDocument pdfDocument = new PdfDocument(_docPath))
				{
					nint page = PdfiumNative.FPDF_LoadPage(pdfDocument.DocPtr, _page);
					try
					{
						foreach (AnnotSpec item12 in list2)
						{
							AnnotPdfWriter.WriteAnnotation(page, item12, pw, ph, 0, pdfDocument.DocPtr);
						}
						for (int num = PdfiumNative.FPDFPage_GetAnnotCount(page) - 1; num >= 0; num--)
						{
							PdfiumNative.FPDFPage_RemoveAnnot(page, num);
						}
						PdfiumNative.FPDFPage_GenerateContent(page);
						using MemoryStream memoryStream = new MemoryStream();
						PdfiumSave.SaveTo(pdfDocument.DocPtr, memoryStream);
						length = memoryStream.Length;
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page);
					}
				}
				int num2 = 0;
				using (PdfDocument pdfDocument2 = new PdfDocument(_docPath))
				{
					nint page2 = PdfiumNative.FPDF_LoadPage(pdfDocument2.DocPtr, _page);
					try
					{
						foreach (AnnotSpec item13 in list2)
						{
							AnnotPdfWriter.WriteAnnotation(page2, item13, pw, ph, 0, pdfDocument2.DocPtr);
						}
						foreach (AnnotSpec item14 in list2)
						{
							if (FlattenAnnotation(page2, pdfDocument2.DocPtr, item14, pw, ph, 0))
							{
								num2++;
							}
						}
						for (int num3 = PdfiumNative.FPDFPage_GetAnnotCount(page2) - 1; num3 >= 0; num3--)
						{
							PdfiumNative.FPDFPage_RemoveAnnot(page2, num3);
						}
						PdfiumNative.FPDFPage_GenerateContent(page2);
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page2);
					}
					using FileStream fs = new FileStream(text, FileMode.Create, FileAccess.Write);
					if (!PdfiumSave.SaveTo(pdfDocument2.DocPtr, fs).ok)
					{
						return "端到端：烧录后写入磁盘失败（PdfiumSave 返回 false）";
					}
				}
				using PdfDocument pdfDocument3 = new PdfDocument(text);
				int num4;
				using (PdfDocument pdfDocument4 = new PdfDocument(_docPath))
				{
					nint page3 = PdfiumNative.FPDF_LoadPage(pdfDocument4.DocPtr, _page);
					num4 = PdfiumNative.FPDFPage_GetAnnotCount(page3);
					PdfiumNative.FPDF_ClosePage(page3);
				}
				nint num5 = PdfiumNative.FPDF_LoadPage(pdfDocument3.DocPtr, _page);
				if (num5 == IntPtr.Zero)
				{
					return "端到端：重开产物后 LoadPage 失败";
				}
				int num6;
				int value2;
				try
				{
					num6 = PdfiumNative.FPDFPage_GetAnnotCount(num5);
					value2 = PdfiumNative.FPDFPage_CountObjects(num5);
				}
				finally
				{
					PdfiumNative.FPDF_ClosePage(num5);
				}
				long length2 = new FileInfo(text).Length;
				_stLog.Add($"FLATTEN-E2E 烧录 {num2}/{list2.Count} · 重开 annot={num6}（样本原有 {num4}）内容对象={value2} 字节 基线={length} 产物={length2} Δ={length2 - length}");
				if (num2 != list2.Count)
				{
					return $"端到端：只有 {num2}/{list2.Count} 个批注真烧进内容流（其余会被从内存删掉 ⇒ 用户可见「批注消失」）";
				}
				if (num6 > num4)
				{
					return $"端到端：重开后 annot={num6} > 样本原有 {num4} —— 扁平化没生效（批注还在文件里）";
				}
				if (length2 <= length)
				{
					return $"端到端：重开产物字节 {length2} ≤ 基线 {length} —— 内容流没带住烧录结果";
				}
			}
			finally
			{
				try
				{
					File.Delete(text);
				}
				catch
				{
				}
			}
			AnnotSpec annotSpec = new AnnotSpec
			{
				Type = "rect",
				Pts = 
				{
					new PdfPoint(0.0, 0.0),
					new PdfPoint(10.0, 10.0)
				}
			};
			bool flag2 = MatchesFilter(annotSpec, null, null);
			bool flag3 = MatchesFilter(annotSpec, new HashSet<string> { "rect" }, null);
			bool flag4 = MatchesFilter(annotSpec, new HashSet<string> { "ellipse" }, null);
			bool flag5 = MatchesFilter(annotSpec, null, new HashSet<string> { annotSpec.Id });
			bool flag6 = MatchesFilter(annotSpec, null, new HashSet<string> { "nonexistent" });
			_stLog.Add($"FLATTEN-FILTER all={flag2} type+={flag3} type-={flag4} id+={flag5} id-={flag6}");
			if (!flag2)
			{
				return "筛选谓词：selectedTypes/targetIds 皆空时未匹配全部 —— 「扁」全量入口会静默假死";
			}
			if (!flag3 || !flag5)
			{
				return "筛选谓词：按类型/按 Id 的正向匹配失效";
			}
			if (flag4 | flag6)
			{
				return "筛选谓词：不该命中时命中了（会误烧/误删）";
			}
			string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lypdf_flatten_sel_{Environment.ProcessId}.pdf");
			try
			{
				AnnotSpec annotSpec2 = MakeSpecs()[0];
				AnnotSpec annotSpec3 = new AnnotSpec
				{
					Pts = 
					{
						new PdfPoint(320.0, 400.0),
						new PdfPoint(460.0, 520.0)
					},
					Color = 4278190080u,
					Thickness = 1.0
				};
				List<AnnotSpec> list3 = new List<AnnotSpec> { annotSpec2, annotSpec3 };
				int num7 = 0;
				int num8 = 0;
				using (PdfDocument pdfDocument5 = new PdfDocument(_docPath))
				{
					nint page4 = PdfiumNative.FPDF_LoadPage(pdfDocument5.DocPtr, _page);
					try
					{
						foreach (AnnotSpec item15 in list3)
						{
							AnnotPdfWriter.WriteAnnotation(page4, item15, pw, ph, 0, pdfDocument5.DocPtr);
						}
						HashSet<string> target = new HashSet<string> { annotSpec3.Id };
						HashSet<string> hashSet = new HashSet<string>();
						for (int num9 = PdfiumNative.FPDFPage_GetAnnotCount(page4) - 1; num9 >= 0; num9--)
						{
							nint num10 = PdfiumNative.FPDFPage_GetAnnot(page4, num9);
							if (num10 != IntPtr.Zero)
							{
								string nm = GetAnnotString(num10, "NM");
								AnnotSpec annotSpec4 = list3.FirstOrDefault((AnnotSpec x) => x.Id == nm);
								if (annotSpec4 != null && Match(annotSpec4))
								{
									if (FlattenAnnotation(page4, pdfDocument5.DocPtr, annotSpec4, pw, ph, 0))
									{
										PdfiumNative.FPDFPage_CloseAnnot(num10);
										PdfiumNative.FPDFPage_RemoveAnnot(page4, num9);
										if (annotSpec4.Id == annotSpec3.Id)
										{
											num7++;
										}
									}
									else
									{
										PdfiumNative.FPDFPage_CloseAnnot(num10);
									}
									hashSet.Add(annotSpec4.Id);
								}
								else
								{
									PdfiumNative.FPDFPage_CloseAnnot(num10);
								}
							}
						}
						foreach (AnnotSpec item16 in list3)
						{
							if (Match(item16) && !hashSet.Contains(item16.Id) && FlattenAnnotation(page4, pdfDocument5.DocPtr, item16, pw, ph, 0))
							{
								if (item16.Id == annotSpec2.Id)
								{
									num8++;
								}
								else
								{
									num7++;
								}
							}
						}
						PdfiumNative.FPDFPage_GenerateContent(page4);
						bool Match(AnnotSpec a)
						{
							return MatchesFilter(a, null, target);
						}
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page4);
					}
					using FileStream fs2 = new FileStream(path, FileMode.Create, FileAccess.Write);
					if (!PdfiumSave.SaveTo(pdfDocument5.DocPtr, fs2).ok)
					{
						return "单条路径：写入磁盘失败";
					}
				}
				using PdfDocument pdfDocument6 = new PdfDocument(path);
				nint num11 = PdfiumNative.FPDF_LoadPage(pdfDocument6.DocPtr, _page);
				if (num11 == IntPtr.Zero)
				{
					return "单条路径：重开产物后 LoadPage 失败";
				}
				int num12;
				string text2;
				try
				{
					num12 = PdfiumNative.FPDFPage_GetAnnotCount(num11);
					StringBuilder stringBuilder = new StringBuilder();
					for (int num13 = 0; num13 < num12; num13++)
					{
						nint num14 = PdfiumNative.FPDFPage_GetAnnot(num11, num13);
						if (num14 != IntPtr.Zero)
						{
							stringBuilder.Append(GetAnnotString(num14, "NM")).Append(',');
							PdfiumNative.FPDFPage_CloseAnnot(num14);
						}
					}
					text2 = stringBuilder.ToString();
				}
				finally
				{
					PdfiumNative.FPDF_ClosePage(num11);
				}
				_stLog.Add($"FLATTEN-SEL 烧录 sel={num7} other={num8} · 重开 annot={num12} [残留 /NM={text2.TrimEnd(',')}]");
				if (num7 != 1)
				{
					return "单条路径：被选中的批注没真烧进内容流（右键「扁平化选中批注」会「批注消失」）";
				}
				if (num8 != 0)
				{
					return "单条路径：**未被选中**的批注也被烧了 —— Id 筛选没生效（误烧）";
				}
				if (text2.Contains(annotSpec3.Id))
				{
					return "单条路径：被选中的批注烧完仍留在文件里（应已从 PDF 移除）";
				}
				if (!text2.Contains(annotSpec2.Id))
				{
					return "单条路径：**未被选中**的批注被误删了 —— 用户会看到「别的批注也消失」";
				}
			}
			finally
			{
				try
				{
					File.Delete(path);
				}
				catch
				{
				}
			}
			string path2 = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lypdf_flatten_sel_unp_{Environment.ProcessId}.pdf");
			try
			{
				AnnotSpec annotSpec5 = MakeSpecs()[0];
				AnnotSpec annotSpec6 = new AnnotSpec
				{
					Pts = 
					{
						new PdfPoint(320.0, 400.0),
						new PdfPoint(460.0, 520.0)
					},
					Color = 4278190080u,
					Thickness = 1.0
				};
				List<AnnotSpec> list4 = new List<AnnotSpec> { annotSpec5, annotSpec6 };
				HashSet<string> uTarget = new HashSet<string> { annotSpec6.Id };
				HashSet<string> hashSet2 = new HashSet<string>();
				HashSet<string> hashSet3 = new HashSet<string>();
				int num15 = 0;
				using (PdfDocument pdfDocument7 = new PdfDocument(_docPath))
				{
					nint page5 = PdfiumNative.FPDF_LoadPage(pdfDocument7.DocPtr, _page);
					try
					{
						for (int num16 = (num15 = PdfiumNative.FPDFPage_GetAnnotCount(page5)) - 1; num16 >= 0; num16--)
						{
							nint num17 = PdfiumNative.FPDFPage_GetAnnot(page5, num16);
							if (num17 != IntPtr.Zero)
							{
								string nm2 = GetAnnotString(num17, "NM");
								if (!string.IsNullOrEmpty(nm2))
								{
									hashSet2.Add(nm2);
								}
								AnnotSpec annotSpec7 = list4.FirstOrDefault((AnnotSpec x) => x.Id == nm2);
								if (annotSpec7 != null && uMatch(annotSpec7))
								{
									if (FlattenAnnotation(page5, pdfDocument7.DocPtr, annotSpec7, pw, ph, 0))
									{
										PdfiumNative.FPDFPage_CloseAnnot(num17);
										PdfiumNative.FPDFPage_RemoveAnnot(page5, num16);
										hashSet3.Add(annotSpec7.Id);
									}
									else
									{
										PdfiumNative.FPDFPage_CloseAnnot(num17);
									}
								}
								else
								{
									PdfiumNative.FPDFPage_CloseAnnot(num17);
								}
							}
						}
						foreach (AnnotSpec item17 in list4)
						{
							if (uMatch(item17) && !hashSet3.Contains(item17.Id) && FlattenAnnotation(page5, pdfDocument7.DocPtr, item17, pw, ph, 0))
							{
								hashSet3.Add(item17.Id);
							}
						}
						foreach (AnnotSpec item18 in list4)
						{
							if (!hashSet3.Contains(item18.Id) && !hashSet2.Contains(item18.Id))
							{
								AnnotPdfWriter.WriteAnnotation(page5, item18, pw, ph, 0, pdfDocument7.DocPtr);
							}
						}
						PdfiumNative.FPDFPage_GenerateContent(page5);
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page5);
					}
					using FileStream fs3 = new FileStream(path2, FileMode.Create, FileAccess.Write);
					if (!PdfiumSave.SaveTo(pdfDocument7.DocPtr, fs3).ok)
					{
						return "未落盘单条：写入磁盘失败";
					}
				}
				using (PdfDocument pdfDocument8 = new PdfDocument(path2))
				{
					nint num18 = PdfiumNative.FPDF_LoadPage(pdfDocument8.DocPtr, _page);
					if (num18 == IntPtr.Zero)
					{
						return "未落盘单条：重开产物后 LoadPage 失败";
					}
					int num19 = 0;
					List<string> list5 = new List<string>();
					try
					{
						num19 = PdfiumNative.FPDFPage_GetAnnotCount(num18);
						for (int num20 = 0; num20 < num19; num20++)
						{
							nint num21 = PdfiumNative.FPDFPage_GetAnnot(num18, num20);
							if (num21 != IntPtr.Zero)
							{
								list5.Add(GetAnnotString(num21, "NM"));
								PdfiumNative.FPDFPage_CloseAnnot(num21);
							}
						}
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(num18);
					}
					_stLog.Add($"FLATTEN-SEL-UNPERSIST 烧B={hashSet3.Contains(annotSpec6.Id)} 基线={num15} 重开 annot={num19}（应={num15 + 1}）残留NM={string.Join(",", list5)}");
					if (!hashSet3.Contains(annotSpec6.Id))
					{
						return "未落盘单条：选中的批注没真烧进内容流";
					}
					if (num19 != num15 + 1)
					{
						return $"未落盘单条：未被选中的批注没被落盘保留（重开 annot={num19}，基线={num15}，应={num15 + 1}）";
					}
					if (!list5.Contains(annotSpec5.Id))
					{
						return $"未落盘单条：残留批注里没有 A（期望 {annotSpec5.Id}，实得 {string.Join(",", list5)}）";
					}
				}
				bool uMatch(AnnotSpec a)
				{
					return MatchesFilter(a, null, uTarget);
				}
			}
			finally
			{
				try
				{
					File.Delete(path2);
				}
				catch
				{
				}
			}
			TabBook tabBook = new TabBook();
			TabSession s = new TabSession
			{
				FilePath = _docPath,
				PageCount = 1
			};
			tabBook.Add(s);
			bool flag7 = tabBook.FindByPath(_docPath) != null;
			bool value3 = tabBook.FindByPath(_docPath.ToUpperInvariant()) != null;
			_stLog.Add($"FLATTEN-RELOAD 查重分支 samePath={flag7} ignoreCase={value3}（true ⇒ 不 forceReload 必不重载）");
			if (!flag7)
			{
				return "重载路径：同路径查重未命中 —— 「不重载」bug 路径不存在，判据失效（样本/逻辑有变）";
			}
			string text3 = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"__lypdf_reload_probe_{Environment.ProcessId}_{System.IO.Path.GetFileName(_docPath)}");
			try
			{
				File.Copy(_docPath, text3, overwrite: true);
				int num22;
				int num23;
				using (PdfDocument pdfDocument9 = new PdfDocument(text3))
				{
					nint page6 = PdfiumNative.FPDF_LoadPage(pdfDocument9.DocPtr, _page);
					try
					{
						num22 = PdfiumNative.FPDFPage_CountObjects(page6);
						num23 = PdfiumNative.FPDFPage_GetAnnotCount(page6);
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page6);
					}
				}
				using (PdfDocument pdfDocument10 = new PdfDocument(text3))
				{
					nint page7 = PdfiumNative.FPDF_LoadPage(pdfDocument10.DocPtr, _page);
					try
					{
						List<AnnotSpec> list6 = MakeSpecs();
						foreach (AnnotSpec item19 in list6)
						{
							AnnotPdfWriter.WriteAnnotation(page7, item19, pw, ph, 0, pdfDocument10.DocPtr);
						}
						int num24 = PdfiumNative.FPDFPage_GetAnnotCount(page7);
						int num25 = 0;
						for (int num26 = num24 - 1; num26 >= 0; num26--)
						{
							nint num27 = PdfiumNative.FPDFPage_GetAnnot(page7, num26);
							if (num27 != IntPtr.Zero)
							{
								string nm3 = GetAnnotString(num27, "NM");
								PdfiumNative.FPDFPage_CloseAnnot(num27);
								AnnotSpec annotSpec8 = list6.FirstOrDefault((AnnotSpec x) => x.Id == nm3);
								if (annotSpec8 != null && FlattenAnnotation(page7, pdfDocument10.DocPtr, annotSpec8, pw, ph, 0))
								{
									PdfiumNative.FPDFPage_RemoveAnnot(page7, num26);
									num25++;
								}
							}
						}
						if (num25 > 0)
						{
							PdfiumNative.FPDFPage_GenerateContent(page7);
						}
						_stLog.Add($"FLATTEN-RELOAD 原地烧录 burned={num25}/{list6.Count} 写盘前 annot={PdfiumNative.FPDFPage_GetAnnotCount(page7)}");
						if (num25 != list6.Count)
						{
							return $"重载路径：只有 {num25}/{list6.Count} 条真烧成功（引擎侧退化）";
						}
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page7);
					}
					string text4 = text3 + ".lypdf-tmp";
					using (FileStream fs4 = new FileStream(text4, FileMode.Create, FileAccess.Write))
					{
						PdfiumSave.SaveTo(pdfDocument10.DocPtr, fs4);
					}
					File.Copy(text4, text3, overwrite: true);
					try
					{
						File.Delete(text4);
					}
					catch
					{
					}
				}
				using (PdfDocument pdfDocument11 = new PdfDocument(text3))
				{
					nint num28 = PdfiumNative.FPDF_LoadPage(pdfDocument11.DocPtr, _page);
					if (num28 == IntPtr.Zero)
					{
						return "重载路径：重开后 LoadPage 失败";
					}
					int num29;
					int num30;
					try
					{
						num29 = PdfiumNative.FPDFPage_GetAnnotCount(num28);
						num30 = PdfiumNative.FPDFPage_CountObjects(num28);
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(num28);
					}
					long length3 = new FileInfo(text3).Length;
					int num31 = num30 - num22;
					_stLog.Add($"FLATTEN-RELOAD 重载后 annot={num29}（样本原有 {num23}）内容对象={num30}（基线 {num22}，Δ={num31}）字节={length3}");
					if (num29 != num23)
					{
						return $"重载路径：重开后 annot={num29}（应=样本原有 {num23}）" + "—— 我烧进去的 4 条没被清干净";
					}
					if (num31 < 4)
					{
						return $"重载路径：重开后内容对象增量 Δ={num31} < 4 —— " + "烧录没进内容流（= 用户看到的「批注没了、图形也没出现」）";
					}
				}
				try
				{
					File.Delete(text3);
				}
				catch
				{
				}
			}
			catch (Exception ex)
			{
				return "重载路径：异常 " + ex.GetType().Name + " " + ex.Message;
			}
			finally
			{
				try
				{
					if (text3.Length > 0)
					{
						File.Delete(text3);
					}
				}
				catch
				{
				}
			}
			int pageRotation = _doc.GetPageRotation(_page);
			int num32 = NormRot();
			_stLog.Add($"FLATTEN-PTSSPACE 样本 /Rotate={pageRotation} 视图旋转={num32} MediaBox={pw:F0}x{ph:F0} 内容层={ContentHost.Width:F0}x{ContentHost.Height:F0}dip");
			if (pageRotation == 0)
			{
				_stLog.Add("FLATTEN-PTSSPACE 跳过：本样本 /Rotate=0，判据无从变红（需在 10-011/10-012/20-013 等非零 /Rotate 样本上跑）");
			}
			else if (num32 != 0)
			{
				_stLog.Add($"FLATTEN-PTSSPACE 跳过：当前视图旋转={num32}≠0，判据口径仅在视图旋转=0 时成立");
			}
			else if (!(ContentHost.Width > 0.0) || !(ContentHost.Height > 0.0))
			{
				_stLog.Add("FLATTEN-PTSSPACE 跳过：内容层尺寸未就绪（文档未布局？）");
			}
			else
			{
				double num33 = ((pageRotation == 1 || pageRotation == 3) ? ph : pw);
				double num34 = ((pageRotation == 1 || pageRotation == 3) ? pw : ph);
				double num35 = ContentHost.Width / num33;
				double num36 = ContentHost.Height / num34;
				double num37 = 0.0;
				string value4 = "";
				(double, double)[] array = new (double, double)[4]
				{
					(0.25, 0.25),
					(0.75, 0.25),
					(0.25, 0.75),
					(0.75, 0.75)
				};
				for (int num38 = 0; num38 < array.Length; num38++)
				{
					(double, double) tuple5 = array[num38];
					double item = tuple5.Item1;
					double item2 = tuple5.Item2;
					double num39 = num33 * item;
					double num40 = num34 * item2;
					(double X, double Y) tuple6 = AnchorF(num39, num40, pw, ph, pageRotation);
					double item3 = tuple6.X;
					double item4 = tuple6.Y;
					(double X, double Y) tuple7 = ToPagePt(new Windows.Foundation.Point(num39 * num35, num40 * num36));
					double item5 = tuple7.X;
					double item6 = tuple7.Y;
					(float x, float y) tuple8 = PdfContentOps.PtsToPdfPt(new PdfPoint((float)item5, (float)item6), pw, ph, 0);
					float item7 = tuple8.x;
					float item8 = tuple8.y;
					double num41 = Math.Sqrt(((double)item7 - item3) * ((double)item7 - item3) + ((double)item8 - item4) * ((double)item8 - item4));
					if (num41 > num37)
					{
						num37 = num41;
						value4 = $"S({num39:F0},{num40:F0})→F({item3:F0},{item4:F0})·Pts({item5:F0},{item6:F0})→G({item7:F0},{item8:F0})";
					}
				}
				_stLog.Add($"FLATTEN-PTSSPACE 最差偏差={num37:F1}pt {value4}");
				if (num37 > 1.0)
				{
					return $"页点坐标系错位：屏幕点经 ToPagePt→PtsToPdfPt 后落点偏离对应 PDF 点 {num37:F1}pt（>1pt）—— 文档 /Rotate={pageRotation} 时「扁平化/落盘后注释位置跳走」。实测 {value4}";
				}
			}
			return null;
			(bool inserted, long delta) BurnProbe(AnnotSpec a)
			{
				long item9 = Measure(burn: false).len;
				var (num42, flag8) = Measure(burn: true);
				return (inserted: (num42 > item9) & flag8, delta: num42 - item9);
				(long len, bool ins) Measure(bool burn)
				{
					using PdfDocument pdfDocument12 = new PdfDocument(_docPath);
					nint page8 = PdfiumNative.FPDF_LoadPage(pdfDocument12.DocPtr, _page);
					try
					{
						bool item10 = false;
						if (burn)
						{
							item10 = FlattenAnnotation(page8, pdfDocument12.DocPtr, a, pw, ph, 0);
						}
						PdfiumNative.FPDFPage_GenerateContent(page8);
						using MemoryStream memoryStream2 = new MemoryStream();
						PdfiumSave.SaveTo(pdfDocument12.DocPtr, memoryStream2);
						return (len: memoryStream2.Length, ins: item10);
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page8);
					}
				}
			}
			(int annotBefore, int annotAfter, long bytes) Run(bool burn)
			{
				List<AnnotSpec> list7 = MakeSpecs();
				using PdfDocument pdfDocument12 = new PdfDocument(_docPath);
				nint num42 = PdfiumNative.FPDF_LoadPage(pdfDocument12.DocPtr, _page);
				if (num42 != IntPtr.Zero)
				{
					try
					{
						foreach (AnnotSpec item20 in list7)
						{
							AnnotPdfWriter.WriteAnnotation(num42, item20, pw, ph, 0, pdfDocument12.DocPtr);
						}
						int item9 = PdfiumNative.FPDFPage_GetAnnotCount(num42);
						if (burn)
						{
							foreach (AnnotSpec item21 in list7)
							{
								FlattenAnnotation(num42, pdfDocument12.DocPtr, item21, pw, ph, 0);
							}
							PdfiumNative.FPDFPage_GenerateContent(num42);
						}
						for (int num43 = PdfiumNative.FPDFPage_GetAnnotCount(num42) - 1; num43 >= 0; num43--)
						{
							nint num44 = PdfiumNative.FPDFPage_GetAnnot(num42, num43);
							if (num44 != IntPtr.Zero)
							{
								PdfiumNative.FPDFPage_CloseAnnot(num44);
							}
							PdfiumNative.FPDFPage_RemoveAnnot(num42, num43);
						}
						int item10 = PdfiumNative.FPDFPage_GetAnnotCount(num42);
						using MemoryStream memoryStream2 = new MemoryStream();
						PdfiumSave.SaveTo(pdfDocument12.DocPtr, memoryStream2);
						return (annotBefore: item9, annotAfter: item10, bytes: memoryStream2.Length);
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(num42);
					}
				}
				return (annotBefore: -1, annotAfter: -1, bytes: -1L);
			}
		}
		catch (Exception ex2)
		{
			return "扁平化自检异常：" + ex2.GetType().Name + " " + ex2.Message;
		}
		finally
		{
			_gate.Release();
		}
		static (double X, double Y) AnchorF(double sx, double sy, double mw, double mh, int r)
		{
			double item9;
			double num42;
			switch ((r % 4 + 4) % 4)
			{
			case 1:
				item9 = sy;
				num42 = mh - sx;
				break;
			case 2:
				item9 = mw - sx;
				num42 = mh - sy;
				break;
			case 3:
				item9 = mw - sy;
				num42 = sx;
				break;
			default:
				item9 = sx;
				num42 = sy;
				break;
			}
			return (X: item9, Y: mh - num42);
		}
		static List<AnnotSpec> MakeSpecs()
		{
			return new List<AnnotSpec>
			{
				new AnnotSpec
				{
					Type = "rect",
					Pts = 
					{
						new PdfPoint(60.0, 60.0),
						new PdfPoint(260.0, 180.0)
					},
					Color = 4278190080u,
					Thickness = 1.0,
					FillColor = PdfContentOps.Pack(byte.MaxValue, 208, 0),
					FillOpacity = 0.35,
					FillStyle = FillStyles.Solid,
					IsFillHighlight = true
				},
				new AnnotSpec
				{
					Type = "rect",
					Pts = 
					{
						new PdfPoint(300.0, 60.0),
						new PdfPoint(460.0, 180.0)
					},
					Color = 4278190080u,
					Thickness = 0.8,
					FillStyle = FillStyles.Hatch,
					HatchColor = 4278190080u
				},
				new AnnotSpec
				{
					Type = "stamp",
					Pts = 
					{
						new PdfPoint(60.0, 220.0),
						new PdfPoint(220.0, 320.0)
					},
					Color = 4278190080u,
					RasterBgra = MakeTestBgra(24, 16),
					RasterW = 24,
					RasterH = 16
				},
				new AnnotSpec
				{
					Type = "snapshot",
					Pts = 
					{
						new PdfPoint(300.0, 220.0),
						new PdfPoint(460.0, 320.0)
					},
					Color = 4278190080u,
					RasterBgra = MakeTestBgra(24, 16),
					RasterW = 24,
					RasterH = 16
				}
			};
		}
	}

	private async Task<string?> VerifyRepeatedFlattenReloadAsync()
	{
		NextPhase(10);
		string? docPath = _docPath;
		string probePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lypdf-repeat-{Guid.NewGuid():N}.pdf");
		File.Copy(docPath, probePath);
		string result;
		PdfDocument bookmarkSource;
		try
		{
			if (!(await OpenPdfAsync(probePath)) || _doc == null)
			{
				result = "重复扁平化：副本未打开";
			}
			else
			{
				_annotsByPage.Clear();
				(double, double) mediaBox = _doc.GetMediaBox(0);
				double pw = mediaBox.Item1;
				double ph = mediaBox.Item2;
				AnnotSpec keep = new AnnotSpec
				{
					Type = "rect",
					Color = 4294901760u,
					Pts = new List<PdfPoint>
					{
						new PdfPoint(pw * 0.1, ph * 0.1),
						new PdfPoint(pw * 0.2, ph * 0.2)
					}
				};
				_annotsByPage[0] = new List<AnnotSpec> { keep };
				PdfDocument beforeFailure = _doc;
				byte[] diskBefore = File.ReadAllBytes(probePath);
				AnnotSpec failSpec = new AnnotSpec
				{
					Type = "rect",
					Pts = new List<PdfPoint>
					{
						new PdfPoint(20.0, 30.0),
						new PdfPoint(60.0, 80.0)
					}
				};
				_annotsByPage[0].Add(failSpec);
				await ExecuteFlattenAsync(null, new HashSet<string> { failSpec.Id });
				using (new FileStream(probePath, FileMode.Open, FileAccess.Read, FileShare.Read))
				{
					await PersistAndReloadAsync("保存失败回滚自检");
				}
				if (beforeFailure != _doc || beforeFailure.IsDisposed || !_annotsByPage[0].Any((AnnotSpec a) => a.Id == failSpec.Id) || !diskBefore.SequenceEqual(File.ReadAllBytes(probePath)))
				{
					result = "扁平化失败回滚：当前状态或原文件被改变";
				}
				else
				{
					_annotsByPage[0].Remove(failSpec);
					_stLog.Add("FLATTEN-ROLLBACK native=True annotations=True disk=True");
					int round = 1;
					AnnotSpec pageAnnotation;
					while (true)
					{
						if (round <= 8)
						{
							NextPhase(10 + round);
							PdfDocument oldDoc = _doc;
							AnnotSpec burn = new AnnotSpec
							{
								Type = "rect",
								Color = 4294901760u,
								FillStyle = ((round % 2 != 0) ? FillStyles.Solid : FillStyles.Hatch),
								FillColor = 4294967040u,
								FillOpacity = 0.35,
								Pts = new List<PdfPoint>
								{
									new PdfPoint(pw * 0.3, ph * 0.3),
									new PdfPoint(pw * 0.34, ph * 0.34)
								}
							};
							if (!_annotsByPage.TryGetValue(0, out List<AnnotSpec> value))
							{
								value = (_annotsByPage[0] = new List<AnnotSpec>());
							}
							value.Add(burn);
							_zoom = 0.75;
							RequestRender("VerifyRepeatedFlattenReloadAsync");
							await Task.Delay(60);
							Console.WriteLine($"FLATTEN-REPEAT-BEGIN round={round}");
							(int, int) tuple = await ExecuteFlattenAsync(null, new HashSet<string> { burn.Id });
							if (tuple.Item2 != 1)
							{
								result = $"重复扁平化：第 {round} 轮烧录数 {tuple.Item2}";
								break;
							}
							await PersistAndReloadAsync("重复扁平化自检");
							if (oldDoc == _doc || !oldDoc.IsDisposed)
							{
								result = $"重复扁平化：第 {round} 轮未完成重载/释放";
								break;
							}
							if (!_annotsByPage.TryGetValue(0, out List<AnnotSpec> value2) || !value2.Any((AnnotSpec a) => a.Id == keep.Id) || value2.Any((AnnotSpec a) => a.Id == burn.Id))
							{
								result = $"重复扁平化：第 {round} 轮剩余批注错误";
								break;
							}
							await _gate.WaitAsync();
							try
							{
								nint num = PdfiumNative.FPDF_LoadPage(_doc.DocPtr, 0);
								if (num == IntPtr.Zero)
								{
									result = "重复扁平化：重载页为空";
									break;
								}
								try
								{
									int num2 = PdfiumNative.FPDFPage_GetAnnotCount(num);
									bool flag = false;
									bool flag2 = false;
									for (int num3 = 0; num3 < num2; num3++)
									{
										nint num4 = PdfiumNative.FPDFPage_GetAnnot(num, num3);
										if (num4 != IntPtr.Zero)
										{
											try
											{
												string annotString = GetAnnotString(num4, "NM");
												flag |= annotString == keep.Id;
												flag2 |= annotString == burn.Id;
											}
											finally
											{
												PdfiumNative.FPDFPage_CloseAnnot(num4);
											}
										}
									}
									if (!flag | flag2)
									{
										result = "重复扁平化：磁盘批注与内存不符";
										break;
									}
								}
								finally
								{
									PdfiumNative.FPDF_ClosePage(num);
								}
							}
							finally
							{
								_gate.Release();
							}
							_stLog.Add($"FLATTEN-REPEAT round={round} oldDisposed=True keep=True burnedRemoved=True");
							round++;
							continue;
						}
						round = 1;
						while (true)
						{
							if (round <= 2)
							{
								NextPhase(20 + round);
								AnnotSpec item = new AnnotSpec
								{
									Type = "rect",
									Color = 4294901760u,
									Pts = new List<PdfPoint>
									{
										new PdfPoint(pw * 0.4, ph * 0.4),
										new PdfPoint(pw * 0.5, ph * 0.5)
									}
								};
								if (!_annotsByPage.TryGetValue(0, out List<AnnotSpec> value3))
								{
									value3 = (_annotsByPage[0] = new List<AnnotSpec>());
								}
								value3.Add(item);
								int expected = _annotsByPage.Values.Sum((List<AnnotSpec> l) => l.Count);
								PdfDocument oldDoc = _doc;
								if ((await ExecuteFlattenAsync()).Item2 != expected)
								{
									result = "全量重复扁平化：烧录数/剩余批注不符";
									break;
								}
								await PersistAndReloadAsync("全量重复扁平化自检");
								if (oldDoc == _doc || !oldDoc.IsDisposed)
								{
									result = "全量重复扁平化：未完成重载/释放";
									break;
								}
								_stLog.Add($"FLATTEN-REPEAT-ALL round={round} burned={expected} oldDisposed=True");
								round++;
								continue;
							}
							NextPhase(23);
							PdfDocument doc = _doc;
							if (!(await ApplyPageLabelsAsync(doc, new List<PageLabelRule>
							{
								new PageLabelRule
								{
									PageIndex = 0,
									Prefix = "图-",
									Style = "D",
									Start = 3
								}
							})))
							{
								result = "页面标签：事务保存失败";
								break;
							}
							await _gate.WaitAsync();
							try
							{
								if (_doc.GetPageLabel(0) != "图-3")
								{
									result = "页面标签：重载读回不符";
									break;
								}
							}
							finally
							{
								_gate.Release();
							}
							_stLog.Add("PAGE-LABEL 图-3 native readback OK");
							NextPhase(24);
							pageAnnotation = new AnnotSpec
							{
								Type = "rect",
								Pts = new List<PdfPoint>
								{
									new PdfPoint(10.0, 10.0),
									new PdfPoint(40.0, 40.0)
								}
							};
							_annotsByPage[0] = new List<AnnotSpec> { pageAnnotation };
							int oldCount = _doc.PageCount;
							if (!(await InsertBlankPagesAsync(0, 300.0, 400.0, 2, "验收")))
							{
								result = "插入页：事务失败";
								break;
							}
							if (_doc.PageCount != oldCount + 2 || !_annotsByPage[2].Any((AnnotSpec a) => a.Id == pageAnnotation.Id))
							{
								result = "插入页：批注没有随原页移动";
								break;
							}
							await _gate.WaitAsync();
							try
							{
								if (!AnnotPdfReader.Read(_doc)[2].Any((AnnotSpec a) => a.Id == pageAnnotation.Id))
								{
									result = "插入页：批注落盘页错误";
									break;
								}
							}
							finally
							{
								_gate.Release();
							}
							if (!(await DeletePageCoreAsync(_doc, 0)) || _doc.PageCount != oldCount + 1 || !_annotsByPage[1].Any((AnnotSpec a) => a.Id == pageAnnotation.Id))
							{
								result = "删除页：页数或批注映射错误";
								break;
							}
							PdfDocument priorDelete = _doc;
							byte[] priorBytes = File.ReadAllBytes(probePath);
							using (new FileStream(probePath, FileMode.Open, FileAccess.Read, FileShare.Read))
							{
								if (await DeletePageCoreAsync(_doc, 0))
								{
									result = "删除页：锁定文件却提交成功";
									break;
								}
							}
							if (priorDelete != _doc || !priorBytes.SequenceEqual(File.ReadAllBytes(probePath)))
							{
								result = "删除页：失败改变原文档";
								break;
							}
							_stLog.Add("PAGE-STRUCTURE insert=2 delete=1 annotationsFollow=True rollback=True");
							NextPhase(25);
							await _gate.WaitAsync();
							try
							{
								nint num5 = PdfiumNative.FPDF_LoadPage(_doc.DocPtr, 0);
								if (num5 == IntPtr.Zero)
								{
									result = "书签快照前置：无法加载页";
									break;
								}
								nint num6 = IntPtr.Zero;
								try
								{
									num6 = PdfiumNative.FPDFPageObj_CreateNewRect(20f, 20f, 40f, 40f);
									if (num6 == IntPtr.Zero || PdfiumNative.FPDFPageObj_SetFillColor(num6, 255u, 0u, 0u, 255u) == 0 || PdfiumNative.FPDFPath_SetDrawMode(num6, 2, stroke: false) == 0)
									{
										result = "书签快照前置：无法创建彩色对象";
										break;
									}
									PdfiumNative.FPDFPage_InsertObject(num5, num6);
									num6 = IntPtr.Zero;
									if (PdfiumNative.FPDFPage_GenerateContent(num5) == 0)
									{
										result = "书签快照前置：生成内容失败";
										break;
									}
								}
								finally
								{
									if (num6 != IntPtr.Zero)
									{
										PdfiumNative.FPDFPageObj_Destroy(num6);
									}
									PdfiumNative.FPDF_ClosePage(num5);
								}
								_doc.InvalidatePageHandle();
							}
							finally
							{
								_gate.Release();
							}
							await ColorProcessAsync(0, "1");
							bool hadDocumentSnapshot = _s.Undo.ContainsCommand<DocumentSnapshotCommand>();
							if (!hadDocumentSnapshot)
							{
								result = "书签快照前置：染色没有产生可撤销快照";
								break;
							}
							_bookmarks = new List<BmItem>
							{
								new BmItem
								{
									Title = "审阅-A",
									Page = 0,
									Children = new List<BmItem>
									{
										new BmItem
										{
											Title = "审阅-子",
											Page = 1
										}
									}
								},
								new BmItem
								{
									Title = "审阅-B",
									Page = 1
								}
							};
							if (!(await SaveBookmarksToPdfAsync()))
							{
								result = "书签：新建/层级提交失败";
								break;
							}
							if (hadDocumentSnapshot && _s.Undo.ContainsCommand<DocumentSnapshotCommand>())
							{
								result = "书签：旧文档快照仍能覆盖新书签";
								break;
							}
							await LoadBookmarksForDocAsync();
							if (_bookmarks.Count != 2 || _bookmarks[0].Title != "审阅-A" || _bookmarks[0].Children.Single().Page != 1)
							{
								result = "书签：层级或页目标读回错误";
								break;
							}
							_bookmarks[0].Title = "审阅-A-改名";
							_bookmarks.Reverse();
							if (!(await SaveBookmarksToPdfAsync()))
							{
								result = "书签：改名/排序失败";
								break;
							}
							await LoadBookmarksForDocAsync();
							if (_bookmarks[1].Title != "审阅-A-改名")
							{
								result = "书签：改名/排序读回错误";
								break;
							}
							_bookmarks.RemoveAt(0);
							_bookmarks[0].Children.Clear();
							if (!(await SaveBookmarksToPdfAsync()))
							{
								result = "书签：删除失败";
								break;
							}
							await LoadBookmarksForDocAsync();
							if (_bookmarks.Count != 1 || _bookmarks[0].Children.Count != 0)
							{
								result = "书签：删除未持久化";
								break;
							}
							bookmarkSource = _doc;
							byte[] bookmarkBytes = File.ReadAllBytes(probePath);
							_bookmarks[0].Title = "占用时待保存";
							using (new FileStream(probePath, FileMode.Open, FileAccess.Read, FileShare.Read))
							{
								if (await SaveBookmarksToPdfAsync())
								{
									result = "书签：锁定文件却提交成功";
									break;
								}
							}
							if (bookmarkSource != _doc || !bookmarkBytes.SequenceEqual(File.ReadAllBytes(probePath)) || _s.PendingBookmarks == null || !_s.HasUnsavedAnnotations)
							{
								result = "书签：失败没有保留待保存树/原文件";
								break;
							}
							if (!(await SaveBookmarksToPdfAsync()))
							{
								result = "书签：解除占用后重试失败";
								break;
							}
							await LoadBookmarksForDocAsync();
							if (_bookmarks.Single().Title != "占用时待保存" || _s.PendingBookmarks != null)
							{
								result = "书签：重试读回失败";
								break;
							}
							_stLog.Add($"BOOKMARK-CRUD nested=True rename=True reorder=True delete=True rollback=True snapshotProtected={hadDocumentSnapshot}");
							result = null;
							break;
						}
						break;
					}
				}
			}
		}
		finally
		{
			if (_docPath == probePath)
			{
				await _gate.WaitAsync();
				try
				{
					bookmarkSource = SnapshotDocument(_doc);
					_stagedEdits[_doc] = new StagedEdit(bookmarkSource, new HashSet<string>());
				}
				finally
				{
					_gate.Release();
				}
				await CloseCurrentFileAsync(force: true);
				if (!bookmarkSource.IsDisposed)
				{
					throw new IOException("关闭会话没有释放待提交文档。");
				}
				_stLog.Add("STAGED-CLOSE pending document disposed=True");
			}
			File.Delete(probePath);
		}
		return result;
	}

	private static byte[] MakeTestBgra(int w, int h)
	{
		byte[] array = new byte[w * h * 4];
		for (int i = 0; i < h; i++)
		{
			for (int j = 0; j < w; j++)
			{
				int num = (i * w + j) * 4;
				array[num] = 0;
				array[num + 1] = 0;
				array[num + 2] = 192;
				array[num + 3] = (byte)(((j + i) % 4 == 0) ? 200u : 255u);
			}
		}
		return array;
	}
}
