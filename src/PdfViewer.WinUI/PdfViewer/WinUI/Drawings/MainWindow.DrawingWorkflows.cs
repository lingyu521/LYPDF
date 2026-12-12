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
	private TaskCompletionSource? _drawingTemplateClosing;

	private async void MenuDrawingDirectory_Click(object sender, RoutedEventArgs e)
	{
		await ShowDrawingDirectoryAsync();
	}

	private Task ShowDrawingDirectoryAsync(bool forBookmarks = false)
		=> ShowDrawingSetDirectoryAsync(title: forBookmarks ? "使用图框样板生成书签" : "导出图纸集目录");

	private async void MenuDrawingInfo_Click(object sender, RoutedEventArgs e)
	{
		await ShowDrawingInfoAsync();
	}

	private async Task<byte[]> DrawingSnapshotAsync(TabSession session, PdfDocument document, int version, CancellationToken ct)
	{
		return await Task.Run(async () =>
		{
			using (await PdfiumGate.EnterAsync(ct))
			{
				ct.ThrowIfCancellationRequested();
				if (_shutdownRequested || session != _s || session.Doc != document || document.IsDisposed || document.ContentVersion != version)
				{
					throw new OperationCanceledException(ct);
				}
				if (document.HasSignatures)
				{
					return SignedOriginalBytes(document, session);
				}
				if (document.ContentVersion == 0 && !session.HasManagedAnnotationChanges)
				{
					return document.GetOriginalBytes();
				}
				using PdfDocument pdfDocument = ReadOnlySnapshot(document, session);
				using MemoryStream memoryStream = new MemoryStream();
				if (!PdfiumSave.SaveTo(pdfDocument.DocPtr, memoryStream).ok)
				{
					throw new IOException(UiText.L("无法生成图纸识别快照。"));
				}
				return memoryStream.ToArray();
			}
		}, ct);
	}

	private async Task ShowDrawingInfoAsync()
	{
		const int finishWithoutPicking = -2;
		if (_regionDialogOpen || _overlayOn)
		{
			TxtStatus.Text = UiText.L("请先结束区域操作并退出对比模式。");
			return;
		}
		TabSession session = _s;
		PdfDocument document = _doc;
		int referencePage = _page;
		int version = document?.ContentVersion ?? 0;
		_regionDialogOpen = true;
		CancellationTokenSource workflow = new CancellationTokenSource();
		DrawingInfoTemplate loaded;
		RegionBookmarkPage? referenceFrame;
		DrawingTemplatePaper referencePaper;
		PdfRect? historyRegion;
		bool busy;
		bool reloading;
		int pick;
		string omittedFields;
		List<DrawingFieldEditor> editors;
		DrawingTemplateStore store;
		ComboBox list;
		ComboBox layoutList;
		Grid selectors;
		Grid templateBody;
		Grid dialogBody;
		Grid fieldEditor;
		StackPanel revisionEditor;
		ToggleButton temporaryDraft;
		InfoBar saveFailure;
		string draftName;
		TextBlock paperLabel;
		TextBlock nameHint;
		TextBlock message;
		Button pickHistory;
		Button clearHistory;
		TextBlock historyStatus;
		ComboBox historyOrder;
		TextBox historyFirst;
		StackPanel fieldsHost;
		Button fresh;
		Button save;
		Button copy;
		Button remove;
		TextBox createName;
		TextBlock createError;
		Flyout createFlyout;
		string createAction;
		bool advanceToPaper = false;
		Button rename;
		Button import;
		Button export;
		Button add;
		Button refresh;
		Button combine;
		Button newPaper;
		Button renamePaper;
		Button deletePaper;
		ContentControl fieldHeader;
		ScrollViewer fieldScroll;
		Border fieldSurface;
		ContentDialog dialog;
		bool flexibleFieldViewport;
		int fieldThemeIndex;
		ElementTheme? fieldTheme;
		ResourceDictionary fieldPalette;
		string catalogWarning;
		DrawingTemplatePaper? pickedLegacyPaper = null;
		IReadOnlyList<DrawingTemplateStore.Scheme> catalogSchemes = [];
		try
		{
			_regionWorkflowCancel = workflow;
			loaded = null;
			referenceFrame = null;
			referencePaper = null;
			historyRegion = null;
			busy = false;
			reloading = false;
			pick = finishWithoutPicking;
			omittedFields = "";
			CursorMode previousMode = _cursorMode;
			string previousTool = _annotTool;
			bool hold = _bookmarkViewportHold;
			RegionViewport viewport = CaptureRegionViewport();
			_bookmarkViewportHold = true;
			editors = new List<DrawingFieldEditor>();
			store = DrawingTemplates;
			list = new ComboBox
			{
				Header = UiText.L("图框样板方案"),
				PlaceholderText = UiText.L("选择方案"),
				MinWidth = 260.0,
				Name = "DrawingTemplateScheme",
				Tag = "drawingSavedTemplates",
				HorizontalAlignment = HorizontalAlignment.Stretch
			};
			layoutList = new ComboBox
			{
				Header = UiText.L("图幅"),
				PlaceholderText = UiText.L("选择图幅"),
				Name = "DrawingTemplatePaper",
				Tag = "drawingTemplateLayouts",
				HorizontalAlignment = HorizontalAlignment.Stretch,
				IsEnabled = false
			};
			saveFailure = new InfoBar
			{
				Title = UiText.L("样板未保存"),
				Severity = InfoBarSeverity.Error,
				IsOpen = false,
				IsClosable = false,
				Tag = "drawingTemplateSaveFailure"
			};
			draftName = "";
			paperLabel = new TextBlock
			{
				FontSize = UiTypography.Caption,
				TextWrapping = TextWrapping.Wrap,
				Tag = "drawingTemplatePaper"
			};
			nameHint = new TextBlock
			{
				Tag = "drawingTemplateGuide",
				FontSize = UiTypography.Caption,
				TextWrapping = TextWrapping.Wrap
			};
			message = new TextBlock
			{
				Text = UiText.L("直接框选各字段；位置按页面右下角的毫米偏移保存。未框选的可选字段可留空。"),
				TextWrapping = TextWrapping.Wrap,
				FontSize = UiTypography.Compact,
				IsTextSelectionEnabled = true,
				Tag = "drawingTemplateStatus"
			};
			pickHistory = new Button
			{
				Content = UiText.L("框选版次记录表"),
				Tag = "drawingPickHistory",
				Height = 32.0,
				Padding = new Thickness(8.0, 0.0, 8.0, 0.0)
			};
			clearHistory = new Button
			{
				Content = UiText.L("清除选区"),
				Tag = "drawingClearHistory",
				Height = 32.0,
				Padding = new Thickness(8.0, 0.0, 8.0, 0.0)
			};
			historyStatus = new TextBlock
			{
				Text = UiText.L("未设置（可选）"),
				TextTrimming = TextTrimming.CharacterEllipsis,
				FontSize = UiTypography.Caption,
				Tag = "drawingHistoryStatus",
				VerticalAlignment = VerticalAlignment.Center
			};
			historyOrder = new ComboBox
			{
				ItemsSource = new string[2]
				{
					UiText.L("最新版次在上"),
					UiText.L("最新版次在下")
				},
				SelectedIndex = 0,
				Tag = "drawingHistoryOrder",
				MinWidth = 150.0,
				Height = 32.0,
				HorizontalAlignment = HorizontalAlignment.Stretch
			};
			ToolTipService.SetToolTip(historyOrder, historyOrder.SelectedItem);
			historyFirst = new TextBox
			{
				MaxLength = 16,
				MinWidth = 100.0,
				Height = 32.0,
				Tag = "drawingHistoryFirst"
			};
			ToolTipService.SetToolTip(historyFirst, UiText.L("起始版次（留空只检查相邻项）"));
			Grid grid = new Grid
			{
				ColumnSpacing = 6.0,
				RowSpacing = 3.0,
				Tag = "drawingHistoryTools"
			};
			grid.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			grid.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			GridLength[] array = new GridLength[5]
			{
				GridLength.Auto,
				GridLength.Auto,
				new GridLength(150.0),
				new GridLength(1.0, GridUnitType.Star),
				new GridLength(110.0)
			};
			foreach (GridLength width in array)
			{
				grid.ColumnDefinitions.Add(new ColumnDefinition
				{
					Width = width
				});
			}
			TextBlock textBlock = new TextBlock
			{
				Text = UiText.L("起始版次"),
				FontSize = UiTypography.Caption
			};
			Grid.SetColumn(textBlock, 3);
			grid.Children.Add(textBlock);
			int num = 0;
			FrameworkElement[] array2 = new FrameworkElement[4] { pickHistory, clearHistory, historyOrder, historyFirst };
			foreach (FrameworkElement frameworkElement in array2)
			{
				Grid.SetRow(frameworkElement, 1);
				Grid.SetColumn(frameworkElement, num++);
				frameworkElement.VerticalAlignment = VerticalAlignment.Bottom;
				grid.Children.Add(frameworkElement);
			}
			Border border = new Border
			{
				Child = historyStatus,
				Height = 32.0,
				VerticalAlignment = VerticalAlignment.Bottom
			};
			Grid.SetRow(border, 1);
			Grid.SetColumn(border, 4);
			grid.Children.Add(border);
			revisionEditor = new StackPanel
			{
				Spacing = 4.0,
				Tag = "drawingTemplateRevisionEditor"
			};
			revisionEditor.Children.Add(new TextBlock
			{
				Text = UiText.L("版次记录表（可选）"),
				FontSize = UiTypography.Compact
			});
			revisionEditor.Children.Add(grid);
			revisionEditor.Children.Add(new TextBlock
			{
				Text = UiText.L("独立框选记录表或版次列；按行检查跳号，并核对最新记录与版本字段，不自动改写版本。"),
				FontSize = UiTypography.Caption,
				TextWrapping = TextWrapping.Wrap
			});
			fieldsHost = new StackPanel
			{
				Spacing = 3.0,
				Tag = "drawingFieldsTable"
			};
			templateBody = new Grid
			{
				RowSpacing = 8.0,
				Tag = "drawingTemplateBody"
			};
			fresh = Button(UiText.L("新建图框方案…"));
			newPaper = Button(UiText.L("新建图幅…"));
			newPaper.Tag = "drawingNewPaperLayout";
			newPaper.VerticalAlignment = VerticalAlignment.Bottom;
			save = Button(UiText.L("保存样板"));
			copy = Button(UiText.L("另存样板"));
			remove = Button(UiText.L("删除样板"));
			fresh.Tag = "drawingNewTemplate";
			fresh.Name = "DrawingTemplateNewScheme";
			newPaper.Name = "DrawingTemplateNewPaper";
			save.Tag = "drawingSaveTemplate";
			copy.Tag = "drawingCopyTemplate";
			remove.Tag = "drawingDeleteTemplate";
			remove.IsEnabled = false;
			Button[] array3 = [fresh, newPaper, save, pickHistory];
			for (int i = 0; i < array3.Length; i++)
			{
				array3[i].Style = (Style)Application.Current.Resources["AccentButtonStyle"];
			}
			selectors = new Grid
			{
				ColumnSpacing = 6.0,
				Tag = "drawingTemplateSchemeRow"
			};
			selectors.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			selectors.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			selectors.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(0.8, GridUnitType.Star),
				MinWidth = 180
			});
			selectors.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			selectors.Children.Add(list);
			Grid.SetColumn(fresh, 1);
			fresh.VerticalAlignment = VerticalAlignment.Bottom;
			selectors.Children.Add(fresh);
			Grid.SetColumn(layoutList, 2);
			selectors.Children.Add(layoutList);
			Grid.SetColumn(newPaper, 3);
			selectors.Children.Add(newPaper);
			createName = new TextBox
			{
				Header = UiText.L("方案名称"),
				MaxLength = 120,
				Name = "DrawingTemplateNewName",
				Tag = "drawingCreateTemplateName"
			};
			Button button = Button(UiText.L("确定"));
			button.Tag = "drawingCreateTemplateConfirm";
			createError = new TextBlock
			{
				TextWrapping = TextWrapping.Wrap,
				FontSize = UiTypography.Caption,
				Tag = "drawingCreateTemplateError"
			};
			StackPanel stackPanel2 = new StackPanel
			{
				Spacing = 8.0,
				Width = 320.0
			};
			stackPanel2.Children.Add(createName);
			stackPanel2.Children.Add(createError);
			stackPanel2.Children.Add(button);
			createFlyout = new Flyout
			{
				Content = stackPanel2
			};
			FlyoutBase.SetAttachedFlyout(fresh, createFlyout);
			createAction = "new";
			createFlyout.Opened += (_, _) =>
			{
				createName.Focus(FocusState.Keyboard);
				createName.SelectAll();
			};
			createFlyout.Closed += (_, _) =>
			{
				if (!advanceToPaper)
					return;
				advanceToPaper = false;
				DispatcherQueue.TryEnqueue(() =>
				{
					if (newPaper.IsLoaded && newPaper.IsEnabled)
						newPaper.Focus(FocusState.Keyboard);
				});
			};
			rename = Button(UiText.L("重命名样板"));
			rename.Tag = "drawingRenameTemplate";
			rename.IsEnabled = false;
			TextBox renameName = new TextBox
			{
				Header = UiText.L("新样板名称"),
				MaxLength = 120,
				Tag = "drawingRenameTemplateName"
			};
			Button button2 = Button(UiText.L("重命名"));
			button2.Tag = "drawingRenameTemplateConfirm";
			StackPanel stackPanel3 = new StackPanel
			{
				Spacing = 8.0,
				Width = 320.0
			};
			stackPanel3.Children.Add(new TextBlock
			{
				Text = UiText.L("仅修改已保存样板的名称；字段、图幅及已有对应关系保持不变。"),
				TextWrapping = TextWrapping.Wrap,
				FontSize = UiTypography.Caption
			});
			stackPanel3.Children.Add(renameName);
			stackPanel3.Children.Add(button2);
			Flyout renameFlyout = new Flyout
			{
				Content = stackPanel3
			};
			rename.Flyout = renameFlyout;
			renamePaper = Button(UiText.L("重命名图幅…"));
			renamePaper.Tag = "drawingRenamePaperLayout";
			deletePaper = Button(UiText.L("删除图幅…"));
			deletePaper.Tag = "drawingDeletePaperLayout";
			TextBox paperName = new() { Header = UiText.L("图幅名称"), MaxLength = 120, Tag = "drawingRenamePaperLayoutName" };
			TextBlock paperRenameError = new() { TextWrapping = TextWrapping.Wrap, FontSize = UiTypography.Caption };
			Button applyPaperRename = Button(UiText.L("重命名"));
			applyPaperRename.Tag = "drawingRenamePaperLayoutApply";
			Flyout paperRenameFlyout = new()
			{
				Content = new StackPanel { Width = 320, Spacing = 8, Children = { paperName, paperRenameError, applyPaperRename } }
			};
			renamePaper.Flyout = paperRenameFlyout;
			TextBlock deletePaperPrompt = new() { TextWrapping = TextWrapping.Wrap };
			TextBlock paperDeleteError = new() { TextWrapping = TextWrapping.Wrap, FontSize = UiTypography.Caption };
			Button applyPaperDelete = Button(UiText.L("删除图幅"));
			applyPaperDelete.Tag = "drawingDeletePaperLayoutApply";
			Flyout paperDeleteFlyout = new()
			{
				Content = new StackPanel { Width = 345, Spacing = 8, Children = { deletePaperPrompt, paperDeleteError, applyPaperDelete } }
			};
			deletePaper.Flyout = paperDeleteFlyout;
			import = Button(UiText.L("导入样板"));
			export = Button(UiText.L("导出样板"));
			temporaryDraft = new ToggleButton
			{
				Content = UiText.L("定义临时样板"),
				Name = "DrawingTemplateTemporaryDraft",
				Tag = "drawingTemplateTemporaryDraft",
				MinHeight = 32.0
			};
			add = Button(UiText.L("添加字段"));
			add.Tag = "drawingAddField";
			export.Tag = "drawingExportTemplate";
			refresh = Button(UiText.L("刷新列表"));
			combine = Button(UiText.L("组合图幅…"));
			combine.Tag = "drawingCombineLayouts";
			TextBox combinedName = new() { Header = UiText.L("方案名称"), MaxLength = 120, Tag = "drawingCombinedName" };
			ListView sources = new() { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 230, Tag = "drawingCombinedSources" };
			TextBlock combineStatus = new() { FontSize = UiTypography.Caption, TextWrapping = TextWrapping.Wrap };
			Button createCombination = Button(UiText.L("创建多图幅方案"));
			createCombination.Tag = "drawingCreateCombinedScheme";
			StackPanel combinePanel = new() { Spacing = 8, Width = 405 };
			combinePanel.Children.Add(combinedName);
			combinePanel.Children.Add(new TextBlock
			{
				Text = UiText.L("选择来自同一套图框的已校准单图幅样板。每个图幅保留自己的字段位置。"),
				FontSize = UiTypography.Caption,
				TextWrapping = TextWrapping.Wrap
			});
			combinePanel.Children.Add(sources);
			combinePanel.Children.Add(combineStatus);
			combinePanel.Children.Add(createCombination);
			Flyout combineFlyout = new() { Content = combinePanel };
			combine.Flyout = combineFlyout;
			ToolbarFlowPanel toolbarFlowPanel = new ToolbarFlowPanel
			{
				Spacing = 5.0
			};
			array3 = [rename, remove, renamePaper, deletePaper, copy, combine, refresh];
			foreach (Button item in array3)
			{
				toolbarFlowPanel.Children.Add(item);
			}
			var management = new Expander
			{
				Name = "DrawingTemplateManage",
				Tag = "drawingTemplateManage",
				Header = UiText.L("样板管理"),
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				Content = toolbarFlowPanel
			};
			var secondaryActions = new ToolbarFlowPanel { Spacing = 6.0 };
			secondaryActions.Children.Add(import);
			secondaryActions.Children.Add(temporaryDraft);
			secondaryActions.Children.Add(export);
			ToolbarFlowPanel toolbarFlowPanel2 = new ToolbarFlowPanel
			{
				Spacing = 8.0
			};
			toolbarFlowPanel2.Children.Add(save);
			toolbarFlowPanel2.Children.Add(add);
			fieldHeader = new ContentControl
			{
				Tag = "drawingFieldsHeader",
				HorizontalContentAlignment = HorizontalAlignment.Stretch
			};
			fieldScroll = new ScrollViewer
			{
				Content = new Border
				{
					Child = fieldsHost,
					Tag = "DialogScrollGutter",
					Padding = new Thickness(0.0, 0.0, 24.0, 0.0)
				},
				Height = 192.0,
				MinHeight = 36.0,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
				VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
				Tag = "drawingFieldsScroll"
			};
			Grid grid4 = new Grid
			{
				RowSpacing = 4.0
			};
			grid4.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			grid4.RowDefinitions.Add(new RowDefinition
			{
				Height = new GridLength(1.0, GridUnitType.Star)
			});
			grid4.Children.Add(new Border
			{
				Child = fieldHeader,
				Padding = new Thickness(0.0, 0.0, 24.0, 0.0)
			});
			Grid.SetRow(fieldScroll, 1);
			grid4.Children.Add(fieldScroll);
			fieldSurface = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource SubtleBg}' BorderBrush='{ThemeResource CardBorder}' BorderThickness='1' CornerRadius='4' Padding='8' Tag='drawingFieldsSurface' />", RootGrid);
			fieldSurface.Child = grid4;
			fieldEditor = new Grid
			{
				RowSpacing = 4.0,
				Tag = "drawingTemplateFieldEditor"
			};
			fieldEditor.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			fieldEditor.RowDefinitions.Add(new RowDefinition
			{
				Height = new GridLength(1.0, GridUnitType.Star)
			});
			fieldEditor.Children.Add(toolbarFlowPanel2);
			Grid.SetRow(fieldSurface, 1);
			fieldEditor.Children.Add(fieldSurface);
			StackPanel stackPanel4 = new StackPanel
			{
				Spacing = 3.0
			};
			stackPanel4.Children.Add(nameHint);
			stackPanel4.Children.Add(paperLabel);
			int num2 = 0;
			FrameworkElement[] rows = [selectors, stackPanel4, saveFailure, fieldEditor, revisionEditor, secondaryActions, management];
			foreach (FrameworkElement row in rows)
			{
				templateBody.RowDefinitions.Add(new RowDefinition
				{
					Height = row == fieldEditor ? new GridLength(1.0, GridUnitType.Star) : GridLength.Auto
				});
				Grid.SetRow(row, num2++);
				templateBody.Children.Add(row);
			}
			dialogBody = new Grid
			{
				RowSpacing = 7.0
			};
			dialogBody.RowDefinitions.Add(new RowDefinition
			{
				Height = new GridLength(1.0, GridUnitType.Star)
			});
			dialogBody.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			dialogBody.Children.Add(templateBody);
			Grid.SetRow(message, 1);
			dialogBody.Children.Add(message);
			dialog = new ContentDialog
			{
				Title = UiText.L("图框样板定义"),
				CloseButtonText = UiText.L("关闭"),
				Content = dialogBody
			};
			dialog.Resources["ContentDialogMaxWidth"] = 1150.0;
			LocalScrollDialog.Enable(dialog);
			MovableDialog.DragState placement = MovableDialog.Enable(dialog, UiText.L("图框样板定义"));
			flexibleFieldViewport = false;
			fieldThemeIndex = -1;
			fieldTheme = null;
			fieldPalette = null;
			bool firstOpen = true;
			dialog.Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
			{
				RefreshFieldTheme();
				if (!firstOpen)
					return;
				firstOpen = false;
				Control start = list.IsEnabled ? list : fresh;
				start.Focus(FocusState.Keyboard);
			};
			dialog.Closing += (_, _) =>
			{
				if (pick == finishWithoutPicking)
					_drawingTemplateClosing ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			};
			dialog.LayoutUpdated += (object? _, object _) =>
			{
				RefreshFieldTheme();
				if (!flexibleFieldViewport && placement.HasUserSize)
				{
					flexibleFieldViewport = true;
					fieldScroll.Height = double.NaN;
				}
				double num3 = ((flexibleFieldViewport && fieldScroll.ActualHeight > 0.0) ? fieldScroll.ActualHeight : 192.0);
				ScrollBarVisibility scrollBarVisibility = (((double)(editors.Count * 39 - 3) > num3 + 0.5) ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled);
				if (fieldScroll.VerticalScrollBarVisibility != scrollBarVisibility)
				{
					fieldScroll.VerticalScrollBarVisibility = scrollBarVisibility;
				}
			};
			_bookmarkDialog = dialog;
			catalogWarning = "";
			temporaryDraft.Checked += (_, _) => EditState(!busy);
			temporaryDraft.Unchecked += (_, _) => EditState(!busy);
			paperRenameFlyout.Opening += (_, _) =>
			{
				paperName.Text = SelectedLayout()?.Name ?? "";
				paperRenameError.Text = "";
			};
			paperRenameFlyout.Opened += (_, _) =>
			{
				paperName.Focus(FocusState.Programmatic);
				paperName.SelectAll();
			};
			applyPaperRename.Click += (_, _) => RenamePaper();
			paperName.KeyDown += (_, args) =>
			{
				if (args.Key == VirtualKey.Enter)
				{
					args.Handled = true;
					RenamePaper();
				}
			};
			paperDeleteFlyout.Opening += (_, _) =>
			{
				deletePaperPrompt.Text = UiText.LF($"从“{SelectedScheme()?.Name ?? ""}”删除图幅“{SelectedLayout()?.Name ?? ""}”及其字段选区、版次记录区和签章位置？");
				paperDeleteError.Text = "";
			};
			applyPaperDelete.Click += (_, _) =>
			{
				if (busy || SelectedScheme() is not { Shared: true } scheme || SelectedLayout() is not { } layout)
					return;
				try
				{
					int previousIndex = layoutList.SelectedIndex;
					var updated = store.DeletePaperLayout(scheme, layout.Id);
					string? nextLayout = updated.Layouts.Count == 0 ? null : updated.Layouts[Math.Min(previousIndex, updated.Layouts.Count - 1)].Id;
					paperDeleteFlyout.Hide();
					Reload(schemeId: updated.Id, layoutId: nextLayout);
					message.Text = updated.Layouts.Count == 0
						? UiText.L("已删除最后一个图幅。方案已保留，可继续新建图幅。")
						: UiText.LF($"已删除图幅“{layout.Name}”。");
				}
				catch (Exception error)
				{
					paperDeleteError.Text = DrawingTemplateError(error);
					Logger.Exception("Drawing paper layout deletion", error);
				}
			};
			void RenamePaper()
			{
				if (busy || SelectedScheme() is not { Shared: true } scheme || SelectedLayout() is not { } layout)
					return;
				try
				{
					string name = paperName.Text.Trim();
					if (name.Length == 0)
					{
						paperRenameError.Text = UiText.L("请填写图幅名称。");
						return;
					}
					var updated = store.RenamePaperLayout(scheme, layout.Id, name);
					paperRenameFlyout.Hide();
					Reload(schemeId: updated.Id, layoutId: layout.Id, layoutRenamed: true);
					message.Text = UiText.LF($"图幅名称已更新为“{name}”。");
				}
				catch (Exception error)
				{
					paperRenameError.Text = DrawingTemplateError(error);
					Logger.Exception("Drawing paper layout rename", error);
				}
			}
			list.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
			{
				if (!busy && !reloading && SelectedScheme() != null)
				{
					SelectLayout();
					LoadSelectedLayout();
				}
			};
			layoutList.SelectionChanged += (_, _) =>
			{
				if (!busy && !reloading && SelectedScheme() != null)
					LoadSelectedLayout();
			};
			newPaper.Flyout = DrawingNewPaperLayoutFlyout.Create(store, SelectedScheme,
				() => Current() ? referencePaper : null, (result, copied) =>
				{
					Reload(schemeId: result.Scheme.Id, layoutId: result.Layout.Id);
					if (copied)
						message.Text = UiText.L("已复制坐标到新图幅，请核对各字段区域。");
				}, DrawingTemplateError);
			combineFlyout.Opening += (_, _) =>
			{
				combinedName.Text = "";
				combineStatus.Text = "";
				sources.ItemsSource = catalogSchemes.Where(scheme => !scheme.Shared)
					.SelectMany(scheme => scheme.Layouts).Where(layout => layout.Paper != null).Select(layout => layout.Template!)
					.Select(template => new ListViewItem { Content = DrawingTemplateDisplayName(template), Tag = template }).ToArray();
			};
			createCombination.Click += (_, _) =>
			{
				try
				{
					if (string.IsNullOrWhiteSpace(combinedName.Text))
						throw new IOException(UiText.L("请填写样板名称。"));
					var selected = sources.SelectedItems.OfType<ListViewItem>().Select(item => (DrawingInfoTemplate)item.Tag).ToArray();
					string schemeId = store.CombineCalibratedLayouts(combinedName.Text, selected);
					combineFlyout.Hide();
					Reload(schemeId: schemeId);
					message.Text = UiText.L("多图幅方案已创建，原样板已保留。");
				}
				catch (Exception error)
				{
					combineStatus.Text = DrawingTemplateError(error);
				}
			};
			refresh.Click += (object _, RoutedEventArgs _) =>
			{
				if (busy)
				{
					return;
				}
				try
				{
					Reload(loaded?.Id, SelectedScheme()?.Id, SelectedLayout()?.Id, preserveDraft: true);
					message.Text = ((catalogWarning.Length > 0) ? catalogWarning : UiText.LF($"已刷新，共 {list.Items.Count} 个样板。"));
				}
				catch (Exception error)
				{
					message.Text = UiText.L("样板操作失败：") + DrawingTemplateError(error);
				}
			};
			button.Click += (object _, RoutedEventArgs _) =>
			{
				ConfirmName();
			};
			createName.KeyDown += (object _, KeyRoutedEventArgs e) =>
			{
				if (e.Key == VirtualKey.Enter)
				{
					e.Handled = true;
					ConfirmName();
				}
			};
			fresh.Click += (object _, RoutedEventArgs _) =>
			{
				AskName("new", fresh);
			};
			save.Click += (_, _) => Save(asCopy: false);
			copy.Click += (object _, RoutedEventArgs _) =>
			{
				AskName("copy", copy);
			};
			rename.Click += (object _, RoutedEventArgs _) =>
			{
				if (!busy && SelectedScheme() is { } scheme)
				{
					renameName.Text = scheme.Name;
				}
			};
			button2.Click += (object _, RoutedEventArgs _) =>
			{
				if (busy || SelectedScheme() is not { } scheme)
				{
					return;
				}
				try
				{
					if (string.IsNullOrWhiteSpace(renameName.Text))
					{
						throw new IOException(UiText.L("请填写样板名称。"));
					}
					if (scheme.Shared)
					{
						store.RenameSharedScheme(scheme.Id, scheme.Revision, renameName.Text);
						Reload(schemeId: scheme.Id, layoutId: SelectedLayout()?.Id);
					}
					else if (loaded != null)
					{
						loaded = store.Rename(loaded, renameName.Text);
						Reload(loaded.Id);
					}
					saveFailure.IsOpen = false;
					renameFlyout.Hide();
					message.Text = UiText.L("样板已重命名；已有图幅对应关系保持有效。");
				}
				catch (Exception error)
				{
					saveFailure.Title = UiText.L("样板未保存");
					saveFailure.Message = DrawingTemplateError(error);
					saveFailure.IsOpen = true;
					message.Text = UiText.L("样板操作失败：") + DrawingTemplateError(error);
				}
			};
			remove.Click += (object _, RoutedEventArgs _) =>
			{
				try
				{
					if (busy || SelectedScheme() is not { } scheme)
						return;
					if (scheme.Shared)
						store.DeleteEmptySharedScheme(scheme.Id, scheme.Revision);
					else if (loaded != null)
						store.Delete(loaded.Id, loaded.Revision);
					Reload();
					Reset();
					ShowFields();
					message.Text = UiText.L("样板已删除；已导出的结果文件不受影响。");
				}
				catch (Exception ex3)
				{
					message.Text = UiText.L("样板操作失败：") + ex3.Message;
				}
			};
			pickHistory.Click += (_, _) => BeginPick(-3);
			clearHistory.Click += (object _, RoutedEventArgs _) =>
			{
				if (!busy)
				{
					historyRegion = null;
					ShowFields();
				}
			};
			historyOrder.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
			{
				ToolTipService.SetToolTip(historyOrder, historyOrder.SelectedItem);
			};
			add.Click += (object _, RoutedEventArgs _) =>
			{
				if (!busy && editors.Count < 32)
				{
					var field = new DrawingFieldEditor("field" + Guid.NewGuid().ToString("N"),
						UiText.L("自定义字段"), required: false, singleLine: true, "");
					editors.Add(field);
					ShowFields();
					DispatcherQueue.TryEnqueue(() =>
					{
						if (!field.Name.IsLoaded || busy)
							return;
						field.Name.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
						field.Name.Focus(FocusState.Programmatic);
						field.Name.SelectAll();
					});
				}
			};
			import.Click += async (object _, RoutedEventArgs _) =>
			{
				if (busy)
				{
					return;
				}
				busy = true;
				EditState(enabled: false);
				try
				{
					string text = Win32FileDialog.OpenFile(WindowNative.GetWindowHandle(this), null, UiText.L("图框样板"), "*.json", UiText.L("导入图框样板"));
					if (text != null)
					{
						if (new FileInfo(text).Length > DrawingTemplateStore.MaximumFileBytes)
						{
							throw new IOException(UiText.L("样板文件超过 1 MiB。"));
						}
						byte[] bytes = await File.ReadAllBytesAsync(text, workflow.Token);
						workflow.Token.ThrowIfCancellationRequested();
						var imported = store.ImportWithSelection(bytes);
						if (imported.SchemeId is { } schemeId)
						{
							Reload(schemeId: schemeId);
							message.Text = UiText.L("已导入为独立样板，未覆盖原有样板。");
						}
						else if (imported.Templates.FirstOrDefault() is { } first)
						{
							Reload(first.Id);
							message.Text = UiText.L("已导入为独立样板，未覆盖原有样板。");
						}
						else
						{
							message.Text = UiText.CurrentLanguage == "en-US"
								? "Shared template saved. It contains no recognition layout supported by this reader."
								: "已保留共享样板。此目录没有当前阅读器可执行的识别布局。";
						}
					}
				}
				catch (Exception ex3)
				{
					message.Text = UiText.L("样板操作失败：") + ex3.Message;
				}
				finally
				{
					busy = false;
					EditState(enabled: true);
				}
			};
			export.Click += async (object _, RoutedEventArgs _) => await Export();
			try
			{
				if (document != null)
				{
					SetAnnotTool(null);
					_bookmarkRegions = new List<PdfRect>();
					_bookmarkRegionCaptions = null;
					_bookmarkRegisteredRegions.Clear();
					using (await PdfiumGate.EnterAsync(workflow.Token))
					{
						if (!Current())
						{
							return;
						}
						_bookmarkReferenceFrame = (referenceFrame = VisibleBookmarkFrame(document, referencePage));
						referencePaper = DrawingTemplatePaper.FromGeometry(DrawingFolderPageGeometryReader.Read(document, referencePage));
					}
					_bookmarkPlacement = new RegionBookmarkPlacement();
				}
				Reset();
				Reload();
				ShowFields();
				if (catalogWarning.Length > 0)
				{
					message.Text = catalogWarning;
				}
				EditState(enabled: true);
				while (!workflow.IsCancellationRequested && !_shutdownRequested)
				{
					pick = finishWithoutPicking;
					await DialogHost.ShowAsync(dialog, RootGrid);
					if (busy)
					{
						workflow.Cancel();
						while (busy)
						{
							await Task.Delay(20);
						}
						break;
					}
					if (pick == finishWithoutPicking || !Current())
					{
						break;
					}
					if (_page == referencePage)
					{
						viewport = CaptureRegionViewport();
					}
					else
					{
						RestoreRegionViewport(viewport);
					}
					RefreshPickRegions(pick);
					_bookmarkPickSession = session;
					_bookmarkPickDocument = document;
					_bookmarkPickPage = referencePage;
					_bookmarkPickVersion = version;
					_bookmarkPick = new TaskCompletionSource<PdfRect?>(TaskCreationOptions.RunContinuationsAsynchronously);
					DrawBookmarkRegions();
					UpdatePageCursor();
					TxtStatus.Text = ((pick == -3) ? UiText.L("框选版次记录表或版次列；中键平移，Esc 取消。") : UiText.L("框选字段正文；避开字段标签和版本三角框。"));
					PdfRect? pdfRect = await _bookmarkPick.Task;
					if (pdfRect.HasValue && Current())
					{
						PdfRect value = RegionBookmarkLayout.ToDisplay(pdfRect.Value, _bookmarkReferenceFrame.Value);
						if (loaded is { SharedLayout: null })
							pickedLegacyPaper = referencePaper;
						if (pick == -3)
						{
							historyRegion = StorePickedRegion(value, HistoryAnchor());
						}
						else if (pick >= 0 && pick < editors.Count)
						{
							var field = editors[pick];
							field.RegionFromCornerMm = StorePickedRegion(value, FieldAnchor(field));
							message.Text = "";
						}
					}
					RefreshPickRegions();
					if (Current() && _page == referencePage)
					{
						viewport = CaptureRegionViewport();
					}
					ShowFields();
					DrawBookmarkRegions();
				}
			}
			catch (OperationCanceledException)
			{
				TxtStatus.Text = UiText.L("识别已取消或文档已改变。");
			}
			catch (Exception ex2)
			{
				TxtStatus.Text = UiText.L("图纸信息识别失败：") + ex2.Message;
				Logger.Exception("Drawing information workflow", ex2);
			}
			finally
			{
				createFlyout.Hide();
				renameFlyout.Hide();
				workflow.Cancel();
				CancelBookmarkPick();
				_bookmarkRegions.Clear();
				_bookmarkRegionCaptions = null;
				_bookmarkRegisteredRegions.Clear();
				_bookmarkReferenceFrame = null;
				_regionDialogOpen = false;
				_bookmarkDialog = null;
				_regionWorkflowCancel = null;
				_bookmarkViewportHold = hold;
				BtnBmRegion.Content = UiText.L("从区域生成…");
				if (session == _s)
				{
					SetCursorMode(previousMode);
					if (previousTool != null)
					{
						SetAnnotTool(previousTool);
					}
				}
			}
		}
		finally
		{
			if (workflow != null)
			{
				((IDisposable)workflow).Dispose();
			}
			TaskCompletionSource? closing = _drawingTemplateClosing;
			_drawingTemplateClosing = null;
			closing?.TrySetResult();
		}
		void AskName(string action, FrameworkElement anchor)
		{
			if (!busy)
			{
				createAction = action;
				createError.Text = "";
				createName.Text = action == "copy" ? draftName : "";
				createFlyout.ShowAt(anchor);
			}
		}
		static Button Button(string text)
		{
			return new Button
			{
				Content = text,
				Padding = new Thickness(10.0, 5.0, 10.0, 5.0),
				FontSize = UiTypography.Compact
			};
		}
		static void Cell(Grid row, FrameworkElement element, int column)
		{
			Grid.SetColumn(element, column);
			element.VerticalAlignment = VerticalAlignment.Center;
			row.Children.Add(element);
		}
		void ConfirmName()
		{
			string text = createName.Text.Trim();
			if (text.Length == 0)
			{
				createError.Text = UiText.L("请填写样板名称。");
				return;
			}
			if (createAction == "copy")
			{
				createFlyout.Hide();
				draftName = text;
				Save(asCopy: true);
				return;
			}
			try
			{
				var scheme = store.CreateSharedScheme(text);
				Reload(schemeId: scheme.Id);
				advanceToPaper = true;
				createFlyout.Hide();
			}
			catch (Exception error)
			{
				createError.Text = DrawingTemplateError(error);
				Logger.Exception("Drawing scheme creation", error);
			}
		}
		bool Current()
		{
			if (document != null && !_shutdownRequested && !workflow.IsCancellationRequested && session == _s && document == session.Doc && !document.IsDisposed)
			{
				return document.ContentVersion == version;
			}
			return false;
		}
		void BeginPick(int index)
		{
			if (busy)
				return;
			if (!CanPickReference())
			{
				message.Text = document == null
					? UiText.L("请先打开参考 PDF 页面，再框选读取区域。")
					: !Current() || referenceFrame is not { IsValid: true } || referencePaper == null
						? UiText.L("参考 PDF 页面已变化，请重新打开图框样板定义后再框选。")
						: UiText.L("当前 PDF 页的尺寸或方向与所选图幅不匹配。请打开匹配的 PDF 页面后再框选。");
				if (index >= 0)
					message.Text += " " + UiText.L("也可通过本行的“编辑”输入坐标。");
				return;
			}
			pick = index;
			dialog.Hide();
		}
		DrawingInfoTemplate Draft(string? exportName = null)
		{
			omittedFields = "";
			string text = (exportName ?? loaded?.Name ?? draftName).Trim();
			if (text.Length == 0)
			{
				throw new IOException(UiText.L("请填写样板名称。"));
			}
			if (editors.Count == 0)
			{
				throw new IOException(UiText.L("请至少定义一个字段。"));
			}
			foreach (DrawingFieldEditor item2 in editors)
			{
				if (string.IsNullOrWhiteSpace(item2.Name.Text))
				{
					throw new IOException(UiText.L("请填写每个字段的名称。"));
				}
				try
				{
					if (item2.Pattern.Length > 0)
					{
						new Regex(item2.Pattern, RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50L));
					}
				}
				catch (Exception ex3) when ((ex3 is ArgumentException || ex3 is NotSupportedException))
				{
					throw new IOException(UiText.LF($"字段“{item2.Name.Text}”的校验规则无效，请清空规则或修改高级设置。"));
				}
			}
			var array5 = editors.Where(f => f.Required.IsChecked == true && !f.RegionFromCornerMm.HasValue).ToArray();
			if (array5.Length != 0)
			{
				throw new IOException(UiText.L("请设置以下必填字段的读取区域：") + string.Join("、", array5.Select((DrawingFieldEditor f) => f.Name.Text)));
			}
			omittedFields = string.Join("、", editors.Where(f => !f.RegionFromCornerMm.HasValue).Select(f => f.Name.Text));
			var fields = editors.Where(f => f.RegionFromCornerMm.HasValue)
				.Select(f => new DrawingInfoField(f.Key, f.Name.Text, f.RegionFromCornerMm!.Value,
					f.Required.IsChecked == true, f.MultiLine.IsChecked != true, f.Pattern)).ToArray();
			if (loaded == null && !CanPickReference())
				throw new OperationCanceledException();
			if (fields.Length == 0)
			{
				throw new IOException(UiText.L("请至少设置一个字段的读取区域。"));
			}
			string revisionKey = loaded?.RevisionHistory?.RevisionFieldKey ?? "revision";
			if (historyRegion.HasValue && !fields.Any(f => f.Key == revisionKey))
			{
				throw new IOException(UiText.L("设置版次记录表时，请同时框选版本字段。"));
			}
			if (pickedLegacyPaper is { } paper)
			{
				bool InsideReference(PdfRect stored) =>
					InsideDrawingPaper(ToAnchorMillimeters(stored, "bottomRight", paper), "bottomRight", paper);
				if (fields.Any(field => !InsideReference(field.RegionFromCornerMm)))
					throw new IOException(UiText.L("字段选区超出参考页范围，请重新框选。"));
				if (historyRegion is { } selectedHistory && !InsideReference(selectedHistory))
					throw new IOException(UiText.L("版次记录表选区超出参考页范围，请重新框选。"));
			}
			var draft = (loaded ?? new DrawingInfoTemplate()) with
			{
				Name = text,
				DefinitionPaper = CoordinatePaper(),
				Fields = fields,
				RevisionHistory = historyRegion is { } history
					? new DrawingRevisionHistoryTemplate(history, revisionKey, historyOrder.SelectedIndex == 0, historyFirst.Text.Trim())
					: null
			};
			DrawingTemplateRules.Validate(draft);
			return draft;
		}
		void EditState(bool enabled)
		{
			var scheme = SelectedScheme();
			var layout = SelectedLayout();
			bool hasScheme = scheme != null;
			bool canDefineLayout = CanDefineSelectedLayout();
			bool canUseDraft = !hasScheme && document != null;
			bool showDraft = canUseDraft && temporaryDraft.IsChecked == true;
			bool showFields = showDraft || loaded != null || canDefineLayout;
			bool layoutEditable = enabled && (loaded != null || canDefineLayout);
			bool editable = layoutEditable || (enabled && showDraft);
			bool canExport = showDraft || scheme?.Layouts.Count > 0;

			selectors.ColumnDefinitions[2].MinWidth = hasScheme ? 180.0 : 0.0;
			selectors.ColumnDefinitions[2].Width = hasScheme ? new GridLength(0.8, GridUnitType.Star) : new GridLength(0);
			layoutList.Visibility = newPaper.Visibility = hasScheme ? Visibility.Visible : Visibility.Collapsed;
			fieldEditor.Visibility = revisionEditor.Visibility = paperLabel.Visibility = showFields ? Visibility.Visible : Visibility.Collapsed;
			temporaryDraft.Visibility = canUseDraft ? Visibility.Visible : Visibility.Collapsed;
			save.Visibility = showDraft ? Visibility.Collapsed : Visibility.Visible;
			export.Visibility = canExport ? Visibility.Visible : Visibility.Collapsed;
			templateBody.MinWidth = dialogBody.MinWidth = showFields ? 860.0 : hasScheme ? 730.0 : 540.0;
			if (!hasScheme)
			{
				nameHint.Text = showDraft ? UiText.L("框选所需字段后，导出为图框样板文件。") : catalogSchemes.Count == 0
					? UiText.L("新建图框方案，或导入已有样板。") : UiText.L("选择已有方案，或新建图框方案。");
			}
			else if (layout == null)
			{
				nameHint.Text = scheme!.Layouts.Count == 0 ? UiText.L("请先新建图幅。") : UiText.L("请选择图幅，或新建图幅。");
			}
			nameHint.Visibility = nameHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

			list.IsEnabled = enabled && catalogSchemes.Count > 0;
			layoutList.IsEnabled = enabled && scheme?.Layouts.Count > 0;
			fresh.IsEnabled = import.IsEnabled = refresh.IsEnabled = combine.IsEnabled = enabled;
			temporaryDraft.IsEnabled = enabled;
			export.IsEnabled = enabled && canExport;
			newPaper.IsEnabled = enabled && scheme != null;
			renamePaper.IsEnabled = deletePaper.IsEnabled = enabled && scheme is { Shared: true } && SelectedLayout() != null;
			save.IsEnabled = layoutEditable;
			add.IsEnabled = historyOrder.IsEnabled = historyFirst.IsEnabled = editable;
			copy.IsEnabled = layoutEditable && scheme is { Shared: false };
			clearHistory.IsEnabled = editable && historyRegion.HasValue;
			rename.IsEnabled = enabled && scheme != null;
			remove.IsEnabled = enabled && (scheme is { Shared: false } && loaded != null ||
				scheme is { Shared: true, Layouts.Count: 0 });
			pickHistory.IsEnabled = editable;
			fieldsHost.IsHitTestVisible = editable;
			dialog.CloseButtonText = (enabled ? UiText.L("关闭") : UiText.L("取消操作并关闭"));
		}
		async Task Export()
		{
			if (busy)
			{
				return;
			}
			saveFailure.IsOpen = false;
			busy = true;
			EditState(enabled: false);
			try
			{
				var scheme = SelectedScheme();
				bool viewOnly = scheme is { Shared: true } && loaded == null;
				if (!viewOnly && loaded == null && document == null)
				{
					throw new IOException(UiText.L("请先打开 PDF"));
				}
				string? defaultName = loaded == null && string.IsNullOrWhiteSpace(draftName)
					? UiText.L("图框样板")
					: null;
				DrawingInfoTemplate? template = viewOnly ? null : Draft(defaultName);
				string? path = await FilePickers.PickSaveAsync(this, null, PdfAssembly.SafeFileName(scheme?.Name ?? template!.Name),
					"保存", UiText.L("图框样板"), ".json");
				if (path != null)
				{
					workflow.Token.ThrowIfCancellationRequested();
					byte[] bytes = template != null ? store.Export(template) : store.ExportSharedScheme(scheme!.Id, scheme.Revision);
					await File.WriteAllBytesAsync(path, bytes, workflow.Token);
					message.Text = UiText.L("图框样板已导出。");
				}
			}
			catch (OperationCanceledException)
			{
				message.Text = UiText.L("操作已取消。");
			}
			catch (Exception error)
			{
				saveFailure.Title = UiText.L("样板未导出");
				saveFailure.Message = DrawingTemplateError(error);
				saveFailure.IsOpen = true;
				message.Text = "";
				Logger.Exception("Drawing template export", error);
			}
			finally
			{
				busy = false;
				EditState(enabled: true);
			}
		}
		void Load(DrawingInfoTemplate drawingInfoTemplate)
		{
			saveFailure.IsOpen = false;
			pickedLegacyPaper = null;
			loaded = drawingInfoTemplate;
			draftName = drawingInfoTemplate.Name;
			nameHint.Text = loaded.SharedLayout == null
				? UiText.L("保存将更新当前方案；更改名称请使用“重命名样板”。")
				: UiText.L("保存将更新当前图幅。") + (CanPickReference() ? "" : " " + UiText.L("打开匹配此图幅的 PDF 后可重新框选。"));
			editors.Clear();
			DrawingRevisionHistoryTemplate revisionHistory = drawingInfoTemplate.RevisionHistory;
			historyRegion = revisionHistory?.RegionFromCornerMm;
			ComboBox comboBox = historyOrder;
			DrawingRevisionHistoryTemplate? revisionHistory2 = drawingInfoTemplate.RevisionHistory;
			comboBox.SelectedIndex = (((object)revisionHistory2 != null && !revisionHistory2.NewestFirst) ? 1 : 0);
			historyFirst.Text = drawingInfoTemplate.RevisionHistory?.FirstRevision ?? "";
			DrawingInfoField[] fields = drawingInfoTemplate.Fields;
			foreach (DrawingInfoField drawingInfoField in fields)
			{
				editors.Add(new DrawingFieldEditor(drawingInfoField.Key, drawingInfoField.Name, drawingInfoField.Required, drawingInfoField.SingleLine, drawingInfoField.Pattern)
				{
					RegionFromCornerMm = drawingInfoField.RegionFromCornerMm
				});
			}
			ShowFields();
			message.Text = UiText.L("已载入样板；可修改字段后保存。目录导出和书签生成使用已保存样板。");
		}
		void NewFields()
		{
			editors.Clear();
			editors.Add(new DrawingFieldEditor("drawingNumber", UiText.L("图号"), required: true, singleLine: true, ""));
			editors.Add(new DrawingFieldEditor("drawingTitle", UiText.L("图名"), required: true, singleLine: true, ""));
			editors.Add(new DrawingFieldEditor("revision", UiText.L("版本"), required: true, singleLine: true, ""));
		}
		void RefreshFieldTheme()
		{
			ElementTheme actualTheme = RootGrid.ActualTheme;
			if (fieldThemeIndex != CmbTheme.SelectedIndex || fieldTheme != actualTheme || (object)fieldPalette != _coolGrayPalette)
			{
				fieldThemeIndex = CmbTheme.SelectedIndex;
				fieldTheme = actualTheme;
				fieldPalette = _coolGrayPalette;
				fieldSurface.RequestedTheme = ((actualTheme == ElementTheme.Dark) ? ElementTheme.Light : ElementTheme.Dark);
				fieldSurface.RequestedTheme = actualTheme;
				if (editors.Count <= 5)
				{
					fieldScroll.ChangeView(null, 0.0, null, disableAnimation: true);
				}
			}
		}
		void RefreshPickRegions(int active = -2)
		{
			if (referenceFrame is { } frame && referencePaper is { } paper)
			{
				_bookmarkRegions = [];
				var captions = new List<BookmarkRegionCaption>();
				for (int index = 0; index < editors.Count; index++)
				{
					var field = editors[index];
					if (field.RegionFromCornerMm is not { } region)
						continue;
					AppendRegion(region, FieldAnchor(field), $"{index + 1} · {field.Name.Text}", index == active);
				}
				if (historyRegion is { } history)
					AppendRegion(history, HistoryAnchor(), UiText.L("版次记录表（可选）"), active == -3);
				_bookmarkRegionCaptions = captions.ToArray();

				void AppendRegion(PdfRect region, string anchor, string label, bool selected)
				{
					var physical = new DrawingSharedRegion(anchor, ToAnchorMillimeters(region, anchor, CoordinatePaper()));
					var display = physical.ToDisplay(frame.DisplayWidth, frame.DisplayHeight, paper.UserUnit);
					_bookmarkRegions.Add(RegionBookmarkLayout.FromDisplay(display, frame));
					captions.Add(new BookmarkRegionCaption(label, selected));
				}
			}
		}
		DrawingTemplateStore.Scheme? SelectedScheme() =>
			list.SelectedIndex >= 0 && list.SelectedIndex < catalogSchemes.Count ? catalogSchemes[list.SelectedIndex] : null;

		DrawingTemplateStore.Layout? SelectedLayout()
		{
			var scheme = SelectedScheme();
			return scheme != null && layoutList.SelectedIndex >= 0 && layoutList.SelectedIndex < scheme.Layouts.Count
				? scheme.Layouts[layoutList.SelectedIndex] : null;
		}

		bool CanDefineSelectedLayout() => SelectedLayout() is { Template: null, SupportsRecognitionEditing: true } && CanPickReference();

		bool CanPickReference()
		{
			if (!Current() || referenceFrame is not { IsValid: true } || referencePaper is not { } paper)
				return false;
			if (loaded?.SharedLayout is { } shared)
				return shared.Matches(paper.WidthMm, paper.HeightMm, paper.VisibleWidthMm, paper.VisibleHeightMm);
			var scheme = SelectedScheme();
			return scheme is not { Shared: true } || (SelectedLayout() is { } layout && MatchingLayout(scheme, paper)?.Id == layout.Id);
		}

		static DrawingTemplateStore.Layout? MatchingLayout(DrawingTemplateStore.Scheme scheme, DrawingTemplatePaper paper)
		{
			try
			{
				return DrawingTemplateStore.FindMatchingLayout(scheme, paper);
			}
			catch (InvalidDataException)
			{
				return null;
			}
		}

		void SelectLayout(string? layoutId = null, string? projectionId = null)
		{
			var scheme = SelectedScheme();
			reloading = true;
			try
			{
				layoutList.IsDropDownOpen = false;
				layoutList.ItemsSource = scheme?.Layouts.Select(layout =>
				{
					string title = scheme.Shared ? layout.Name : DrawingTemplatePaperLabel(layout.Paper, includeCustomDimensions: true);
					string direction = layout.Orientation switch
					{
						"landscape" => " · " + UiText.L("横向"),
						"portrait" => " · " + UiText.L("纵向"),
						_ => ""
					};
					return title + direction + (layout.State == DrawingTemplateStore.LayoutState.Ready ? "" : " · " + LayoutStatus(layout.State));
				}).ToArray();
				if (scheme == null || scheme.Layouts.Count == 0)
				{
					layoutList.SelectedIndex = -1;
					return;
				}
				int index = scheme.Layouts.ToList().FindIndex(layout =>
					(layoutId != null && layout.Id == layoutId) || (projectionId != null && layout.Template?.Id == projectionId));
				if (index < 0 && referencePaper is { } paper)
				{
					try
					{
						if (DrawingTemplateStore.FindMatchingLayout(scheme, paper) is { } match)
							index = scheme.Layouts.ToList().IndexOf(match);
					}
					catch (InvalidDataException)
					{
						layoutList.SelectedIndex = -1;
						return;
					}
				}
				if (index < 0)
					index = scheme.Layouts.ToList().FindIndex(layout => layout.Template != null);
				layoutList.SelectedIndex = Math.Max(index, 0);
			}
			finally
			{
				reloading = false;
			}
		}

		void LoadSelectedLayout()
		{
			var layout = SelectedLayout();
			if (layout?.Template is { } template)
			{
				Load(template);
			}
			else
			{
				loaded = null;
				pickedLegacyPaper = null;
				draftName = SelectedScheme()?.Name ?? "";
				bool canDefine = CanDefineSelectedLayout();
				historyRegion = null;
				historyFirst.Text = "";
				historyOrder.SelectedIndex = 0;
				editors.Clear();
				saveFailure.IsOpen = false;
				nameHint.Text = canDefine ? UiText.L("保存将更新当前图幅。") : "";
				if (canDefine)
					NewFields();
				ShowFields();
				message.Text = layout switch
				{
					null => "",
					_ when canDefine => UiText.L("请框选当前图幅的字段区域并保存。"),
					{ SupportsRecognitionEditing: true } => UiText.L("打开匹配此图幅的 PDF 后可框选字段。"),
					_ => LayoutStatus(layout.State)
				};
			}
			EditState(!busy);
		}

		static string LayoutStatus(DrawingTemplateStore.LayoutState state) => state switch
		{
			DrawingTemplateStore.LayoutState.StampOnly => UiText.L("仅签章"),
			DrawingTemplateStore.LayoutState.Unsupported => UiText.L("识别规则不受支持"),
			_ => UiText.L("未定义识别区")
		};

		void Reload(string? selected = null, string? schemeId = null, string? layoutId = null,
			bool preserveDraft = false, bool layoutRenamed = false)
		{
			DrawingTemplateStore.Catalog catalog = store.ReadCatalog();
			catalogWarning = ((catalog.UnreadableFiles.Count == 0) ? "" : (UiText.L("旧版或无效样板不再加载，请重新定义。已保留原文件：") + string.Join("、", catalog.UnreadableFiles)));
			reloading = true;
			try
			{
				list.IsDropDownOpen = false;
				if (list.FocusState != FocusState.Unfocused)
				{
					dialog.Focus(FocusState.Programmatic);
				}
				list.SelectedIndex = -1;
				catalogSchemes = catalog.Schemes;
				list.ItemsSource = catalogSchemes.Select(scheme => UiText.LF($"{scheme.Name} · {scheme.Layouts.Count} 个图幅")).ToArray();
				list.SelectedIndex = catalogSchemes.ToList().FindIndex(scheme =>
					(schemeId != null && scheme.Id == schemeId) ||
					(selected != null && scheme.Layouts.Any(layout => layout.Template?.Id == selected)));
				list.PlaceholderText = catalogSchemes.Count == 0 ? UiText.L("暂无已保存方案") : UiText.L("选择方案");
			}
			finally
			{
				reloading = false;
			}
			SelectLayout(layoutId, selected);
			var currentLayout = SelectedLayout();
			bool sameDraft = preserveDraft && loaded != null && currentLayout?.Template is { } template &&
				template.Id == loaded.Id && template.Revision == loaded.Revision;
			if (layoutRenamed && currentLayout != null && currentLayout.Id == layoutId)
			{
				loaded = currentLayout.Template;
				draftName = loaded?.Name ?? SelectedScheme()?.Name ?? "";
				sameDraft = true;
			}
			if (SelectedScheme() != null && !sameDraft)
				LoadSelectedLayout();
			else
				EditState(!busy);
		}
		void Reset()
		{
			saveFailure.IsOpen = false;
			message.Text = "";
			loaded = null;
			pickedLegacyPaper = null;
			SelectLayout();
			historyRegion = null;
			historyOrder.SelectedIndex = 0;
			historyFirst.Text = "";
			draftName = "";
			NewFields();
			EditState(!busy);
		}
		static Grid Row()
		{
			Grid grid7 = new Grid
			{
				ColumnSpacing = 5.0,
				MinHeight = 36.0
			};
			bool flag = UiText.CurrentLanguage == "en-US";
			GridLength[] widths =
			{
				new GridLength(25.0),
				new GridLength(1.0, GridUnitType.Star),
				new GridLength(flag ? 64 : 36),
				new GridLength(flag ? 66 : 36),
				new GridLength(flag ? 116 : 92),
				new GridLength(flag ? 70 : 62),
				new GridLength(32.0)
			};
			foreach (var width in widths)
			{
				grid7.ColumnDefinitions.Add(new ColumnDefinition
				{
					Width = width
				});
			}
			return grid7;
		}
		void Save(bool asCopy)
		{
			if (busy || (asCopy && loaded?.SharedLayout != null))
			{
				return;
			}
			saveFailure.IsOpen = false;
			busy = true;
			EditState(enabled: false);
			message.Text = (asCopy ? UiText.L("正在另存样板…") : UiText.L("正在保存样板…"));
			try
			{
				DrawingInfoTemplate drawingInfoTemplate = Draft();
				if (asCopy)
				{
					drawingInfoTemplate = drawingInfoTemplate with
					{
						Id = Guid.NewGuid().ToString("N"),
						Revision = 1,
						Name = draftName
					};
				}
				workflow.Token.ThrowIfCancellationRequested();
				string text = loaded?.Id;
				loaded = !asCopy && loaded == null && CanDefineSelectedLayout() && SelectedScheme() is { Shared: true } scheme
					? store.SaveUndefinedLayout(scheme, SelectedLayout()!.Id, drawingInfoTemplate)
					: store.Save(drawingInfoTemplate, asCopy ? ((int?)null) : loaded?.Revision);
				loaded = store.Get(loaded.Id, loaded.Revision);
				Reload(loaded.Id);
				message.Text = UiText.LF($"已保存“{loaded.Name}” · 版本 {loaded.Revision}") + ((text != null && loaded.Id != text) ? UiText.L("；已创建新样板，原样板保持不变。") : "") + ((omittedFields.Length == 0) ? "" : (UiText.L("；已忽略未框选的可选字段：") + omittedFields)) + ((catalogWarning.Length == 0) ? "" : ("\n" + catalogWarning));
			}
			catch (OperationCanceledException)
			{
				message.Text = UiText.L("操作已取消。");
			}
			catch (Exception ex4)
			{
				message.Text = UiText.L("样板保存失败：") + DrawingTemplateError(ex4);
				saveFailure.Title = UiText.L("样板未保存");
				saveFailure.Message = DrawingTemplateError(ex4);
				saveFailure.IsOpen = true;
				Logger.Exception("Drawing template save", ex4);
			}
			finally
			{
				busy = false;
				EditState(enabled: true);
			}
		}
		void ShowFields()
		{
			ShowPaper();
			foreach (var existing in fieldsHost.Children.OfType<Grid>())
				existing.Children.Clear();
			fieldsHost.Children.Clear();
			var header = Row();
			string[] headings = ["#", UiText.L("字段名称"), UiText.L("必填"), UiText.L("多行"),
				UiText.L("读取区域"), "", ""];
			for (int column = 0; column < headings.Length; column++)
			{
				Cell(header, new TextBlock
				{
					Text = headings[column],
					FontSize = UiTypography.Caption,
					TextWrapping = TextWrapping.Wrap
				}, column);
			}
			fieldHeader.Content = header;
			string? currentLayoutId = SelectedLayout()?.Id;
			var regionSources = SelectedScheme()?.Layouts.Where(layout => layout.Id != currentLayoutId &&
				layout.Template?.SharedLayout is { Regions.Count: > 0 }).ToArray() ?? [];
			for (int rowIndex = 0; rowIndex < editors.Count; rowIndex++)
			{
				int index = rowIndex;
				var field = editors[index];
				var pickField = Button(PickFieldLabel(field));
				pickField.HorizontalAlignment = HorizontalAlignment.Stretch;
				pickField.Padding = new Thickness(4, 3, 4, 3);
				pickField.Tag = field.Key;
				pickField.Click += (_, _) => BeginPick(index);

				var delete = Button("×");
				delete.Tag = "drawingDelete:" + field.Key;
				delete.Padding = new Thickness(3);
				AutomationProperties.SetName(delete, UiText.L("删除字段"));
				ToolTipService.SetToolTip(delete, UiText.L("删除字段"));
				delete.Click += (_, _) =>
				{
					if (busy)
						return;
					editors.RemoveAt(index);
					ShowFields();
				};

				field.Name.Tag = "drawingFieldName:" + field.Key;
				field.Required.Tag = "drawingRequired:" + field.Key;
				field.MultiLine.Tag = "drawingMultiLine:" + field.Key;
				ToolTipService.SetToolTip(field.MultiLine, UiText.L("默认按单行识别；选框内有多行文字时勾选。"));
				AutomationProperties.SetName(field.Name, UiText.L("字段名称"));
				AutomationProperties.SetName(field.Required, UiText.L("必填"));
				AutomationProperties.SetName(field.MultiLine, UiText.L("多行"));
				var edit = Button(UiText.L("编辑…"));
				edit.Tag = "drawingSettings:" + field.Key;
				edit.Padding = new Thickness(4, 3, 4, 3);
				edit.HorizontalAlignment = HorizontalAlignment.Stretch;
				edit.Flyout = CreateDrawingFieldFlyout(field, FieldAnchor(field), CoordinatePaper(), regionSources, (region, pattern) =>
				{
					if (busy)
						return;
					field.RegionFromCornerMm = region;
					field.Pattern = pattern;
					pickField.Content = PickFieldLabel(field);
					message.Text = UiText.L("字段设置已更新，保存样板后生效。");
				});
				var row = Row();
				Cell(row, new TextBlock
				{
					Text = (index + 1).ToString(CultureInfo.CurrentCulture),
					FontSize = UiTypography.Caption
				}, 0);
				Cell(row, field.Name, 1);
				Cell(row, field.Required, 2);
				Cell(row, field.MultiLine, 3);
				Cell(row, pickField, 4);
				Cell(row, edit, 5);
				Cell(row, delete, 6);
				fieldsHost.Children.Add(row);
			}
			historyStatus.Text = (historyRegion.HasValue ? UiText.L("已框选；将检查版次连续性与一致性") : UiText.L("未设置（可选）"));
			ToolTipService.SetToolTip(historyStatus, historyStatus.Text);
			clearHistory.IsEnabled = historyRegion.HasValue && !busy;
			if (!flexibleFieldViewport)
			{
				fieldScroll.Height = 192.0;
			}
			fieldScroll.VerticalScrollBarVisibility = ((editors.Count > 5) ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled);
		}
		static string PickFieldLabel(DrawingFieldEditor field) =>
			field.RegionFromCornerMm.HasValue ? UiText.L("已选 · 重选") : UiText.L("框选字段");

		DrawingTemplatePaper? CoordinatePaper() => pickedLegacyPaper ?? loaded?.DefinitionPaper ?? referencePaper;
		string FieldAnchor(DrawingFieldEditor field) => loaded?.SharedLayout?.Regions.GetValueOrDefault(field.Key)?.Anchor ?? "bottomRight";
		string HistoryAnchor() => loaded?.SharedLayout?.RevisionRegion?.Anchor ?? "bottomRight";
		PdfRect StorePickedRegion(PdfRect display, string anchor)
		{
			var frame = referenceFrame!.Value;
			var origin = DrawingSharedRegion.AnchorPoint(anchor, frame.DisplayWidth, frame.DisplayHeight);
			double millimetersPerPoint = referencePaper!.UserUnit / DrawingTemplateRules.PointsPerMm;
			var physical = new PdfRect((display.X - origin.X) * millimetersPerPoint, (display.Y - origin.Y) * millimetersPerPoint,
				display.Width * millimetersPerPoint, display.Height * millimetersPerPoint);
			return FromDrawingAnchorMillimeters(physical, anchor, CoordinatePaper());
		}

		void ShowPaper()
		{
			var layout = SelectedLayout();
			DrawingTemplatePaper drawingTemplatePaper = pickedLegacyPaper ?? layout?.Paper ?? CoordinatePaper();
			bool flag;
			switch (drawingTemplatePaper?.Rotation)
			{
			case 90:
			case 270:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			bool flag2 = flag;
			paperLabel.Text = ((drawingTemplatePaper == null) ? UiText.L("定义图幅：未记录") : (UiText.L("定义图幅：") + DrawingTemplatePaperLabel(drawingTemplatePaper) + UiText.LF($" · {(flag2 ? drawingTemplatePaper.HeightMm : drawingTemplatePaper.WidthMm):0.#} × {(flag2 ? drawingTemplatePaper.WidthMm : drawingTemplatePaper.HeightMm):0.#} mm · ") + ((drawingTemplatePaper.Orientation == "Landscape") ? UiText.L("横向") : UiText.L("纵向"))));
		}
	}

	private static string DrawingTemplateError(Exception error)
	{
		return error.Message switch
		{
			"Select at least two distinct calibrated drawing templates." => UiText.L("请选择至少两个不同的已校准图幅。"),
			"The selected layouts overlap in paper size and orientation." => UiText.L("所选样板的图幅和方向重复，请每种图幅和方向保留一个。"),
			"Selected drawing templates use the same field ID with different names." => UiText.L("所选样板存在同一字段编号对应不同名称的情况，请核对字段后再组合。"),
			"Shared drawing-frame revision changed; reload it before editing." => UiText.L("共享方案已更新，请刷新列表后重试。"),
			"Select a defined source layout to copy." => UiText.L("请选择一个已定义的图幅复制坐标。"),
			"Several layouts match this drawing size and orientation." => UiText.L("有多个图幅匹配此尺寸和方向，请先核对方案。"),
			"The selected drawing template scheme is no longer available." => UiText.L("所选图框样板方案已不可用，请重新选择。"),
			"Paper layouts can only be edited in a shared drawing-frame scheme." => UiText.L("请在多图幅方案中管理图幅。"),
			"The selected drawing-frame layout no longer exists." => UiText.L("所选图幅已不存在，请刷新列表。"),
			"Invalid drawing-frame label: name." => UiText.L("名称无效，请输入有效名称。"),
			"Add a paper layout before exporting this drawing-frame scheme." => UiText.L("请先新建图幅再导出。"),
			"Only empty drawing-frame schemes can be deleted here." => UiText.L("此处只能删除未添加图幅的方案。"),
			"This drawing-frame layout cannot be newly defined." => UiText.L("此图幅当前无法定义识别区，请刷新后重试。"),
			"The reference PDF page does not match the selected shared drawing-frame layout." => UiText.L("当前 PDF 页面与所选图幅不匹配。"),
			"Drawing-frame recognition region lies outside its reference page." => UiText.L("复制的坐标超出目标页，请选择其他来源图幅。"),
			"Select distinct valid pages." => UiText.L("请选择有效页面。"), 
			"Every selected drawing field must lie inside the reference page." => UiText.L("字段选区超出参考页范围，请重新框选。"), 
			"Drawing template was changed by another window; reload it." => UiText.L("样板已在其他窗口修改，请重新载入后保存，或另存为独立样板。"), 
			"Drawing template no longer exists." => UiText.L("原样板已被删除，请另存为独立样板。"), 
			"Unsupported drawing template. Redefine the template using schema 4." => UiText.L("样板格式无效或版本不受支持，请重新定义。"), 
			"Invalid drawing template reference paper." => UiText.L("样板定义图幅无效，请重新定义或检查导入文件。"), 
			"Invalid revision history region, revision field or first revision." => UiText.L("请检查版次表选区、版本字段和起始版次；支持 A、AA、01、P01 等格式。"), 
			"Revision history region lies outside the page." => UiText.L("版次记录表选区超出当前页面，请重新框选。"), 
			_ => (error is JsonException) ? UiText.L("样板格式无效或版本不受支持，请重新定义。") : ((error is UnauthorizedAccessException) ? UiText.L("无法写入样板目录，请检查当前用户的目录权限。") : error.Message), 
		};
	}

	private static string DrawingWarning(string code)
	{
		return code switch
		{
			"bookmarkNoMatchingLayout" => UiText.L("所选方案没有匹配此页图幅的样板。"),
			"pageGeometryUnavailable" => UiText.L("无法读取页面尺寸，请检查文件。"),
			"drawingReadFailed" => UiText.L("此页图框读取失败，请检查选区或重新读取。"),
			"frameMismatch" => UiText.L("图签无法定位或分格不匹配，请换样板或重新框选。"), 
			"pageCornerOnly" => UiText.L("按页面角点定位，未校验图签格线。"), 
			"fieldOutOfPage" => UiText.L("字段选区超出此页范围，请重新框选或人工复核。"), 
			"requiredEmpty" => UiText.L("必填字段未读取到文字，请检查选区或使用 OCR。"), 
			"patternMismatch" => UiText.L("字段内容不符合样板中的格式规则。"), 
			"fieldLowConfidence" => UiText.L("OCR 置信度低于 95%，请对照图面复核。"), 
			"nativeTextUnreliable" => UiText.L("PDF 字体映射缺失，原生文字不可靠，请使用 OCR 或人工修订。"), 
			"nativeTextConflict" => UiText.L("原生文字与图面识别不一致，尚未得到可靠复核，请对照图面修订。"), 
			"fieldRegionMismatch" => UiText.L("选区包含图框标签，可能发生位置偏移，请检查字段范围。"), 
			"textTruncated" => UiText.L("字段文字超过 1024 个字符，请缩短并复核原始内容。"), 
			"invalidBookmarkTitle" => UiText.L("书签名称超过长度限制或格式无效，请调整字段内容或名称组合。"), 
			"duplicateNumberRevision" => UiText.L("图号及版本重复，请复核。"), 
			"revisionTableMismatch" => UiText.L("最新记录与图纸版本不一致，请复核"), 
			"revisionTableGap" => UiText.L("版次记录存在跳号，请复核"), 
			"revisionTableSequence" => UiText.L("版次重复、顺序或编码格式不一致，请复核"), 
			"revisionTableAmbiguous" => UiText.L("无法唯一确定版次列，请缩小选区到版次列或人工复核"), 
			"revisionTableEmpty" => UiText.L("未读取到版次记录，请检查选区或使用 OCR"), 
			"revisionTableOutside" => UiText.L("版次表超出页面或图签定位失败"), 
			"revisionTableLowConfidence" => UiText.L("版次识别置信度不足，请复核"), 
			"revisionTableTooManyRows" => UiText.L("版次记录超过 200 行，请缩小选区"), 
			"ocrUnavailable" => UiText.L("OCR 不可用，请检查模型设置"), 
			_ => UiText.L("字段识别需复核。"), 
		};
	}

	private static Button RenameCommand(string title, string tag)
	{
		return new Button
		{
			Content = UiText.L(title),
			Tag = tag,
			Height = 28.0,
			MinHeight = 28.0,
			Padding = new Thickness(8.0, 1.0, 8.0, 1.0),
			FontSize = UiTypography.Compact
		};
	}

	private static TextBlock RenameLabel(string text, bool localize = true)
	{
		return new TextBlock
		{
			Text = (localize ? UiText.L(text) : text),
			FontSize = UiTypography.Caption,
			VerticalAlignment = VerticalAlignment.Center,
			TextWrapping = TextWrapping.Wrap
		};
	}

	private static Grid RenameLine(params FrameworkElement[] children)
	{
		Grid grid = new Grid
		{
			ColumnSpacing = 8.0
		};
		for (int i = 0; i < children.Length; i++)
		{
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = ((i == 0) ? new GridLength(1.0, GridUnitType.Star) : GridLength.Auto)
			});
			Grid.SetColumn(children[i], i);
			grid.Children.Add(children[i]);
		}
		return grid;
	}

	private static string RenameStatus(DrawingFolderRow row)
	{
		if (row.NameIssues.Count > 0)
		{
			return string.Join(" · ", row.NameIssues.Select(RenameIssue));
		}
		if (RenameReady(row))
		{
			return UiText.L("可执行");
		}
		return row.Status switch
		{
			DrawingFolderRowStatus.MultiPage => UiText.L("多页 PDF · 跳过"), 
			DrawingFolderRowStatus.Encrypted => UiText.L("需要密码 · 跳过"), 
			DrawingFolderRowStatus.Unreadable => UiText.L("无法读取"), 
			DrawingFolderRowStatus.Unmatched => UiText.L("未匹配样板"), 
			DrawingFolderRowStatus.NeedsReview => UiText.L("需人工复核"), 
			DrawingFolderRowStatus.Read => UiText.L("可执行"), 
			_ => UiText.L("等待读取"), 
		};
	}

	private static bool RenameReady(DrawingFolderRow row)
	{
		if (row.PageCount == 1 && (row.Error.Length == 0 || row.CanUseManualNameAfterReadError) && row.NameIssues.Count == 0 && (row.NameFieldKeys != null || row.Fields.Count > 0))
		{
			IEnumerable<string> nameFieldKeys = row.NameFieldKeys;
			return (nameFieldKeys ?? row.Fields.Select((DrawingFolderField f) => f.Key)).All(row.HasNamingField);
		}
		return false;
	}

	private static bool RenameNeedsReview(DrawingFolderRow row, DrawingInfoTemplate? definition = null)
	{
		if (row.PageCount == 1)
		{
			if (row.Error.Length <= 0 && !(row.Template == null) && !row.Fields.Any((DrawingFolderField f) => ((f.NeedsReview && !row.ManualValues.ContainsKey(f.Key)) || (f.Required && string.IsNullOrWhiteSpace(row.Value(f.Key)))) && !row.ReviewConfirmed) && (!row.RevisionHistoryNeedsReview || row.ReviewConfirmed) && (row.Fields.Count <= 0 || row.NameIssues.Count <= 0))
			{
				return DrawingRenameManualFormatNeedsReview(row, definition);
			}
			return true;
		}
		return false;
	}

	private static string RenameMatch(string rule)
	{
		return rule switch
		{
			"manual" => UiText.L("手动指定"), 
			"recent" => UiText.L("该图幅最近使用的样板"), 
			"paper" or "sharedPhysical" => UiText.L("按样板定义图幅推荐"),
			"ambiguous" => UiText.L("图幅不明确，请手动选择"), 
			_ => UiText.L("未匹配样板"), 
		};
	}

	private static string RenameIssue(string code)
	{
		return code switch
		{
			"requiredEmpty" => UiText.L("必填项为空"), 
			"duplicateName" => UiText.L("新文件名重复"), 
			"invalidName" => UiText.L("文件名包含无效字符"), 
			"reservedName" => UiText.L("系统保留名称"), 
			"nameTooLong" => UiText.L("文件名过长"), 
			"emptyName" => UiText.L("文件名为空"), 
			"needsReview" => UiText.L("需人工复核"), 
			"notRead" => UiText.L("等待读取"), 
			"unmatched" => UiText.L("未匹配样板"), 
			"invalidCharacters" => UiText.L("文件名包含无效字符"), 
			"trailingSpaceOrDot" => UiText.L("文件名不能以空格或点结尾"), 
			"unreadField" => UiText.L("命名字段尚未读取"), 
			"sourceChanged" => UiText.L("源文件已变化，请重新检查"), 
			"targetExists" => UiText.L("目标文件已存在"), 
			"openInLypdf" => UiText.L("文件正在 LYPDF 中打开，请先关闭"), 
			"templateUnavailable" => UiText.L("样板已变化，请重新选择"), 
			"sourceUnavailable" => UiText.L("源文件被占用或无法访问"), 
			"outputDirectoryMissing" => UiText.L("输出目录不可用"), 
			"outputDirectoryUnavailable" => UiText.L("输出目录不可用"), 
			"templateRequired" => UiText.L("请先指定图框样板"), 
			"templateChanged" => UiText.L("样板已变化，请重新选择"), 
			"sourceSizeLimit" => UiText.L("文件超过 256 MiB 读取限制"), 
			"pathTooLong" => UiText.L("目标路径过长"), 
			"outsideSourceRoot" => UiText.L("文件超出所选目录"), 
			_ => DrawingWarning(code), 
		};
	}

	private async Task ShowDrawingRenameAsync()
	{
		if (_drawingRenameWindow != null)
		{
			_drawingRenameWindow.Activate();
		}
		else if (!(_drawingRenameDialog != null) && !DialogHost.IsOpen && !_shutdownRequested && !_closePromptActive)
		{
			try
			{
				await ShowDrawingRenameCoreAsync();
			}
			catch (Exception ex)
			{
				TxtStatus.Text = UiText.L("无法打开图纸重命名工作台：") + ex.Message;
				Logger.Warn("[DRAWING-RENAME] open: " + ex);
			}
		}
	}

	private async Task ShowDrawingRenameCoreAsync(string? journalDirectory = null, string? preferencesPath = null,
		Action<DrawingPagePreview>? previewOpened = null)
	{
		if (_drawingRenameDialog != null || DialogHost.IsOpen || _shutdownRequested || _closePromptActive)
		{
			return;
		}
		_drawingRenameBatch = null;
		Grid workspaceRoot = new Grid
		{
			RequestedTheme = RootGrid.ActualTheme
		};
		FinishInlineText();
		DrawingFolderExecutor executor = new DrawingFolderExecutor(journalDirectory);
		DrawingFolderService service = new DrawingFolderService(DrawingTemplates, DrawingInfo, executor);
		DrawingFolderNameOptions names = new DrawingFolderNameOptions();
		DrawingFolderOperationPlan prepared = null;
		DrawingFolderOperationResult lastResult = null;
		bool loading = false;
		bool closing = false;
		bool rescanRequired = false;
		string completedDirectory = null;
		Dictionary<string, string> completedRows = new Dictionary<string, string>();
		DrawingInfoTemplate[] templates = [];
		RenameTemplateChoice[] templateChoices = [];
		bool refreshingSchemes = false;
		string? scannedSchemeId = null;
		ObservableCollection<RenameRowVm> rows = new ObservableCollection<RenameRowVm>();
		var sortComparer = CultureInfo.CurrentCulture.CompareInfo.GetStringComparer(CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
		string? sortKey = null;
		SortDirection sortDirection = SortDirection.Ascending;
		TextBox path = new TextBox
		{
			PlaceholderText = UiText.L("选择包含单页 PDF 的文件夹"),
			Tag = "renameSource",
			MinWidth = 150.0
		};
		Button browse = RenameCommand("选择文件夹…", "renameBrowse");
		ComboBox schemePicker = new()
		{
			PlaceholderText = UiText.L("选择图框样板方案"),
			DisplayMemberPath = nameof(DrawingTemplateStore.Scheme.Name),
			HorizontalAlignment = HorizontalAlignment.Stretch,
			MinWidth = UiText.CurrentLanguage == "en-US" ? 210 : 176,
			MaxWidth = 280,
			Tag = "renameTemplateScheme"
		};
		AutomationProperties.SetName(schemePicker, UiText.L("图框样板方案"));
		Button scan = RenameCommand("检查图幅 / 匹配样板", "renameScan");
		Button clear = RenameCommand("清空表格", "renameClear");
		Button removeRows = RenameCommand("移除所选行", "renameRemoveRows");
		Button stripTitleSpaces = RenameCommand("去掉图名空格", "renameStripTitleSpaces");
		ToolTipService.SetToolTip(stripTitleSpaces, UiText.L("清理本批已识别的图名，保留手动修改。"));
		Button supplementPaper = RenameCommand("补充图幅…", "renameSupplementPaper");
		ToolTipService.SetToolTip(removeRows, UiText.L("仅从本批清单移除所选行，保留磁盘上的文件。"));
		CheckBox recursive = new CheckBox
		{
			Content = UiText.L("包含子文件夹"),
			IsChecked = false,
			FontSize = UiTypography.Compact,
			Tag = "renameRecursive"
		};
		DrawingBookmarkComposer composer = new DrawingBookmarkComposer(new TextBox(), compact: true, simpleOnly: true, filenameMode: true)
		{
			Tag = "renameNameTokens"
		};
		TextBox prefix = new TextBox
		{
			PlaceholderText = UiText.L("前缀"),
			Width = 115.0,
			MaxLength = 80,
			Tag = "renamePrefix"
		};
		TextBox suffix = new TextBox
		{
			PlaceholderText = UiText.L("后缀"),
			Width = 115.0,
			MaxLength = 80,
			Tag = "renameSuffix"
		};
		CheckBox omit = new CheckBox
		{
			Content = UiText.L("省略空白字段"),
			IsChecked = true,
			FontSize = UiTypography.Compact,
			Tag = "renameOmitEmpty"
		};
		TextBox search = new TextBox
		{
			PlaceholderText = UiText.L("搜索名称 / 字段"),
			Width = ((UiText.CurrentLanguage == "en-US") ? 200 : 140),
			Tag = "renameSearch"
		};
		ToolTipService.SetToolTip(search, UiText.L("搜索仅筛选显示，执行时处理本批全部可处理文件。"));
		Button read = RenameCommand("读取图框信息", "renameRead");
		ViewerPreferences preferences = preferencesPath == null ? _viewerPreferences : ViewerPreferences.Load(preferencesPath);
		var (parallelOcr, ocrThreads) = CreateDrawingOcrControls(preferences.DrawingOcrWorkers, "rename");
		Button[] array = new Button[2] { scan, read };
		for (int num = 0; num < array.Length; num++)
		{
			array[num].Style = (Style)Application.Current.Resources["AccentButtonStyle"];
		}
		Button stop = RenameCommand("停止", "renameStop");
		stop.IsEnabled = false;
		HashSet<string> readKeys = new HashSet<string>(new string[3] { "drawingNumber", "revision", "drawingTitle" }, StringComparer.Ordinal);
		Button readStart = RenameCommand("开始读取", "renameReadStart");
		readStart.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
		StackPanel stackPanel = new StackPanel
		{
			Spacing = 7.0,
			MaxWidth = 380.0
		};
		stackPanel.Children.Add(RenameLabel("默认选择文件名组合中的字段，开始前可调整；未选择的已有值保留。"));
		StackPanel readChoices = new StackPanel
		{
			Spacing = 3.0
		};
		stackPanel.Children.Add(new ScrollViewer
		{
			Content = readChoices,
			MaxHeight = 280.0,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto
		});
		stackPanel.Children.Add(readStart);
		Flyout readFlyout = new Flyout
		{
			Content = stackPanel
		};
		read.Flyout = readFlyout;
		TextBlock stats = RenameLabel("请先选择文件夹并检查图幅。");
		stats.Tag = "renameStats";
		DrawingTableView list = DrawingTableView.Create(workspaceRoot, "renameRows");
		list.BatchEditSelectedRows = true;
		list.Resources["TableViewCellSelectionBorderThickness"] = new Thickness(1);
		list.ItemsSource = rows;
		list.RowAppearance = _ => (null, list.Foreground);
		list.HasRowValidationError = item => ((RenameRowVm)item).HasIssues;
		list.CanSortColumns = true;
		list.MinHeight = 70.0;
		Grid hscroll = DialogTheme.Load<Grid>("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource DrawingRenameTableBg}' />", RootGrid);
		hscroll.Tag = "renameTableScroll";
		list.SetBinding(Control.BackgroundProperty, new Binding { Source = hscroll, Path = new PropertyPath("Background") });
		list.Loaded += (_, _) => list.EnableWideScrollBars();
		hscroll.Children.Add(list);
		Border previewSurface = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource SubtleBg}' BorderBrush='{ThemeResource CardBorder}' BorderThickness='1' CornerRadius='4' Padding='8' />", RootGrid);
		using var preview = new DrawingPagePreview(previewSurface);
		previewOpened?.Invoke(preview);
		Action refreshFilters = () => { };
		var filterTemplate = new DrawingRenameColumnFilter("template", TemplateFilterValue, BatchRows, () => refreshFilters());
		var filterPaper = new DrawingRenameColumnFilter("paper", PaperFilterValue, BatchRows, () => refreshFilters());
		var filterRevision = new DrawingRenameColumnFilter("revision", row =>
		{
			string value = row.Value("revision").Trim();
			return new DrawingRenameColumnFilter.Option(value, value.Length == 0 ? UiText.L("空白版本") : value);
		}, BatchRows, () => refreshFilters());
		DrawingRenameColumnFilter[] filters = [filterTemplate, filterPaper, filterRevision];
		Grid tableRegion = new() { MinHeight = 74 };
		var tableColumn = new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 205 };
		var previewColumn = new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star), MinWidth = 136, MaxWidth = 355 };
		var previewSplitter = new DrawingPreviewSplitter(tableRegion, tableColumn, previewColumn);
		tableRegion.ColumnDefinitions.Add(tableColumn);
		tableRegion.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(previewSplitter.Width) });
		tableRegion.ColumnDefinitions.Add(previewColumn);
		tableRegion.Children.Add(hscroll);
		Grid.SetColumn(previewSplitter, 1);
		tableRegion.Children.Add(previewSplitter);
		Grid.SetColumn(previewSurface, 2);
		tableRegion.Children.Add(previewSurface);
		TextBox output = new TextBox
		{
			PlaceholderText = UiText.L("输出目录"),
			MinWidth = 150.0,
			Tag = "renameOutput"
		};
		Button outputBrowse = RenameCommand("选择…", "renameOutputBrowse");
		ComboBox outputMode = new ComboBox
		{
			Width = ((UiText.CurrentLanguage == "en-US") ? 300 : 225),
			ItemsSource = new string[2]
			{
				UiText.L("复制到新目录并重命名"),
				UiText.L("原地重命名")
			},
			SelectedIndex = 0,
			Tag = "renameOutputMode"
		};
		TextBlock explanation = RenameLabel("保留源文件；遇到同名文件时停止，不覆盖。");
		Button undo = RenameCommand("撤销本批", "renameUndo");
		undo.IsEnabled = false;
		bool outputAvailable = false;
		TextBlock status = new TextBlock
		{
			FontSize = UiTypography.Caption,
			TextWrapping = TextWrapping.Wrap,
			IsTextSelectionEnabled = true,
			Tag = "renameStatus"
		};
		ScrollViewer statusScroll = new ScrollViewer
		{
			Content = new Border
			{
				Child = status,
				Padding = new Thickness(8.0, 5.0, 24.0, 5.0),
				Tag = "DialogScrollGutter"
			},
			MaxHeight = 120.0,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			Tag = "renameMessagesScroll"
		};
		Border border = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource SubtleBg}' CornerRadius='4' />", RootGrid);
		border.Child = statusScroll;
		border.Tag = "renameMessagesSurface";
		border.Visibility = Visibility.Collapsed;
		status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (DependencyObject _, DependencyProperty _) =>
		{
			border.Visibility = string.IsNullOrWhiteSpace(status.Text) ? Visibility.Collapsed : Visibility.Visible;
			statusScroll.ChangeView(null, 0.0, null, disableAnimation: true);
		});
		Grid body = new Grid
		{
			RowSpacing = 5.0,
			MinWidth = 360.0,
			Tag = "renameWorkspace"
		};
		for (int num2 = 0; num2 < 8; num2++)
		{
			body.RowDefinitions.Add(new RowDefinition
			{
				Height = ((num2 == 4) ? new GridLength(1.0, GridUnitType.Star) : GridLength.Auto)
			});
		}
		Grid grid = RenameLine(path, browse, schemePicker, scan, recursive);
		grid.Tag = "renameSourceLine";
		At(grid, 0);
		At(stats, 2);
		ToolTipService.SetToolTip(scan, UiText.L("按所选方案匹配图幅和方向。"));
		StackPanel namesPanel = new StackPanel
		{
			Spacing = 5.0
		};
		ToolbarFlowPanel toolbarFlowPanel = new ToolbarFlowPanel
		{
			Spacing = 6.0
		};
		FrameworkElement[] array2 = new FrameworkElement[3] { prefix, suffix, omit };
		foreach (FrameworkElement item in array2)
		{
			toolbarFlowPanel.Children.Add(item);
		}
		ScrollViewer item2 = new ScrollViewer
		{
			Content = new Border
			{
				Child = composer,
				Padding = new Thickness(0.0, 0.0, 24.0, 0.0),
				Tag = "DialogScrollGutter"
			},
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			VerticalContentAlignment = VerticalAlignment.Top,
			MaxHeight = 180.0,
			Tag = "renameTokensScroll"
		};
		namesPanel.Children.Add(item2);
		namesPanel.Children.Add(toolbarFlowPanel);
		namesPanel.Tag = "renameNameComposer";
		At(namesPanel, 6);
		ToolbarFlowPanel toolbarFlowPanel2 = new ToolbarFlowPanel
		{
			Spacing = 6.0
		};
		StackPanel readCommands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0, Tag = "renameReadCommands" };
		readCommands.Children.Add(read);
		readCommands.Children.Add(parallelOcr);
		readCommands.Children.Add(new TextBlock
		{
			Text = UiText.L("线程数"),
			FontSize = UiTypography.Compact,
			VerticalAlignment = VerticalAlignment.Center
		});
		readCommands.Children.Add(ocrThreads);
		readCommands.Children.Add(stop);
		foreach (FrameworkElement item4 in new FrameworkElement[] { readCommands, search, supplementPaper, clear, removeRows }.Concat(list.SelectionButtons("renameSelect")).Append(stripTitleSpaces))
		{
			toolbarFlowPanel2.Children.Add(item4);
		}
		At(toolbarFlowPanel2, 3);
		At(tableRegion, 4);
		StackPanel stackPanel2 = new StackPanel
		{
			Spacing = 4.0,
			Tag = "renameOutputPanel"
		};
		Grid grid2 = RenameLine(output, outputBrowse, outputMode);
		grid2.Tag = "renameOutputLine";
		stackPanel2.Children.Add(grid2);
		stackPanel2.Children.Add(explanation);
		At(stackPanel2, 1);
		ToolbarFlowPanel toolbarFlowPanel3 = new ToolbarFlowPanel
		{
			Spacing = 6.0
		};
		toolbarFlowPanel3.Children.Add(undo);
		Grid optionsPanel = new Grid
		{
			RowSpacing = 3.0,
			Tag = "renameOptions"
		};
		optionsPanel.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		optionsPanel.Children.Add(toolbarFlowPanel3);
		ScrollViewer optionsScroll = new ScrollViewer
		{
			Content = new Border
			{
				Child = optionsPanel,
				Padding = new Thickness(0.0, 0.0, 24.0, 0.0),
				Tag = "DialogScrollGutter"
			},
			MinHeight = 0.0,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			Tag = "renameOptionsScroll"
		};
		At(optionsScroll, 5);
		At(border, 7);
		hscroll.MinHeight = 74.0;
		Control[] array3 = new Control[8] { path, recursive, prefix, suffix, omit, search, output, outputMode };
		foreach (Control obj in array3)
		{
			obj.MinHeight = 28.0;
			obj.Height = 28.0;
		}
		ContentDialog dialog = new ContentDialog
		{
			Content = body,
			PrimaryButtonText = UiText.L("复制并重命名"),
			SecondaryButtonText = UiText.L("打开输出目录"),
			CloseButtonText = UiText.L("关闭"),
			IsPrimaryButtonEnabled = false,
			IsSecondaryButtonEnabled = false,
			DefaultButton = ContentDialogButton.None,
			PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"]
		};
		const double initialWidth = 1520;
		dialog.Resources["ContentDialogMaxWidth"] = initialWidth;
		MovableDialog.Enable(dialog, UiText.L("单张图纸重命名"));
		LocalScrollDialog.Enable(dialog);
		DialogProgress progress = new DialogProgress(dialog, "renameProgress", barOnly: true);
		ScrollViewer? outerScroll = null;
		Grid? contentPanel = null;
		dialog.Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
		{
			Button button = DialogVisuals(dialog).OfType<Button>().FirstOrDefault((Button b) => b.Name == "SecondaryButton");
			if (button != null)
			{
				button.Tag = "renameOpenFolder";
			}
			for (DependencyObject? parent = VisualTreeHelper.GetParent(body); parent != null; parent = VisualTreeHelper.GetParent(parent))
			{
				if (parent is Grid gridParent && contentPanel == null)
					contentPanel = gridParent;
				if (parent is ScrollViewer viewer)
				{
					outerScroll = viewer;
					break;
				}
			}
			FitLayout();
		};
		body.LayoutUpdated += (object? _, object _) =>
		{
			FitLayout();
		};
		Dictionary<string, string> fieldNames = new Dictionary<string, string>
		{
			{
				"drawingNumber",
				UiText.L("图号")
			},
			{
				"revision",
				UiText.L("版本")
			},
			{
				"drawingTitle",
				UiText.L("图名")
			},
			{
				"$original",
				UiText.L("原文件名")
			},
			{
				"$sequence",
				UiText.L("顺序号")
			}
		};
		HashSet<string> catalogKeys = new HashSet<string>(StringComparer.Ordinal);
		Dictionary<DrawingFolderTemplateReference, DrawingInfoField> disciplines = new();
		RefreshDefinitions();
		readFlyout.Opening += (object? _, object _) =>
		{
			HashSet<string> hashSet = composer.SelectedFields.Where((string key) => key != "$original" && key != "$sequence").ToHashSet(StringComparer.Ordinal);
			foreach (CheckBox item5 in readChoices.Children.OfType<CheckBox>())
			{
				item5.IsChecked = item5.Tag is string text && hashSet.Contains(text.Substring("renameReadField:".Length));
			}
			readStart.IsEnabled = readKeys.Count > 0 && read.IsEnabled;
		};
		Border palette = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Visibility='Collapsed' Background='{ThemeResource DrawingNamePreviewFg}' BorderBrush='{ThemeResource DrawingValidationSelectedFg}' />", RootGrid);
		body.Children.Add(palette);
		Border cleanupPalette = DialogTheme.Load<Border>("""
			<Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Visibility="Collapsed"
				Background="{ThemeResource DangerBg}" BorderBrush="{ThemeResource DangerFg}">
				<TextBlock Foreground="{ThemeResource PanelBg}" />
			</Border>
			""", RootGrid);
		body.Children.Add(cleanupPalette);
		List<string> displayedKeys = new List<string>();
		string columnSignature = "";
		bool usageWarning = false;
		parallelOcr.Checked += (_, _) => UpdateOcrWorkers();
		parallelOcr.Unchecked += (_, _) => UpdateOcrWorkers();
		ocrThreads.SelectionChanged += (_, _) => UpdateOcrWorkers();
		bool templateRefreshQueued = false;
		HashSet<string> templateRefreshRows = new HashSet<string>();
		refreshFilters = RefreshFilteredRows;
		list.Sorting += (_, args) =>
		{
			args.Handled = true;
			if (args.Column is not DrawingValueColumn { CanSort: true, FieldKey: { } key })
				return;
			list.FinishEdit();
			sortDirection = sortKey == key && sortDirection == SortDirection.Ascending
				? SortDirection.Descending : SortDirection.Ascending;
			sortKey = key;
			ApplySort();
		};
		list.ClearSorting += (_, args) =>
		{
			args.Handled = true;
			if (args.Column == null || (args.Column as DrawingValueColumn)?.FieldKey == sortKey)
			{
				sortKey = null;
				ApplySort();
			}
		};
		list.ClipboardMessage = (string message) =>
		{
			status.Text = message;
		};
		list.ApplyCellEdits = (IReadOnlyList<DrawingTableView.CellEdit> edits) =>
		{
			if (_drawingRenameBusy || closing || _drawingRenameBatch == null || !SourceMatches())
			{
				throw new OperationCanceledException();
			}
			Dictionary<string, DrawingTableView.CellEdit[]> byId = (from edit in edits
				group edit by ((RenameRowVm)edit.Item).Id).ToDictionary((IGrouping<string, DrawingTableView.CellEdit> group) => group.Key, (IGrouping<string, DrawingTableView.CellEdit> group) => group.ToArray());
			if (edits[0].Column.Choices != null)
			{
				DrawingFolderBatch batch = _drawingRenameBatch with
				{
					Rows = _drawingRenameBatch.Rows.Where((DrawingFolderRow row) => byId.ContainsKey(row.Id)).Select((DrawingFolderRow row) =>
					{
						RenameTemplateChoice renameTemplateChoice = (RenameTemplateChoice)byId[row.Id][0].Value;
						return row with
						{
							ManualTemplate = new DrawingFolderTemplateReference(renameTemplateChoice.Id, renameTemplateChoice.Revision)
						};
					}).ToArray()
				};
				Dictionary<string, DrawingFolderRow> resolved = MatchSelectedScheme(batch).Rows.ToDictionary(row => row.Id);
				_drawingRenameBatch = _drawingRenameBatch with
				{
					Rows = _drawingRenameBatch.Rows.Select((DrawingFolderRow row) => resolved.GetValueOrDefault(row.Id) ?? row).ToArray()
				};
				RememberUsed(resolved.Values);
				Recalculate();
				RefreshRows(byId.Keys.ToHashSet(), keepCurrentView: true);
			}
			else
			{
				_drawingRenameBatch = _drawingRenameBatch with
				{
					Rows = _drawingRenameBatch.Rows.Select((DrawingFolderRow row) =>
					{
						if (!byId.TryGetValue(row.Id, out var value2))
						{
							return row;
						}
						Dictionary<string, string> dictionary = new Dictionary<string, string>(row.ManualValues);
						DrawingTableView.CellEdit[] array5 = value2;
						foreach (DrawingTableView.CellEdit cellEdit in array5)
						{
							dictionary[cellEdit.Column.FieldKey] = ((string)cellEdit.Value).Trim();
						}
						DrawingFolderRow drawingFolderRow = row with
						{
							ManualValues = dictionary,
							ReviewConfirmed = false
						};
						DrawingRevisionCheck revisionHistory = row.RevisionHistory;
						if ((object)revisionHistory != null && value2.Any((DrawingTableView.CellEdit edit) => edit.Column.FieldKey == (row.RevisionFieldKey ?? "revision")))
						{
							revisionHistory = DrawingRevisionHistory.Compare(revisionHistory, drawingFolderRow.Value(row.RevisionFieldKey ?? "revision"));
							drawingFolderRow = drawingFolderRow with
							{
								RevisionHistory = revisionHistory,
								RevisionHistoryNeedsReview = revisionHistory.NeedsReview,
								Warnings = row.Warnings.Where((string w) => !w.StartsWith("revisionTable", StringComparison.Ordinal)).Concat(revisionHistory.Warnings).Distinct()
									.ToArray()
							};
						}
						return drawingFolderRow;
					}).ToArray()
				};
				loading = true;
				try
				{
					foreach (DrawingTableView.CellEdit edit in edits)
					{
						if (((RenameRowVm)edit.Item).Fields.TryGetValue(edit.Column.FieldKey, out RenameFieldVm value))
						{
							value.Value = ((string)edit.Value).Trim();
						}
					}
				}
				finally
				{
					loading = false;
				}
				Recalculate();
			}
		};
		int rowThemeIndex = -1;
		ElementTheme? rowTheme = null;
		ResourceDictionary rowPalette = null;
		body.LayoutUpdated += (object? _, object _) =>
		{
			ElementTheme actualTheme = RootGrid.ActualTheme;
			if (rowThemeIndex != CmbTheme.SelectedIndex || rowTheme != actualTheme || (object)rowPalette != _coolGrayPalette)
			{
				rowThemeIndex = CmbTheme.SelectedIndex;
				rowTheme = actualTheme;
				rowPalette = _coolGrayPalette;
				palette.RequestedTheme = ((actualTheme == ElementTheme.Dark) ? ElementTheme.Light : ElementTheme.Dark);
				palette.RequestedTheme = actualTheme;
				cleanupPalette.RequestedTheme = palette.RequestedTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
				cleanupPalette.RequestedTheme = actualTheme;
				var redBackground = cleanupPalette.Background;
				var redForeground = cleanupPalette.BorderBrush;
				stripTitleSpaces.Background = redBackground;
				stripTitleSpaces.Foreground = redForeground;
				stripTitleSpaces.BorderBrush = redForeground;
				stripTitleSpaces.Resources["ButtonBackgroundPointerOver"] = redForeground;
				stripTitleSpaces.Resources["ButtonForegroundPointerOver"] = ((TextBlock)cleanupPalette.Child).Foreground;
				stripTitleSpaces.Resources["ButtonBorderBrushPointerOver"] = redForeground;
				stripTitleSpaces.Resources["ButtonBackgroundPressed"] = redBackground;
				stripTitleSpaces.Resources["ButtonForegroundPressed"] = redForeground;
				stripTitleSpaces.Resources["ButtonBorderBrushPressed"] = redForeground;
				stripTitleSpaces.Resources["ButtonBackgroundDisabled"] = redBackground;
				UpdateStats();
			}
		};
		Microsoft.UI.Dispatching.DispatcherQueueTimer resizeTimer = DispatcherQueue.CreateTimer();
		resizeTimer.Interval = TimeSpan.FromMilliseconds(120L);
		resizeTimer.IsRepeating = false;
		hscroll.SizeChanged += (object _, SizeChangedEventArgs args) =>
		{
			if (!closing && !(Math.Abs(args.NewSize.Width - args.PreviousSize.Width) < 0.5))
			{
				resizeTimer.Stop();
				resizeTimer.Start();
			}
		};
		resizeTimer.Tick += (Microsoft.UI.Dispatching.DispatcherQueueTimer _, object _) =>
		{
			if (!closing && !_drawingRenameBusy)
			{
				BuildColumns();
			}
		};
		int operationGeneration = 0;
		IProgress<DrawingFolderProgress> reporter = null;
		browse.Click += (object _, RoutedEventArgs _) =>
		{
			string text = Win32FileDialog.OpenFile(_drawingRenameWindow?.Handle ?? WindowNative.GetWindowHandle(this), path.Text, UiText.L("文件夹"), "*", UiText.L("选择图纸文件夹"), pickFolder: true);
			if (text != null)
			{
				path.Text = text;
			}
		};
		outputBrowse.Click += (object _, RoutedEventArgs _) =>
		{
			string text = Win32FileDialog.OpenFile(_drawingRenameWindow?.Handle ?? WindowNative.GetWindowHandle(this), output.Text, UiText.L("文件夹"), "*", UiText.L("选择输出文件夹"), pickFolder: true);
			if (text != null)
			{
				output.Text = text;
			}
		};
		list.RemoveRows = RemoveRows;
		list.AppendRowCommands = (menu, items) =>
		{
			HashSet<string> ids = items.OfType<RenameRowVm>().Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
			if (ids.Count == 0)
				return;

			bool available = !_drawingRenameBusy && SourceMatches();
			DrawingFolderRow[] healthy = available ? BatchRows().Where(row => ids.Contains(row.Id) && IsHealthy(row)).ToArray() : [];
			bool canRead = healthy.Any(row => row.Template != null);
			var reread = new MenuFlyoutItem
			{
				Name = "RenameRereadRow",
				Text = UiText.L(ids.Count > 1 ? "重新读取所选图纸的图框信息" : "重新读取此图纸的图框信息"),
				IsEnabled = canRead && readKeys.Count > 0
			};
			if (healthy.Length > 0 && !canRead)
				ToolTipService.SetToolTip(reread, UiText.L("请先匹配所选方案中的图幅。"));
			reread.Click += async (_, _) => await ReadRowsAsync(ids);
			menu.Items.Add(reread);
			AddRotation("RenameRotateLeft", "向左旋转 90°（用于预览和读取）", -1);
			AddRotation("RenameRotateRight", "向右旋转 90°（用于预览和读取）", 1);

			void AddRotation(string name, string label, int quarterTurns)
			{
				var command = new MenuFlyoutItem { Name = name, Text = UiText.L(label), IsEnabled = healthy.Length > 0 };
				command.Click += (_, _) => RotateDrawings(ids, quarterTurns);
				menu.Items.Add(command);
			}
		};
		removeRows.Click += (_, _) => RemoveRows(list.RowsSelectedForRemoval());
		stripTitleSpaces.Click += (_, _) => StripTitleSpaces();
		clear.Click += (object _, RoutedEventArgs _) =>
		{
			if (!_drawingRenameBusy)
			{
				ClearTable();
			}
		};
		schemePicker.SelectionChanged += (_, _) =>
		{
			if (refreshingSchemes || closing || _drawingRenameBusy)
				return;
			ClearTable();
			RefreshDefinitions();
			BuildColumns();
			UpdateStats();
			status.Text = SelectedScheme() == null ? UiText.L("请先选择图框样板方案。") : UiText.L("已选择图框样板方案，可以检查图幅。");
		};
		scan.Click += async (object _, RoutedEventArgs _) =>
		{
			if (SelectedScheme() is not { } selected)
			{
				ShowScanPrompt(schemePicker, schemePicker.Items.Count == 0
					? UiText.L("尚无图框样板。请先在“图纸 → 图框样板定义”保存或导入样板。")
					: UiText.L("请先选择图框样板方案。"));
				return;
			}
			if (string.IsNullOrWhiteSpace(path.Text))
			{
				ShowScanPrompt(path, UiText.L("请选择包含单页 PDF 的文件夹。"));
				return;
			}
			await Run(async (CancellationToken ct) =>
			{
				string text = path.Text;
				bool valueOrDefault = recursive.IsChecked == true;
				object excludedDirectories;
				if (!string.IsNullOrWhiteSpace(output.Text))
				{
					IReadOnlyCollection<string> readOnlyCollection = [output.Text];
					excludedDirectories = readOnlyCollection;
				}
				else
				{
					excludedDirectories = null;
				}
				DrawingFolderScanOptions options = new DrawingFolderScanOptions(text, valueOrDefault, (IReadOnlyCollection<string>?)excludedDirectories);
				ClearTable();
				RefreshDefinitions(selected.Id);
				if (SelectedScheme()?.Id != selected.Id)
					throw new InvalidDataException("The selected drawing template scheme is no longer available.");
				DrawingFolderBatch batch = await Task.Run(() => service.ScanAsync(options, null, reporter, ct, selected.Id), ct);
				ct.ThrowIfCancellationRequested();
				_drawingRenameBatch = batch;
				scannedSchemeId = selected.Id;
				rescanRequired = false;
				Recalculate();
				BuildColumns();
				RefreshRows();
				int unmatched = batch.Rows.Count(row => IsHealthy(row) && row.Template == null);
				status.Text = unmatched > 0 ? UiText.LF($"另有 {unmatched} 份未匹配，可调整方向或补充图幅。") : "";
				progress.Complete("");
			}, UiText.L("图幅检查已取消；清单已清空，请重新检查。"));
		};
		readStart.Click += async (_, _) =>
		{
			readFlyout.Hide();
			await ReadRowsAsync(null);
		};
		list.RowSelectionUpdated += (_, _) =>
		{
			if (!loading && !closing)
			{
				UpdateStats(refreshValues: false);
				UpdatePreview();
			}
		};
		list.SelectionChanged += (_, _) => UpdatePreview();
		list.CurrentCellChanged += (_, _) => UpdatePreview();
		composer.FormatChanged += Recalculate;
		TextBox[] array4 = new TextBox[2] { prefix, suffix };
		for (int num = 0; num < array4.Length; num++)
		{
			array4[num].RegisterPropertyChangedCallback(TextBox.TextProperty, (DependencyObject _, DependencyProperty _) =>
			{
				Recalculate();
			});
		}
		omit.Checked += (object _, RoutedEventArgs _) =>
		{
			Recalculate();
		};
		omit.Unchecked += (object _, RoutedEventArgs _) =>
		{
			Recalculate();
		};
		search.TextChanged += (object _, TextChangedEventArgs _) =>
		{
			if (!loading)
			{
				RefreshRows();
			}
		};
		string generatedOutput = null;
		path.RegisterPropertyChangedCallback(TextBox.TextProperty, (DependencyObject _, DependencyProperty _) =>
		{
			UpdateDefaultOutput();
			Invalidate();
			State();
			UpdatePreview();
		});
		output.RegisterPropertyChangedCallback(TextBox.TextProperty, (DependencyObject _, DependencyProperty _) =>
		{
			Invalidate();
		});
		recursive.Checked += (object _, RoutedEventArgs _) =>
		{
			Invalidate();
			State();
		};
		recursive.Unchecked += (object _, RoutedEventArgs _) =>
		{
			Invalidate();
			State();
		};
		outputMode.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			Invalidate();
			State();
			explanation.Text = ((outputMode.SelectedIndex == 0) ? UiText.L("保留源文件；遇到同名文件时停止，不覆盖。") : UiText.L("仅修改文件名，不重写 PDF 内容。执行前冻结清单，并记录可恢复操作。已打开的文件须先关闭。"));
		};
		stop.Click += (object _, RoutedEventArgs _) =>
		{
			_drawingRenameCancel?.Cancel();
		};
		dialog.PrimaryButtonClick += async (ContentDialog _, ContentDialogButtonClickEventArgs args) =>
		{
			args.Cancel = true;
			ContentDialogButtonClickDeferral deferral = args.GetDeferral();
			try
			{
				await Run(async (CancellationToken ct) =>
				{
					if (await Prepare(ct) && !(prepared == null))
					{
						if (_pendingOpenRequests > 0)
						{
							status.Text = UiText.L("请等待文件打开完成后再执行。");
						}
						else
						{
							DrawingFolderOperationPlan plan = prepared;
							prepared = null;
							_drawingRenameMutationPaths = plan.Entries.SelectMany((DrawingFolderOperationEntry entry) => new string[2] { entry.SourcePath, entry.TargetPath }).Select(System.IO.Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
							IReadOnlyCollection<string> blocked = Blocked();
							lastResult = await Task.Run(() => service.ExecuteAsync(plan, blocked, reporter, ct), ct);
							completedDirectory = plan.OutputDirectory;
							status.Text = UiText.LF($"完成 {lastResult.Succeeded} 份 · 失败 {lastResult.Failed} 份 · 跳过 {lastResult.Skipped} 份") + "\n" + (string.IsNullOrEmpty(lastResult.JournalPath) ? UiText.L("未生成处理记录，尚未复制或重命名文件。") : (UiText.L("处理记录：") + lastResult.JournalPath));
							if (lastResult.Errors.Count > 0)
							{
								TextBlock textBlock = status;
								textBlock.Text = textBlock.Text + "\n" + string.Join("\n", lastResult.Errors);
							}
							if (lastResult.Failed == 0 && !lastResult.Cancelled)
							{
								foreach (DrawingFolderOperationEntry entry in plan.Entries)
								{
									completedRows[entry.RowId] = ((plan.Mode == DrawingFolderOutputMode.Copy) ? UiText.L("已输出") : UiText.L("已重命名"));
								}
							}
							if (plan.Mode == DrawingFolderOutputMode.RenameInPlace)
							{
								rescanRequired = true;
								TextBlock textBlock2 = status;
								textBlock2.Text = textBlock2.Text + "\n" + UiText.L("请重新检查文件夹，以更新实际文件名。");
							}
							outputAvailable = lastResult.Succeeded > 0;
							progress.Complete(lastResult.Cancelled ? UiText.L("已停止") : UiText.L("处理完成"));
						}
					}
				});
			}
			finally
			{
				deferral.Complete();
			}
		};
		undo.Click += async (object _, RoutedEventArgs _) =>
		{
			await Run(async (CancellationToken ct) =>
			{
				if (!(lastResult == null))
				{
					if (_pendingOpenRequests > 0)
					{
						status.Text = UiText.L("请等待文件打开完成后再执行。");
					}
					else
					{
						_drawingRenameRestoring = true;
						IReadOnlyCollection<string> blocked = Blocked();
						lastResult = await Task.Run(() => service.UndoAsync(lastResult.JournalPath, blocked, reporter, ct), ct);
						Invalidate();
						completedRows.Clear();
						bool flag = lastResult.Failed == 0 && !lastResult.Cancelled;
						status.Text = (flag ? UiText.L("撤销已完成；请重新检查文件夹。") : (UiText.L("撤销未完成，请查看处理记录：") + string.Join(" · ", lastResult.Errors)));
						if (flag)
						{
							progress.Complete(UiText.L("撤销完成"));
						}
						else
						{
							progress.Stop(UiText.L("撤销未完成"));
						}
					}
				}
			});
		};
		dialog.SecondaryButtonClick += (ContentDialog _, ContentDialogButtonClickEventArgs args) =>
		{
			args.Cancel = true;
			if (outputAvailable && completedDirectory != null)
			{
				OpenOutputFolder(completedDirectory);
			}
		};
		dialog.Closing += (ContentDialog _, ContentDialogClosingEventArgs args) =>
		{
			closing = true;
			resizeTimer.Stop();
			preview.CancelPending();
			_drawingRenameReviewFlyout?.Hide();
			if (_drawingRenameBusy)
			{
				args.Cancel = true;
				_drawingRenameCancel?.Cancel();
				status.Text = UiText.L("正在停止并完成必要的恢复，请稍候…");
			}
		};
		BuildColumns();
		RefreshRows();
		status.Text = schemePicker.Items.Count == 0
			? UiText.L("尚无图框样板。请先在“图纸 → 图框样板定义”保存或导入样板。")
			: UiText.L("请先选择图框样板方案。");
		preview.RotationRequested += (id, delta) => RotateDrawings(new HashSet<string>(StringComparer.Ordinal) { id }, delta);
		DrawingFolderRow? supplementSource = null;
		var templateStore = DrawingTemplates;
		supplementPaper.Flyout = DrawingLayoutSupplementFlyout.Create(templateStore, () =>
		{
			supplementSource = SelectedDrawing();
			return supplementSource is { } row && IsHealthy(row) ? PaperFromListedRow(row) : null;
		}, () => templateStore.ReadCatalog().Schemes.FirstOrDefault(scheme => scheme.Id == scannedSchemeId),
			fixedScheme: true, result =>
		{
			if (supplementSource != null && SourceMatches() && _drawingRenameBatch != null)
				ApplySupplement(supplementSource.Id, result);
		}, DrawingTemplateError);
		State();
		_drawingRenameDialog = dialog;
		ModelessDialogWindow modelessDialogWindow = (_drawingRenameWindow = new ModelessDialogWindow(dialog, workspaceRoot, UiText.L("单张图纸重命名"), initialWidth));
		try
		{
			await modelessDialogWindow.ShowAsync(this, RootGrid.ActualTheme);
		}
		finally
		{
			closing = true;
			resizeTimer.Stop();
			_drawingRenameReviewFlyout?.Hide();
			_drawingRenameCancel?.Cancel();
			_drawingRenameDialog = null;
			_drawingRenameWindow = null;
			_drawingRenameBatch = null;
			_drawingRenameMutationPaths = null;
			_drawingRenameRestoring = false;
		}
		void UpdatePreview()
		{
			if (loading || closing || _drawingRenameBusy)
				return;
			var row = SelectedDrawing();
			supplementPaper.IsEnabled = SourceMatches() && row != null && IsHealthy(row);
			preview.Show(row);
		}

		DrawingFolderRow? SelectedDrawing()
		{
			RenameRowVm? selected = list.SelectedItem as RenameRowVm;
			if (list.CurrentCellSlot is { } slot && slot.Row >= 0 && slot.Row < list.Items.Count)
				selected = list.Items[slot.Row] as RenameRowVm;
			return SourceMatches() && selected != null
				? _drawingRenameBatch?.Rows.FirstOrDefault(item => item.Id == selected.Id && item.PageCount > 0)
				: null;
		}

		void ApplySupplement(string targetId, DrawingTemplateStore.SupplementResult result)
		{
			var revisions = result.Scheme.Layouts.Select(layout => layout.Template).OfType<DrawingInfoTemplate>()
				.ToDictionary(template => template.Id, template => template.Revision);
			var batch = _drawingRenameBatch!;
			var refreshed = batch.Rows.Select(row => row with
			{
				Template = row.Template is { } previous && revisions.TryGetValue(previous.Id, out int currentRevision)
					? previous with { Revision = currentRevision } : row.Template,
				ManualTemplate = row.Id == targetId || row.ManualTemplate is not { } manual ||
					!revisions.TryGetValue(manual.Id, out int revision) ? null : manual with { Revision = revision }
			}).ToArray();
			_drawingRenameBatch = service.ApplyScheme(batch with { Rows = refreshed }, null, result.Scheme.Id);
			scannedSchemeId = result.Scheme.Id;
			RefreshDefinitions(result.Scheme.Id);
			Recalculate();
			BuildColumns();
			RefreshRows();
			status.Text = result.Layout.Template == null ? UiText.L("此图幅已存在，但尚无可用识别区域。")
				: result.Created ? UiText.L("已补充图幅并重新匹配，可读取图框信息。")
				: UiText.L("已匹配到方案中的现有图幅。");
		}

		void ShowScanPrompt(Control target, string message)
		{
			status.Text = message;
			target.Focus(FocusState.Programmatic);
			var prompt = new Flyout
			{
				Placement = FlyoutPlacementMode.Bottom,
				Content = new TextBlock { Name = "RenameScanPrompt", Text = message, MaxWidth = 320, TextWrapping = TextWrapping.Wrap }
			};
			FlyoutBase.SetAttachedFlyout(target, prompt);
			prompt.ShowAt(target);
		}

		void RotateDrawings(IReadOnlySet<string> ids, int delta)
		{
			if (_drawingRenameBusy || closing || !SourceMatches())
				return;
			list.FinishEdit();
			var batch = _drawingRenameBatch!;
			DrawingFolderRow[] candidates = batch.Rows.Where(row => ids.Contains(row.Id) && IsHealthy(row)).Select(row => row with
			{
				ReadRotationQuarterTurns = (row.ReadRotationQuarterTurns + delta + 4) % 4,
				ManualTemplate = null,
				Fields = [],
				RevisionHistory = null,
				RevisionHistoryNeedsReview = false,
				RevisionFieldKey = null,
				ReviewConfirmed = false,
				Status = row.Template == null ? DrawingFolderRowStatus.Unmatched : DrawingFolderRowStatus.Ready,
				Warnings = row.Warnings.Where(warning => warning is "croppedPage" or "ambiguousPaperSize").ToArray(),
				Error = ""
			}).ToArray();
			if (candidates.Length == 0)
				return;

			Dictionary<string, DrawingFolderRow> rotated;
			try
			{
				rotated = MatchSelectedScheme(batch with { Rows = candidates }).Rows.ToDictionary(row => row.Id, StringComparer.Ordinal);
			}
			catch (InvalidDataException error)
			{
				status.Text = DrawingTemplateError(error);
				return;
			}
			list.PreserveViewport(() =>
			{
				_drawingRenameBatch = batch with { Rows = batch.Rows.Select(row => rotated.GetValueOrDefault(row.Id, row)).ToArray() };
				Recalculate();
				RefreshRows(rotated.Keys.ToHashSet(StringComparer.Ordinal), keepCurrentView: true);
			});
			int unmatched = rotated.Values.Count(row => row.Template == null);
			status.Text = rotated.Count == 1
				? UiText.L(unmatched == 1 ? "当前方向在所选方案中未匹配图幅。" : "已更新图纸方向，请重新读取图框信息。")
				: UiText.LF($"已更新 {rotated.Count} 份图纸方向，请重新读取图框信息。") +
					(unmatched > 0 ? "\n" + UiText.LF($"另有 {unmatched} 份未匹配，可调整方向或补充图幅。") : "");
		}

		int RequestedOcrWorkers() => RequestedDrawingOcrWorkers(parallelOcr, ocrThreads);

		void UpdateOcrWorkers()
		{
			ocrThreads.IsEnabled = parallelOcr.IsEnabled && parallelOcr.IsChecked == true;
			int previous = preferences.DrawingOcrWorkers;
			int requested = RequestedOcrWorkers();
			if (requested == previous)
				return;

			preferences.DrawingOcrWorkers = requested;
			try
			{
				preferences.Save(preferencesPath);
			}
			catch (Exception error) when (error is IOException or UnauthorizedAccessException)
			{
				preferences.DrawingOcrWorkers = previous;
				status.Text = UiText.L("无法保存图框识别并行设置。");
				Logger.Exception("Save drawing OCR worker preference", error);
			}
		}

		async Task ReadRowsAsync(IReadOnlySet<string>? targetIds)
		{
			if (_drawingRenameBusy || closing || readKeys.Count == 0 || !SourceMatches())
				return;
			list.FinishEdit();
			var scope = BatchRows().Where(row => row.Included && IsHealthy(row) &&
				(targetIds == null || targetIds.Contains(row.Id))).ToArray();
			var rowIds = scope.Where(row => row.Template != null).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
			if (rowIds.Count == 0)
			{
				status.Text = UiText.L("请先匹配所选方案中的图幅。");
				return;
			}
			int unmatched = scope.Length - rowIds.Count;
			await Run(async ct =>
			{
				DrawingFolderBatch input = _drawingRenameBatch!;
				string[] keys = readKeys.ToArray();
				int requestedWorkers = RequestedOcrWorkers();
				DrawingFolderBatch result = await Task.Run(() =>
				{
					Func<int, OcrService>? createWorkerOcr;
					try
					{
						createWorkerOcr = AutomationOcrFactory.CreateWorkerFactory(AppContext.BaseDirectory, OcrModelDirectory);
					}
					catch (IOException ex)
					{
						Logger.Warn("[DRAWING OCR] " + ex.Message);
						createWorkerOcr = null;
					}
					return service.ReadAsync(input, rowIds, OcrStrategy.PreferNative, reporter, ct, keys, createWorkerOcr, requestedWorkers);
				}, ct);
				_drawingRenameBatch = result;
				RememberUsed(result.Rows.Where(row => row.Status == DrawingFolderRowStatus.Read && rowIds.Contains(row.Id)));
				if (targetIds == null)
					RefreshReadResults();
				else
					list.PreserveViewport(RefreshReadResults);
				if (ct.IsCancellationRequested)
				{
					status.Text = UiText.L("已停止；已完成的结果保留。");
					progress.Stop(status.Text);
				}
				else
				{
					progress.Complete(UiText.L("图框读取完成"));
					status.Text = UiText.L("读取完成。请校对缺失字段与重复名称；手工修订值会保留。")
						+ (unmatched > 0 ? "\n" + UiText.LF($"已跳过 {unmatched} 份未指定样板的图纸。") : "")
						+ (usageWarning ? "\n" + UiText.L("近期样板记录未能保存；本次选择仍然有效。") : "");
				}
			});

			void RefreshReadResults()
			{
				Recalculate();
				BuildColumns();
				RefreshRows(targetIds == null ? null : rowIds, keepCurrentView: targetIds != null);
			}
		}

		void RemoveRows(IReadOnlyList<object> selection)
		{
			if (_drawingRenameBusy || closing || !SourceMatches()) return;
			HashSet<string> ids = selection.OfType<RenameRowVm>().Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
			if (ids.Count == 0) return;
			list.FinishEdit();
			_drawingRenameReviewFlyout?.Hide();
			list.ClearRowAndCellSelection();
			_drawingRenameBatch = _drawingRenameBatch with
			{
				Rows = _drawingRenameBatch.Rows.Where(row => !ids.Contains(row.Id)).ToArray()
			};
			Recalculate();
			RefreshRows(keepCurrentView: true);
		}
		void ApplyScope()
		{
			if (!(_drawingRenameBatch == null) && _drawingRenameBatch.Rows.Any((DrawingFolderRow r) => r.Included != Included(r)))
			{
				_drawingRenameBatch = _drawingRenameBatch with
				{
					Rows = _drawingRenameBatch.Rows.Select((DrawingFolderRow r) => r with
					{
						Included = Included(r)
					}).ToArray()
				};
			}
		}
		void ApplyTemplate(RenameRowVm vm, RenameTemplateChoice? choice, IReadOnlyList<object> editingItems)
		{
			if (!loading && !_drawingRenameBusy && choice != null && _drawingRenameBatch != null && SourceMatches() && vm.Selectable)
			{
				HashSet<string> selected = (from row in editingItems.OfType<RenameRowVm>()
					where row.Selectable
					select row.Id).ToHashSet(StringComparer.Ordinal);
				if (!selected.Contains(vm.Id))
				{
					selected = new HashSet<string> { vm.Id };
				}
				selected.IntersectWith(from row in _drawingRenameBatch.Rows.Where(IsHealthy)
					select row.Id);
				if (selected.Count != 0)
				{
					DrawingFolderBatch batch = _drawingRenameBatch with
					{
						Rows = (from r in _drawingRenameBatch.Rows.Where((DrawingFolderRow r) =>
							{
								if (selected.Contains(r.Id))
								{
									DrawingFolderTemplateReference template = r.Template;
									if ((object)template != null && !(template.Id != choice.Id))
									{
										return template.Revision != choice.Revision;
									}
									return true;
								}
								return false;
							})
							select r with
							{
								ManualTemplate = new DrawingFolderTemplateReference(choice.Id, choice.Revision)
							}).ToArray()
					};
					Dictionary<string, DrawingFolderRow> resolved;
					try
					{
						resolved = MatchSelectedScheme(batch).Rows.ToDictionary(row => row.Id);
					}
					catch (InvalidDataException error)
					{
						status.Text = DrawingTemplateError(error);
						return;
					}
					_drawingRenameBatch = _drawingRenameBatch with
					{
						Rows = _drawingRenameBatch.Rows.Select((DrawingFolderRow r) =>
						{
							DrawingFolderRow drawingFolderRow = resolved.GetValueOrDefault(r.Id);
							if ((object)drawingFolderRow == null)
							{
								if (!selected.Contains(r.Id))
								{
									return r;
								}
								drawingFolderRow = r with
								{
									ManualTemplate = new DrawingFolderTemplateReference(choice.Id, choice.Revision)
								};
							}
							return drawingFolderRow;
						}).ToArray()
					};
					var assignments = _drawingRenameBatch.Rows.Where(row => selected.Contains(row.Id)).ToArray();
					RememberUsed(assignments);
					Recalculate();
					status.Text = UiText.LF($"已将样板应用到 {selected.Count} 行；请重新读取图框信息。") + (usageWarning ? ("\n" + UiText.L("近期样板记录未能保存；本次选择仍然有效。")) : "");
					templateRefreshRows.UnionWith(selected);
					if (!templateRefreshQueued)
					{
						templateRefreshQueued = true;
						DispatcherQueue.TryEnqueue(() =>
						{
							templateRefreshQueued = false;
							HashSet<string> changedIds = templateRefreshRows.ToHashSet();
							templateRefreshRows.Clear();
							if (!closing)
							{
								RefreshRows(changedIds, keepCurrentView: true);
							}
						});
					}
				}
			}
		}
		void At(FrameworkElement element, int row)
		{
			Grid.SetRow(element, row);
			body.Children.Add(element);
		}
		IReadOnlyCollection<string> Blocked()
		{
			return (from s in _book.Sessions
				select s.FilePath into p
				where !string.IsNullOrWhiteSpace(p)
				select System.IO.Path.GetFullPath(p)).ToArray();
		}
		void BuildColumns()
		{
			IEnumerable<string> requestedColumns = readKeys.Where(key => key != DrawingFolderNameOptions.Discipline);
			if (readKeys.Contains(DrawingFolderNameOptions.Discipline))
				requestedColumns = requestedColumns.Concat(disciplines.Values.Select(field => field.Key));
			List<string> keys = (from k in requestedColumns.Append("revision").Concat((_drawingRenameBatch?.Rows ?? Array.Empty<DrawingFolderRow>()).SelectMany((DrawingFolderRow drawingFolderRow) => drawingFolderRow.Fields.Select((DrawingFolderField field) => field.Key)))
				where k != "$original" && k != "$sequence"
				select k).Distinct().ToList();
			string text = string.Join("\u001f", keys);
			TextBlock measure;
			if (!(text == columnSignature) || list.Columns.Count <= 0)
			{
				list.FinishEdit();
				displayedKeys = keys;
				bool flag = loading;
				loading = true;
				try
				{
					Dictionary<string, DrawingFolderRow> dictionary = (_drawingRenameBatch?.Rows ?? Array.Empty<DrawingFolderRow>()).ToDictionary((DrawingFolderRow drawingFolderRow) => drawingFolderRow.Id);
					foreach (RenameRowVm vm in rows.Where((RenameRowVm renameRowVm) => keys.Any((string key2) => !renameRowVm.Fields.ContainsKey(key2))))
					{
						if (dictionary.TryGetValue(vm.Id, out var row))
						{
							DrawingFolderTemplateReference reference = row.ManualTemplate ?? row.Template;
							DrawingInfoTemplate definition = templates.FirstOrDefault((DrawingInfoTemplate template) => template.Id == reference?.Id && template.Revision == reference?.Revision);
							vm.Fields = vm.Fields.Keys.Concat(keys).Distinct(StringComparer.Ordinal).ToDictionary((string result) => result, (string text2) =>
							{
								RenameFieldVm renameFieldVm = vm.Fields.GetValueOrDefault(text2);
								if (renameFieldVm == null)
								{
									string value = row.Value(text2);
									string raw = row.Fields.FirstOrDefault((DrawingFolderField field) => field.Key == text2)?.RawText ?? "";
									DrawingInfoTemplate drawingInfoTemplate = definition;
									renameFieldVm = new RenameFieldVm(value, raw, (object)drawingInfoTemplate != null && drawingInfoTemplate.Fields.Any((DrawingInfoField field) => field.Key == text2) && IsHealthy(row), (string value2) =>
									{
										Edit(row.Id, text2, value2);
									});
								}
								return renameFieldVm;
							});
						}
					}
				}
				finally
				{
					loading = flag;
				}
				list.Columns.Clear();
				columnSignature = text;
				DrawingFolderRow[] source = (_drawingRenameBatch?.Rows ?? Array.Empty<DrawingFolderRow>()).Take(200).ToArray();
				measure = new TextBlock
				{
					FontSize = UiTypography.Caption,
					FontFamily = list.FontFamily
				};
				list.Columns.Add(new DrawingValueColumn
				{
					Header = UiText.L("源文件"),
					FieldKey = DrawingFolderNameOptions.OriginalName,
					CanSort = true,
					SortDirection = ColumnSortDirection(DrawingFolderNameOptions.OriginalName),
					Width = new GridLength(Fit(source.Select((DrawingFolderRow r) => r.RelativePath), 130.0, 210.0)),
					MinWidth = 100.0,
					MaxWidth = 320.0,
					IsReadOnly = true,
					DisplayPath = "SourceName",
					ElementTag = "renameSourceFilename",
					SelectText = true,
					Read = (object obj2) => ((RenameRowVm)obj2).SourceName,
					HasValidationError = (object obj2) => ((RenameRowVm)obj2).ValidationFields.Contains("$source")
				});
				list.Columns.Add(new DrawingValueColumn
				{
					Header = filterPaper.Header(UiText.L("图幅 / 纸张尺寸")),
					CanSort = false,
					Width = new GridLength(132.0),
					MinWidth = 100.0,
					MaxWidth = 180.0,
					IsReadOnly = true,
					Read = (object obj2) => ((RenameRowVm)obj2).Paper
				});
				list.Columns.Add(new DrawingValueColumn
				{
					Header = filterTemplate.Header(UiText.L("图框样板")),
					CanSort = false,
					Width = new GridLength(Math.Min(320.0, Fit(templateChoices.Select((RenameTemplateChoice t) => t.DisplayName), 124.0, 284.0) + 36.0)),
					MinWidth = 160.0,
					MaxWidth = 320.0,
					DisplayPath = "TemplateName",
					ElementTag = "renameTemplateChoice",
					OpenChoiceOnClick = true,
					FieldKey = "$template",
					ParseClipboardValue = (object obj2, string text2) =>
					{
						RenameTemplateChoice[] array5 = ((RenameRowVm)obj2).TemplateChoices.Where((RenameTemplateChoice choice) => string.Equals(choice.Name, text2, StringComparison.OrdinalIgnoreCase) || string.Equals(choice.DisplayName, text2, StringComparison.OrdinalIgnoreCase) || choice.Id == text2).ToArray();
						return (array5.Length != 1) ? null : array5[0];
					},
					Read = (object obj2) => ((RenameRowVm)obj2).SelectedTemplateChoice?.DisplayName ?? UiText.L("未匹配样板"),
					CanEdit = (object obj2) => ((RenameRowVm)obj2).Selectable,
					HasValidationError = (object obj2) => ((RenameRowVm)obj2).ValidationFields.Contains("$template"),
					Choices = (object obj2) => ((RenameRowVm)obj2).TemplateChoices,
					Choice = (object obj2) => ((RenameRowVm)obj2).SelectedTemplateChoice,
					ChoiceDisplayMemberPath = "DisplayName",
					Write = (object obj2, object? value, IReadOnlyList<object> selected) =>
					{
						ApplyTemplate((RenameRowVm)obj2, (RenameTemplateChoice)value, selected);
					}
				});
				foreach (string key in displayedKeys)
				{
					string valueOrDefault = fieldNames.GetValueOrDefault(key, key);
					bool flag2 = key.Contains("discipline", StringComparison.OrdinalIgnoreCase) || valueOrDefault.Contains("专业", StringComparison.Ordinal);
					bool flag3 = key.Contains("subitem", StringComparison.OrdinalIgnoreCase) || key.Contains("subproject", StringComparison.OrdinalIgnoreCase) || valueOrDefault.Contains("子项", StringComparison.Ordinal);
					double num3 = ((key == "revision") ? 90 : ((key == "drawingNumber") ? 120 : ((key == "drawingTitle") ? 520 : (flag2 ? 96 : (flag3 ? 144 : 180)))));
					double num4 = ((key == "revision") ? 70 : ((key == "drawingNumber") ? 64 : ((key == "drawingTitle") ? 180 : (flag2 ? 48 : 64))));
					list.Columns.Add(new DrawingValueColumn
					{
						Header = key == "revision" ? filterRevision.Header(valueOrDefault) : valueOrDefault,
						CanSort = key == "drawingNumber",
						SortDirection = ColumnSortDirection(key),
						Width = ((key == "drawingTitle") ? new GridLength(1.0, GridUnitType.Star) : new GridLength(Fit(source.Select((DrawingFolderRow r) => r.Value(key)), num4, num3))),
						MinWidth = num4,
						MaxWidth = num3,
						FieldKey = key,
						DisplayPath = "Fields[" + key + "].Value",
						ElementTag = "renameField:" + key,
						Read = (object obj2) => ((RenameRowVm)obj2).Fields.GetValueOrDefault(key)?.Value ?? "",
						CanEdit = (object obj2) => ((RenameRowVm)obj2).Fields.GetValueOrDefault(key)?.Editable ?? false,
						HasValidationError = (object obj2) => ((RenameRowVm)obj2).ValidationFields.Contains(key),
						Write = (object obj2, object? value, IReadOnlyList<object> selected) =>
						{
							Edit(((RenameRowVm)obj2).Id, key, ((string)value) ?? "", selected);
						}
					});
				}
				list.Columns.Add(new DrawingValueColumn
				{
					Header = UiText.L("新文件名"),
					CanSort = false,
					Width = new GridLength(220.0),
					MinWidth = 150.0,
					MaxWidth = 360.0,
					IsReadOnly = true,
					Read = (object obj2) => ((RenameRowVm)obj2).NewName,
					Display = (object obj2) =>
					{
						RenameRowVm source2 = (RenameRowVm)obj2;
						Border border2 = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource DrawingNamePreviewBg}' CornerRadius='2' Padding='6,0' Tag='renameFilenamePreview'><TextBlock TextTrimming='CharacterEllipsis' VerticalAlignment='Center' FontSize='12'/></Border>", workspaceRoot);
						((TextBlock)border2.Child).SetBinding(TextBlock.TextProperty, new Binding
						{
							Source = source2,
							Path = new PropertyPath("NewName"),
							Mode = BindingMode.OneWay
						});
						((TextBlock)border2.Child).SetBinding(TextBlock.ForegroundProperty, new Binding
						{
							Source = source2,
							Path = new PropertyPath(nameof(RenameRowVm.NewNameForeground)),
							Mode = BindingMode.OneWay
						});
						return border2;
					}
				});
				list.Columns.Add(new DrawingValueColumn
				{
					Header = UiText.L("检查状态"),
					CanSort = false,
					Width = new GridLength(140.0),
					MinWidth = 100.0,
					MaxWidth = 220.0,
					IsReadOnly = true,
					Read = (object obj2) => ((RenameRowVm)obj2).Status,
					HasValidationError = (object obj2) => ((RenameRowVm)obj2).NeedsReview || ((RenameRowVm)obj2).ValidationFields.Count > 0,
					Display = (object obj2) =>
					{
						RenameRowVm vm2 = (RenameRowVm)obj2;
						TextBlock textBlock = new TextBlock
						{
							FontSize = UiTypography.Caption,
							TextTrimming = TextTrimming.CharacterEllipsis,
							Tag = "renameReviewText"
						};
						textBlock.SetBinding(TextBlock.TextProperty, new Binding
						{
							Source = vm2,
							Path = new PropertyPath("Status"),
							Mode = BindingMode.OneWay
						});
						Button button = new Button
						{
							Content = textBlock,
							Tag = "renameReviewDetails",
							Background = new SolidColorBrush(Colors.Transparent),
							BorderThickness = new Thickness(0.0),
							Padding = new Thickness(6.0, 0.0, 6.0, 0.0),
							MinHeight = 28.0,
							HorizontalAlignment = HorizontalAlignment.Stretch,
							HorizontalContentAlignment = HorizontalAlignment.Left
						};
						// The cell supplies the status foreground. Keep its background visible when hovering.
						button.Resources["ButtonBackgroundPointerOver"] = button.Background;
						button.Resources["ButtonBackgroundPressed"] = button.Background;
						ToolTipService.SetToolTip(button, UiText.L("查看问题字段、识别原文和具体原因"));
						button.Click += (object _, RoutedEventArgs _) =>
						{
							if (!closing && !_drawingRenameBusy)
							{
								DrawingFolderRow drawingFolderRow = _drawingRenameBatch?.Rows.FirstOrDefault((DrawingFolderRow drawingFolderRow2) => drawingFolderRow2.Id == vm2.Id);
								if ((object)drawingFolderRow != null)
								{
									DrawingFolderTemplateReference reference2 = drawingFolderRow.ManualTemplate ?? drawingFolderRow.Template;
									DrawingInfoTemplate template = templates.FirstOrDefault((DrawingInfoTemplate drawingInfoTemplate) => drawingInfoTemplate.Id == reference2?.Id && drawingInfoTemplate.Revision == reference2?.Revision);
									try
									{
										_drawingRenameReviewFlyout?.Hide();
										Flyout details = CreateDrawingRenameReviewFlyout(drawingFolderRow, template);
										_drawingRenameReviewFlyout = details;
										details.Closed += (object? obj3, object obj4) =>
										{
											if ((object)_drawingRenameReviewFlyout == details)
											{
												_drawingRenameReviewFlyout = null;
											}
										};
										details.ShowAt(button);
									}
									catch (Exception ex)
									{
										_drawingRenameReviewFlyout = null;
										status.Text = UiText.L("无法打开复核明细：") + ex.Message;
										Logger.Warn("[DRAWING-REVIEW] popup: " + ex);
									}
								}
							}
						};
						return button;
					}
				});
			}
			double Fit(IEnumerable<string> values, double minimum, double maximum)
			{
				double num5 = minimum;
				foreach (string value3 in values)
				{
					measure.Text = ((value3.Length > 128) ? value3.Substring(0, 128) : value3);
					measure.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
					num5 = Math.Max(num5, Math.Ceiling(measure.DesiredSize.Width) + 18.0);
				}
				return Math.Clamp(num5, minimum, maximum);
			}
		}
		void ClearTable()
		{
			Invalidate();
			scannedSchemeId = null;
			_drawingRenameBatch = null;
			rescanRequired = false;
			completedRows.Clear();
			list.FinishEdit(commit: false);
			loading = true;
			try
			{
				search.Text = "";
				foreach (var filter in filters)
					filter.Reset();
				list.SelectedItems.Clear();
				rows.Clear();
			}
			finally
			{
				loading = false;
			}
			BuildColumns();
			UpdateStats();
			preview.Show(null);
			status.Text = "";
			progress.Stop("");
			DialogVisuals(list).OfType<ScrollViewer>().FirstOrDefault()?.ChangeView(0.0, 0.0, null, disableAnimation: true);
		}
		static IEnumerable<DependencyObject> DialogVisuals(DependencyObject root)
		{
			yield return root;
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
			{
				foreach (DependencyObject item6 in DialogVisuals(VisualTreeHelper.GetChild(root, i)))
				{
					yield return item6;
				}
			}
		}
		static DrawingFolderField? TitleWithSpaces(DrawingFolderRow row) =>
			IsHealthy(row) && !row.ManualValues.ContainsKey("drawingTitle")
				? row.Fields.FirstOrDefault(field => field.Key == "drawingTitle" && field.Value.Any(char.IsWhiteSpace))
				: null;

		void StripTitleSpaces()
		{
			if (_drawingRenameBusy || !SourceMatches())
				return;

			list.FinishEdit();
			var batch = _drawingRenameBatch!;
			var changed = new HashSet<string>(StringComparer.Ordinal);
			var updatedRows = batch.Rows.Select(row =>
			{
				if (TitleWithSpaces(row) is not { } title)
					return row;

				string cleaned = string.Concat(title.Value.Where(character => !char.IsWhiteSpace(character)));
				changed.Add(row.Id);
				return row with
				{
					Fields = row.Fields.Select(field => field.Key == title.Key ? title with { Value = cleaned } : field).ToArray()
				};
			}).ToArray();
			if (changed.Count == 0)
			{
				State();
				return;
			}

			_drawingRenameBatch = batch with { Rows = updatedRows };
			Recalculate();
			RefreshRows(changed, keepCurrentView: true);
			status.Text = UiText.LF($"已去掉 {changed.Count} 份图纸图名中的空格。");
		}

		void Edit(string id, string key, string value, IReadOnlyList<object>? selected = null)
		{
			if (!loading && !_drawingRenameBusy && !(_drawingRenameBatch == null))
			{
				value = value.Trim();
				HashSet<string> targets = ((selected != null) ? (from row in selected.OfType<RenameRowVm>()
					where row.Fields.GetValueOrDefault(key)?.Editable ?? false
					select row.Id).ToHashSet() : null) ?? new HashSet<string> { id };
				_drawingRenameBatch = _drawingRenameBatch with
				{
					Rows = _drawingRenameBatch.Rows.Select((DrawingFolderRow r) =>
					{
						if (!targets.Contains(r.Id))
						{
							return r;
						}
						Dictionary<string, string> manualValues = new Dictionary<string, string>(r.ManualValues) { [key] = value };
						DrawingFolderRow drawingFolderRow = r with
						{
							ManualValues = manualValues,
							ReviewConfirmed = false
						};
						DrawingRevisionCheck revisionHistory = r.RevisionHistory;
						if ((object)revisionHistory != null && key == (r.RevisionFieldKey ?? "revision"))
						{
							revisionHistory = DrawingRevisionHistory.Compare(revisionHistory, drawingFolderRow.Value(key));
							drawingFolderRow = drawingFolderRow with
							{
								RevisionHistory = revisionHistory,
								RevisionHistoryNeedsReview = revisionHistory.NeedsReview,
								Warnings = r.Warnings.Where((string w) => !w.StartsWith("revisionTable", StringComparison.Ordinal)).Concat(revisionHistory.Warnings).Distinct()
									.ToArray()
							};
						}
						return drawingFolderRow;
					}).ToArray()
				};
				loading = true;
				try
				{
					foreach (RenameRowVm item7 in rows.Where((RenameRowVm row) => targets.Contains(row.Id)))
					{
						if (item7.Fields.TryGetValue(key, out RenameFieldVm value2))
						{
							value2.Value = value;
						}
					}
				}
				finally
				{
					loading = false;
				}
				Recalculate();
			}
		}
		void FitLayout()
		{
			if (closing || outerScroll == null || outerScroll.ViewportHeight <= 0)
				return;

			// Reserve the message and filename rows before the star-sized drawing table takes the remaining height.
			double top = body.TransformToVisual(outerScroll).TransformPoint(default).Y;
			double bottomInset = contentPanel == null ? 0 : contentPanel.Padding.Bottom + contentPanel.BorderThickness.Bottom;
			double height = Math.Max(0, outerScroll.ViewportHeight - top - bottomInset - 1);
			if (double.IsNaN(body.Height) || Math.Abs(body.Height - height) > 0.5)
				body.Height = height;
			bool compact = height < 500;
			body.RowSpacing = compact ? 2 : 5;
			explanation.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
		}
		static bool Included(DrawingFolderRow row)
		{
			return IsHealthy(row);
		}
		void Invalidate()
		{
			prepared = null;
		}
		static bool IsHealthy(DrawingFolderRow r)
		{
			bool flag = r.PageCount == 1;
			if (flag)
			{
				DrawingFolderRowStatus status2 = r.Status;
				bool flag2 = (uint)(status2 - 5) <= 1u;
				flag = !flag2;
			}
			return flag;
		}
		DrawingFolderNameOptions NameOptions()
		{
			return new DrawingFolderNameOptions
			{
				Fields = composer.SelectedFields,
				Separator = composer.SelectedSeparator,
				Prefix = prefix.Text,
				Suffix = suffix.Text,
				OmitEmptyFields = (omit.IsChecked == true)
			};
		}
		bool NeedsReview(DrawingFolderRow row)
		{
			DrawingFolderTemplateReference reference = row.ManualTemplate ?? row.Template;
			return RenameNeedsReview(row, templates.FirstOrDefault((DrawingInfoTemplate t) => t.Id == reference?.Id && t.Revision == reference?.Revision));
		}
		async Task<bool> Prepare(CancellationToken ct)
		{
			if (_drawingRenameBatch == null)
			{
				return false;
			}
			Recalculate();
			DrawingFolderOutputOptions options = new DrawingFolderOutputOptions(output.Text, (outputMode.SelectedIndex != 0) ? DrawingFolderOutputMode.RenameInPlace : DrawingFolderOutputMode.Copy, Blocked(), AllowNeedsReview: true);
			DrawingFolderBatch input = _drawingRenameBatch;
			DrawingFolderBatch drawingRenameBatch = await Task.Run(() => service.CheckNamesAsync(input, options, ct), ct);
			_drawingRenameBatch = drawingRenameBatch;
			RefreshRows();
			DrawingFolderRow[] array5 = _drawingRenameBatch.Rows.Where((DrawingFolderRow row) => row.Included && row.NameIssues.Count > 0).ToArray();
			if (array5.Length != 0)
			{
				status.Text = UiText.LF($"{array5.Length} 份文件存在问题，尚未执行。请修正后重试。") + "\n" + string.Join("\n", array5.Select((DrawingFolderRow row) => row.RelativePath + " — " + string.Join("；", row.NameIssues.Select(RenameIssue))));
				progress.Stop(UiText.L("文件名检查未通过"));
				return false;
			}
			prepared = await Task.Run(() => service.PrepareAsync(_drawingRenameBatch, options, ct), ct);
			status.Text = UiText.L("文件名检查通过");
			int num3 = Enumerable.Count(_drawingRenameBatch.Rows, (DrawingFolderRow row) => row.Included && NeedsReview(row));
			if (num3 > 0)
			{
				TextBlock textBlock = status;
				textBlock.Text = textBlock.Text + "\n" + UiText.LF($"其中 {num3} 份仍需人工复核；继续执行不会将其标记为已复核。");
			}
			progress.Complete(UiText.L("文件名检查通过"));
			return true;
		}
		void Recalculate()
		{
			if (!loading)
			{
				ApplyScope();
				Invalidate();
				completedRows.Clear();
				names = NameOptions();
				if (_drawingRenameBatch != null && composer.SelectedFields.Count > 0)
				{
					_drawingRenameBatch = service.PreviewNames(_drawingRenameBatch, names, disciplines);
				}
				UpdateStats();
			}
		}
		void RefreshDefinitions(string? selectedId = null)
		{
			selectedId ??= SelectedScheme()?.Id;
			var choices = UsableDrawingSchemes(DrawingTemplates.ReadCatalog());
			var selected = choices.FirstOrDefault(scheme => scheme.Id == selectedId);
			refreshingSchemes = true;
			try
			{
				schemePicker.ItemsSource = choices;
				schemePicker.SelectedItem = selected;
			}
			finally
			{
				refreshingSchemes = false;
			}
			templates = selected?.Layouts.Select(layout => layout.Template).OfType<DrawingInfoTemplate>().ToArray() ?? [];
			var sharedLabels = selected?.Layouts.ToDictionary(layout => layout.Id, layout => selected.Name + " · " + layout.Name);
			templateChoices = templates.Select(template => new RenameTemplateChoice(template.Id, template.Revision, template.Name,
				template.SharedLayout is { } layout
					? sharedLabels?.GetValueOrDefault(layout.LayoutId) ?? template.Name
					: StandaloneTemplateLabel(template))).ToArray();
			DrawingInfoField[] array5 = (from f in templates.SelectMany((DrawingInfoTemplate t) => t.Fields)
				group f by f.Key into g
				select g.First()).ToArray();
			disciplines.Clear();
			foreach (DrawingInfoTemplate template in templates)
			{
				if (DrawingFolderService.FindDisciplineField(template) is { } field)
					disciplines[new DrawingFolderTemplateReference(template.Id, template.Revision)] = field;
			}
			DrawingInfoField[] separateFields = templates.SelectMany(template =>
				template.Fields.Where(field => field != disciplines.GetValueOrDefault(new DrawingFolderTemplateReference(template.Id, template.Revision))))
				.DistinctBy(field => field.Key, StringComparer.Ordinal).ToArray();
			HashSet<string> hashSet = separateFields.Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
			if (disciplines.Count > 0) hashSet.Add(DrawingFolderNameOptions.Discipline);
			string[] array6 = [DrawingFolderNameOptions.Discipline, "drawingNumber", "revision", "drawingTitle"];
			foreach (string item3 in array6)
			{
				if (hashSet.Contains(item3) && !catalogKeys.Contains(item3))
				{
					readKeys.Add(item3);
				}
			}
			readKeys.IntersectWith(hashSet);
			catalogKeys = hashSet;
			array6 = fieldNames.Keys.Where((string k) =>
			{
				bool flag;
				switch (k)
				{
				case "drawingNumber":
				case "revision":
				case "drawingTitle":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				return !flag && k != "$original" && k != "$sequence";
			}).ToArray();
			foreach (string key in array6)
			{
				fieldNames.Remove(key);
			}
			DrawingInfoField[] array7 = array5;
			foreach (DrawingInfoField drawingInfoField in array7)
			{
				fieldNames[drawingInfoField.Key] = drawingInfoField.Name;
			}
			var disciplineChoice = (Key: DrawingFolderNameOptions.Discipline, Name: UiText.L("专业"));
			HashSet<string> disciplineOnlyKeys = disciplines.Values.Select(field => field.Key)
				.Except(separateFields.Select(field => field.Key), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
			var separateNames = separateFields.ToDictionary(field => field.Key, field => field.Name, StringComparer.Ordinal);
			composer.SetFields(fieldNames.Where(pair => !disciplineOnlyKeys.Contains(pair.Key))
				.Select(pair => (pair.Key, Name: separateNames.GetValueOrDefault(pair.Key) ?? pair.Value)).Prepend(disciplineChoice));
			readChoices.Children.Clear();
			var readingChoices = separateFields.Select(field => (field.Key, field.Name));
			if (disciplines.Count > 0) readingChoices = readingChoices.Prepend(disciplineChoice);
			foreach ((string captured, string label) in readingChoices)
			{
				CheckBox box = new CheckBox
				{
					Content = label,
					IsChecked = readKeys.Contains(captured),
					Tag = "renameReadField:" + captured,
					FontSize = UiTypography.Compact
				};
				box.Checked += (object _, RoutedEventArgs _) =>
				{
					Changed();
				};
				box.Unchecked += (object _, RoutedEventArgs _) =>
				{
					Changed();
				};
				readChoices.Children.Add(box);
				void Changed()
				{
					if (box.IsChecked == true)
					{
						readKeys.Add(captured);
					}
					else
					{
						readKeys.Remove(captured);
					}
					readStart.IsEnabled = readKeys.Count > 0 && read.IsEnabled;
				}
			}
		}
		static string StandaloneTemplateLabel(DrawingInfoTemplate template)
		{
			string paper = DrawingTemplatePaperLabel(template.DefinitionPaper, includeCustomDimensions: true);
			string name = template.Name;
			if (name.Equals(paper, StringComparison.CurrentCultureIgnoreCase))
				return name;
			if (name.Length > paper.Length && name.EndsWith(paper, StringComparison.CurrentCultureIgnoreCase) &&
				(name[^(paper.Length + 1)] is '-' or '_' or '·' or '/' || char.IsWhiteSpace(name[^(paper.Length + 1)])))
			{
				string scheme = name[..^paper.Length].TrimEnd(' ', '-', '_', '·', '/', '\t');
				if (scheme.Length > 0)
					return scheme + " · " + paper;
			}
			return name + " · " + paper;
		}

		DrawingTemplateStore.Scheme? SelectedScheme() => schemePicker.SelectedItem as DrawingTemplateStore.Scheme;

		DrawingFolderBatch MatchSelectedScheme(DrawingFolderBatch batch) => service.ApplyScheme(batch, null,
			scannedSchemeId ?? throw new InvalidOperationException("The drawing batch has no selected template scheme."));

		static string DisplayedRenameName(DrawingFolderRow row) =>
			string.Equals(row.NewFileName, ".pdf", StringComparison.OrdinalIgnoreCase) ? "" : row.NewFileName;

		IReadOnlyList<DrawingFolderRow> BatchRows() => _drawingRenameBatch?.Rows ?? Array.Empty<DrawingFolderRow>();

		DrawingRenameColumnFilter.Option TemplateFilterValue(DrawingFolderRow row)
		{
			var reference = row.ManualTemplate ?? row.Template;
			var choice = templateChoices.FirstOrDefault(item => item.Id == reference?.Id && item.Revision == reference?.Revision);
			return choice == null ? new("", UiText.L("未匹配样板")) : new(choice.Id, choice.DisplayName);
		}

		static DrawingRenameColumnFilter.Option PaperFilterValue(DrawingFolderRow row)
		{
			if (row.PageCount != 1 || row.WidthMm <= 0 || row.HeightMm <= 0)
				return new("", UiText.L("未记录图幅"));
			if (!row.PaperId.Equals("Custom", StringComparison.OrdinalIgnoreCase))
				return new(row.PaperId, row.PaperName);
			string size = FormattableString.Invariant($"{Math.Max(row.WidthMm, row.HeightMm):0.#} × {Math.Min(row.WidthMm, row.HeightMm):0.#}");
			return new("Custom:" + size, UiText.L("自定义图幅") + " · " + size);
		}

		void RefreshFilteredRows()
		{
			if (loading || closing || _drawingRenameBusy)
				return;
			list.FinishEdit();
			list.PreserveViewport(() => RefreshRows());
		}

		SortDirection? ColumnSortDirection(string? key) => sortKey != null && key == sortKey ? sortDirection : null;

		void ApplySort()
		{
			foreach (var column in list.Columns.OfType<DrawingValueColumn>().Where(column => column.CanSort == true))
				column.SortDirection = ColumnSortDirection(column.FieldKey);
			ReorderVisibleRows();
		}

		void ReorderVisibleRows()
		{
			var ordered = OrderRows(rows);
			if (!rows.SequenceEqual(ordered))
			{
				list.PreserveViewport(() => SynchronizeRows(ordered, selectFirstWhenEmpty: false));
				UpdateStats(refreshValues: false);
				UpdatePreview();
			}
		}

		RenameRowVm[] OrderRows(IEnumerable<RenameRowVm> items)
		{
			if (sortKey is not { } key)
				return items.OrderByDescending(row => row.HasIssues).ThenBy(row => row.SourceOrder).ToArray();

			string Value(RenameRowVm row) => key == DrawingFolderNameOptions.OriginalName
				? row.SourceName : row.Fields.GetValueOrDefault(key)?.Value ?? "";
			var ordered = sortDirection == SortDirection.Ascending
				? items.OrderBy(Value, sortComparer) : items.OrderByDescending(Value, sortComparer);
			return ordered.ThenBy(row => row.SourceOrder).ToArray();
		}

		void SynchronizeRows(IReadOnlyList<RenameRowVm> ordered, bool selectFirstWhenEmpty)
		{
			if (rows.SequenceEqual(ordered))
				return;
			var selected = list.SelectedItems.OfType<RenameRowVm>().Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
			var selectedItem = list.SelectedItem as RenameRowVm;
			bool wasLoading = loading;
			loading = true;
			try
			{
				DrawingTableView.Synchronize(rows, ordered);
				if (selectedItem != null && rows.Contains(selectedItem) && !list.SelectedItems.Contains(selectedItem))
					list.SelectedItems.Add(selectedItem);
				foreach (var item in rows.Where(row => selected.Contains(row.Id) && !list.SelectedItems.Contains(row)))
					list.SelectedItems.Add(item);
				if (selectFirstWhenEmpty && list.SelectedItems.Count == 0 && rows.Count > 0)
					list.SelectedItem = rows[0];
			}
			finally
			{
				loading = wasLoading;
			}
		}

		void RefreshRows(IReadOnlySet<string>? changedIds = null, bool keepCurrentView = false)
		{
			Dictionary<string, RenameRowVm> dictionary = rows.ToDictionary((RenameRowVm r) => r.Id);
			loading = true;
			try
			{
				List<RenameRowVm> list2 = new List<RenameRowVm>();
				int num3 = 0;
				string query = search.Text.Trim();
				foreach (DrawingFolderRow row in BatchRows())
				{
					num3++;
					bool visible = keepCurrentView ? dictionary.ContainsKey(row.Id) :
						filters.All(filter => filter.Matches(row)) && (query.Length == 0 ||
						row.RelativePath.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
						row.Fields.Select(field => row.Value(field.Key)).Concat(row.ManualValues.Values)
							.Any(value => value.Contains(query, StringComparison.CurrentCultureIgnoreCase)));
					if (visible)
					{
						if (changedIds != null)
						{
							RenameRowVm valueOrDefault = dictionary.GetValueOrDefault(row.Id);
							if (valueOrDefault != null && !changedIds.Contains(row.Id))
							{
								UpdateRowStatus(valueOrDefault, row);
								list2.Add(valueOrDefault);
								continue;
							}
						}
						DrawingFolderTemplateReference reference = row.ManualTemplate ?? row.Template;
						DrawingInfoTemplate definition = templates.FirstOrDefault((DrawingInfoTemplate t) => t.Id == reference?.Id && t.Revision == reference?.Revision);
						RenameRowVm valueOrDefault2 = dictionary.GetValueOrDefault(row.Id);
						List<string> first = displayedKeys;
						IEnumerable<string> enumerable = valueOrDefault2?.Fields.Keys;
						Dictionary<string, RenameFieldVm> fields = first.Concat(enumerable ?? Enumerable.Empty<string>()).Distinct(StringComparer.Ordinal).ToDictionary((string key) => key, (string key) =>
						{
							string value = row.Value(key);
							string raw = row.Fields.FirstOrDefault((DrawingFolderField f) => f.Key == key)?.RawText ?? "";
							DrawingInfoTemplate drawingInfoTemplate = definition;
							return new RenameFieldVm(value, raw, (object)drawingInfoTemplate != null && drawingInfoTemplate.Fields.Any((DrawingInfoField f) => f.Key == key) && IsHealthy(row), (string value2) =>
							{
								Edit(row.Id, key, value2);
							});
						});
						RenameRowVm renameRowVm = new RenameRowVm
						{
							Id = row.Id,
							SourceOrder = num3,
							SourceName = row.RelativePath,
							Paper = ((row.PageCount == 1) ? $"{row.PaperName} · {row.VisibleWidthMm:0.#} × {row.VisibleHeightMm:0.#}" : UiText.LF($"{row.PageCount} 页")),
							Match = RenameMatch(row.MatchRule),
							Selectable = IsHealthy(row),
							Fields = fields,
							TemplateChoices = templateChoices,
							SelectedTemplateChoice = templateChoices.FirstOrDefault((RenameTemplateChoice c) => c.Id == reference?.Id && c.Revision == reference?.Revision)
						};
						if (valueOrDefault2 != null)
						{
							RenameRowVm renameRowVm2 = valueOrDefault2;
							renameRowVm2.Fields = fields;
							renameRowVm2.Match = renameRowVm.Match;
							renameRowVm2.TemplateChoices = templateChoices;
							renameRowVm2.SelectedTemplateChoice = renameRowVm.SelectedTemplateChoice;
							UpdateRowStatus(renameRowVm2, row, definition);
							list2.Add(renameRowVm2);
						}
						else
						{
							UpdateRowStatus(renameRowVm, row, definition);
							list2.Add(renameRowVm);
						}
					}
				}
				// An edit updates existing row objects. Keep their positions and filter membership until the next view action.
				var ordered = keepCurrentView ? rows.Where(list2.ToHashSet().Contains).ToArray() : OrderRows(list2);
				SynchronizeRows(ordered, selectFirstWhenEmpty: true);
				list.RefreshValidationColors();
			}
			finally
			{
				loading = false;
			}
			ApplyScope();
			UpdateStats(refreshValues: false);
			UpdatePreview();
		}
		void RememberUsed(IEnumerable<DrawingFolderRow> selected)
		{
			try
			{
				usageWarning = false;
				service.RememberTemplates(selected);
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException))
			{
				usageWarning = true;
				Logger.Warn("[DRAWING-RENAME] recent template usage: " + ex.Message);
			}
		}
		void Report(DrawingFolderProgress p)
		{
			if (!closing && !_shutdownRequested)
			{
				progress.Update("", p.Done, p.Total);
				string stage = p.Stage;
				bool flag = ((stage == "scan" || stage == "read"));
				if (!flag && p.Row != null)
				{
					if ((object)_drawingRenameBatch == null)
					{
						_drawingRenameBatch = new DrawingFolderBatch
						{
							SourceDirectory = path.Text,
							Recursive = (recursive.IsChecked == true)
						};
					}
					List<DrawingFolderRow> list2 = _drawingRenameBatch.Rows.ToList();
					int num3 = list2.FindIndex((DrawingFolderRow r) => r.Id == p.Row.Id || string.Equals(r.SourcePath, p.Row.SourcePath, StringComparison.OrdinalIgnoreCase));
					if (num3 < 0)
					{
						list2.Add(p.Row);
					}
					else
					{
						list2[num3] = p.Row;
					}
					_drawingRenameBatch = _drawingRenameBatch with
					{
						Rows = list2
					};
					Recalculate();
					RefreshRows();
				}
			}
		}
		async Task Run(Func<CancellationToken, Task> action, string? cancelledMessage = null)
		{
			if (_drawingRenameBusy)
			{
				return;
			}
			list.FinishEdit();
			_drawingRenameReviewFlyout?.Hide();
			_drawingRenameBusy = true;
			preview.CancelPending();
			int generation = ++operationGeneration;
			reporter = new Progress<DrawingFolderProgress>((DrawingFolderProgress p) =>
			{
				if (generation == operationGeneration && _drawingRenameBusy && !closing && !_shutdownRequested)
				{
					Report(p);
				}
			});
			using CancellationTokenSource cancellation = new CancellationTokenSource();
			_drawingRenameCancel = cancellation;
			State();
			try
			{
				await action(cancellation.Token);
			}
			catch (OperationCanceledException)
			{
				status.Text = cancelledMessage ?? UiText.L("已停止；已完成的结果保留。");
				progress.Stop(status.Text);
			}
			catch (Exception ex2)
			{
				progress.Stop(UiText.L("操作未完成"));
				status.Text = UiText.L("操作未完成：") + DrawingTemplateError(ex2);
				Logger.Warn("[DRAWING-RENAME] " + ex2);
			}
			finally
			{
				operationGeneration++;
				_drawingRenameBusy = false;
				_drawingRenameCancel = null;
				_drawingRenameMutationPaths = null;
				_drawingRenameRestoring = false;
				UpdateStats();
				UpdatePreview();
				if (closing)
				{
					dialog.Hide();
				}
			}
		}
		HashSet<string> SelectedIds()
		{
			return (from RenameRowVm r in list.SelectedItems
				where r.Selectable
				select r.Id).ToHashSet(StringComparer.Ordinal);
		}
		bool SourceMatches()
		{
			try
			{
				return !rescanRequired && scannedSchemeId != null && scannedSchemeId == SelectedScheme()?.Id &&
					_drawingRenameBatch != null && string.Equals(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path.Text)), System.IO.Path.TrimEndingDirectorySeparator(_drawingRenameBatch.SourceDirectory), StringComparison.OrdinalIgnoreCase) && _drawingRenameBatch.Recursive == (recursive.IsChecked == true);
			}
			catch
			{
				return false;
			}
		}
		void State()
		{
			bool flag = SourceMatches() && composer.SelectedFields.Count > 0 && (_drawingRenameBatch?.Rows.Any((DrawingFolderRow r) => r.Included && IsHealthy(r)) ?? false);
			Control[] array5 = new Control[14]
			{
				path, browse, schemePicker, recursive, prefix, suffix, omit, read, search, clear,
				outputMode, output, outputBrowse, undo
			};
			for (int num3 = 0; num3 < array5.Length; num3++)
			{
				array5[num3].IsEnabled = !_drawingRenameBusy;
			}
			clear.IsEnabled = !_drawingRenameBusy && _drawingRenameBatch != null;
			scan.IsEnabled = !_drawingRenameBusy;
			supplementPaper.IsEnabled = !_drawingRenameBusy && SourceMatches() && SelectedDrawing() is { } selection && IsHealthy(selection);
			removeRows.IsEnabled = !_drawingRenameBusy && SourceMatches() && list.RowsSelectedForRemoval().Count > 0;
			stripTitleSpaces.IsEnabled = !_drawingRenameBusy && SourceMatches() &&
				BatchRows().Any(row => TitleWithSpaces(row) != null);
			var assigned = BatchRows().Where(row => row.Included && IsHealthy(row) && row.Template != null);
			read.IsEnabled = !_drawingRenameBusy && SourceMatches() && assigned.Any();
			readStart.IsEnabled = read.IsEnabled && readKeys.Count > 0;
			parallelOcr.IsEnabled = !_drawingRenameBusy;
			ocrThreads.IsEnabled = parallelOcr.IsEnabled && parallelOcr.IsChecked == true;
			dialog.IsPrimaryButtonEnabled = !_drawingRenameBusy & flag;
			dialog.IsSecondaryButtonEnabled = !_drawingRenameBusy & outputAvailable;
			dialog.PrimaryButtonText = ((outputMode.SelectedIndex == 0) ? UiText.L("复制并重命名") : UiText.L("执行原地重命名"));
			stop.IsEnabled = _drawingRenameBusy;
			stop.Visibility = ((!_drawingRenameBusy) ? Visibility.Collapsed : Visibility.Visible);
			TextBox textBox = output;
			bool isEnabled = (outputBrowse.IsEnabled = !_drawingRenameBusy && outputMode.SelectedIndex == 0);
			textBox.IsEnabled = isEnabled;
			undo.IsEnabled = !_drawingRenameBusy && (lastResult?.CanUndo ?? false);
			undo.Visibility = ((!undo.IsEnabled) ? Visibility.Collapsed : Visibility.Visible);
			list.IsEnabled = !_drawingRenameBusy && SourceMatches();
			preview.SetRotationEnabled(list.IsEnabled);
			composer.SetEnabled(!_drawingRenameBusy);
		}
		void UpdateDefaultOutput()
		{
			string text = null;
			try
			{
				if (!string.IsNullOrWhiteSpace(path.Text))
				{
					text = System.IO.Path.Combine(System.IO.Path.GetFullPath(path.Text.Trim()), "重命名");
				}
			}
			catch (ArgumentException)
			{
			}
			catch (NotSupportedException)
			{
			}
			catch (PathTooLongException)
			{
			}
			bool num3 = string.IsNullOrWhiteSpace(output.Text) || string.Equals(output.Text, generatedOutput, StringComparison.OrdinalIgnoreCase);
			generatedOutput = text;
			if (num3)
			{
				output.Text = text ?? "";
			}
		}
		void UpdateRowStatus(RenameRowVm item, DrawingFolderRow row, DrawingInfoTemplate? template = null)
		{
			DrawingFolderTemplateReference reference = row.ManualTemplate ?? row.Template;
			template ??= templates.FirstOrDefault(candidate => candidate.Id == reference?.Id && candidate.Revision == reference?.Revision);
			item.NewName = DisplayedRenameName(row);
			bool completed = completedRows.TryGetValue(row.Id, out var outcome);
			item.Status = completed ? outcome! : RenameStatus(row);
			item.ReviewLabel = row.Template == null ? UiText.L("未匹配样板") : UiText.L("需人工复核");
			item.NeedsReview = RenameNeedsReview(row, template);
			item.ValidationFields = item.NeedsReview || row.Error.Length > 0
				? BuildDrawingRenameReview(row, template).Select(issue => issue.FieldKey).OfType<string>().ToHashSet(StringComparer.Ordinal)
				: [];
			// Pending recognition is a work state. Highlight actual source, recognition, and naming problems.
			item.HasIssues = item.NeedsReview || !IsHealthy(row) || row.Error.Length > 0 ||
				(row.Status != DrawingFolderRowStatus.Ready || row.Fields.Count > 0 || row.ManualValues.Count > 0) && row.NameIssues.Count > 0;
			item.NewNameForeground = item.HasIssues ? palette.BorderBrush : palette.Background;
		}

		void UpdateStats(bool refreshValues = true)
		{
			IReadOnlyList<DrawingFolderRow> readOnlyList = _drawingRenameBatch?.Rows ?? Array.Empty<DrawingFolderRow>();
			stats.Text = UiText.LF($"{readOnlyList.Count} 个文件 · 已选 {SelectedIds().Count} 行 / {list.SelectedCellSlots.Count} 个单元格 · 可执行 {Enumerable.Count(readOnlyList, (DrawingFolderRow r) => r.Included && RenameReady(r))}");
			if (filters.Any(filter => filter.IsActive) || !string.IsNullOrWhiteSpace(search.Text))
				stats.Text += " · " + UiText.LF($"显示 {rows.Count} 行");
			if (refreshValues)
			{
				Dictionary<string, DrawingFolderRow> dictionary = readOnlyList.ToDictionary((DrawingFolderRow r) => r.Id);
				foreach (RenameRowVm item9 in rows)
				{
					if (dictionary.TryGetValue(item9.Id, out var value))
					{
						UpdateRowStatus(item9, value);
					}
				}
				list.RefreshValidationColors();
			}
			State();
		}
	}

	private bool DrawingRenameProtectsOpen(string path)
	{
		if (_drawingRenameRestoring)
		{
			return true;
		}
		try
		{
			return _drawingRenameMutationPaths?.Contains(System.IO.Path.GetFullPath(path)) ?? false;
		}
		catch
		{
			return false;
		}
	}

	private static bool DrawingRenameManualFormatNeedsReview(DrawingFolderRow row, DrawingInfoTemplate? template)
	{
		DrawingInfoField[] array = template?.Fields ?? Array.Empty<DrawingInfoField>();
		foreach (DrawingInfoField drawingInfoField in array)
		{
			if (drawingInfoField.Pattern.Length == 0 || !row.ManualValues.ContainsKey(drawingInfoField.Key))
			{
				continue;
			}
			try
			{
				if (!Regex.IsMatch(row.Value(drawingInfoField.Key), drawingInfoField.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50L)))
				{
					return true;
				}
			}
			catch (Exception ex) when ((ex is ArgumentException || ex is RegexMatchTimeoutException))
			{
				return true;
			}
		}
		return false;
	}

	private static IReadOnlyList<DrawingReviewItem> BuildDrawingRenameReview(DrawingFolderRow row, DrawingInfoTemplate? template)
	{
		List<DrawingReviewItem> list = new List<DrawingReviewItem>();
		Dictionary<string, DrawingInfoField> definitions = (template?.Fields ?? Array.Empty<DrawingInfoField>()).ToDictionary((DrawingInfoField f) => f.Key, StringComparer.Ordinal);
		Dictionary<string, DrawingFolderField> fields = row.Fields.ToDictionary((DrawingFolderField f) => f.Key, StringComparer.Ordinal);
		HashSet<string> hashSet = (row.NameFieldKeys ?? row.Fields.Select((DrawingFolderField f) => f.Key).ToArray()).ToHashSet(StringComparer.Ordinal);
		foreach (string item in fields.Keys.Concat(hashSet).Distinct(StringComparer.Ordinal))
		{
			fields.TryGetValue(item, out var value);
			definitions.TryGetValue(item, out var value2);
			bool flag = row.ManualValues.ContainsKey(item);
			bool flag2 = value2?.Required ?? value?.Required ?? false;
			string text = row.Value(item);
			string raw = value?.RawText ?? "";
			List<string> list2 = new List<string>();
			if (flag2 && string.IsNullOrWhiteSpace(text))
			{
				list2.Add(UiText.L("必填字段的当前值为空。"));
			}
			if (value == null && !flag && hashSet.Contains(item))
			{
				list2.Add(UiText.L("此命名字段尚未读取；请读取该字段或从名称组合中移除。"));
			}
			bool? flag3 = null;
			if (!string.IsNullOrEmpty(value2?.Pattern))
			{
				try
				{
					flag3 = Regex.IsMatch(text, value2.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50L));
					if (flag3 == false)
					{
						list2.Add(UiText.LF($"当前值不符合样板格式规则：{value2.Pattern}"));
					}
				}
				catch (ArgumentException)
				{
					list2.Add(UiText.LF($"样板格式规则无效，无法校验：{value2.Pattern}"));
				}
				catch (RegexMatchTimeoutException)
				{
					list2.Add(UiText.L("格式规则校验超时，请检查规则并人工复核。"));
				}
			}
			if (value != null && !flag && !row.ReviewConfirmed)
			{
				foreach (string item2 in value.Warnings.Distinct(StringComparer.Ordinal))
				{
					if ((!(item2 == "requiredEmpty") || (flag2 && string.IsNullOrWhiteSpace(text))) && (!(item2 == "patternMismatch") || flag3 != true))
					{
						list2.Add((item2 == "patternMismatch" && flag3 == false) ? "" : DrawingRenameReviewReason(item2));
					}
				}
				double? confidence = value.Confidence;
				if (confidence.HasValue)
				{
					double valueOrDefault = confidence.GetValueOrDefault();
					if (!double.IsFinite(valueOrDefault) || valueOrDefault < 0.0 || valueOrDefault > 1.0)
					{
						list2.Add(UiText.L("识别置信度无效，请核对原文。"));
					}
					else if (valueOrDefault < 0.95)
					{
						list2.Add(UiText.LF($"OCR 置信度低于 95%（约 {valueOrDefault:P1}），请核对原文。"));
					}
				}
				if (value.NeedsReview && !list2.Any((string r) => r.Length > 0))
				{
					list2.Add(UiText.L("识别结果要求人工复核，但未提供进一步原因。"));
				}
			}
			string text2 = string.Join("\n", list2.Where((string r) => r.Length > 0).Distinct(StringComparer.Ordinal));
			if (text2.Length > 0)
			{
				list.Add(new DrawingReviewItem(FieldName(item), raw, text, (value == null && !flag && hashSet.Contains(item)) ? text2 : Scope(text2, hashSet.Contains(item)), item));
			}
		}
		string text3 = row.RevisionFieldKey ?? template?.RevisionHistory?.RevisionFieldKey ?? "revision";
		DrawingRevisionCheck revisionHistory = row.RevisionHistory;
		if ((object)revisionHistory != null)
		{
			DrawingRevisionCheck compared = DrawingRevisionHistory.Compare(revisionHistory, row.Value(text3));
			List<string> list3 = compared.Warnings.Select((string code) =>
			{
				if (!(code == "revisionTableGap"))
				{
					if (code == "revisionTableMismatch")
					{
						return UiText.LF($"版次表最新为“{compared.LatestRevision}”，当前图纸版本为“{compared.DrawingRevision}”，两者不一致。");
					}
				}
				else if (compared.MissingRevisions.Length != 0)
				{
					return UiText.LF($"版次记录存在跳号，缺少：{string.Join(", ", compared.MissingRevisions)}");
				}
				return DrawingRenameReviewReason(code);
			}).ToList();
			if (revisionHistory.NeedsReview && revisionHistory.Warnings.Length == 0)
			{
				list3.Add(UiText.L("版次表要求人工复核，但未提供进一步原因。"));
			}
			if (list3.Count > 0)
			{
				list.Add(new DrawingReviewItem(UiText.L("版次记录表"), revisionHistory.RawText, row.Value(text3), Scope(string.Join("\n", list3.Distinct(StringComparer.Ordinal)), hashSet.Contains(text3)), text3));
			}
		}
		else
		{
			string[] array = row.Warnings.Where((string w) => w.StartsWith("revisionTable", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToArray();
			if (row.RevisionHistoryNeedsReview || array.Length != 0)
			{
				string reason = string.Join("\n", array.Select(DrawingRenameReviewReason).Append(UiText.L("未保留版次表证据，无法重新核对；请重新读取关联版本字段。")));
				list.Add(new DrawingReviewItem(UiText.L("版次记录表"), "", row.Value(text3), Scope(reason, hashSet.Contains(text3)), text3));
			}
		}
		if (row.NameIssues.Count > 0)
		{
			List<string> list4 = row.NameIssues.Distinct(StringComparer.Ordinal).Select(DrawingRenameReviewReason).ToList();
			if (row.NameIssues.Contains("unreadField") || row.NameIssues.Contains("notRead"))
			{
				string[] array2 = hashSet.Where((string key) => !fields.ContainsKey(key) && !row.ManualValues.ContainsKey(key)).Select(FieldName).ToArray();
				if (array2.Length != 0)
				{
					list4.Add(UiText.LF($"尚未读取的命名字段：{string.Join(", ", array2)}"));
				}
			}
			list.Add(new DrawingReviewItem(UiText.L("文件名"), "", row.NewFileName, string.Join("\n", list4.Distinct(StringComparer.Ordinal))));
		}
		if (row.Error.Length > 0)
		{
			bool flag4;
			switch (row.Error)
			{
			case "sourceChanged":
			case "sourceUnavailable":
			case "templateChanged":
			case "templateUnavailable":
			case "sourceSizeLimit":
				flag4 = true;
				break;
			default:
				flag4 = false;
				break;
			}
			string text4 = (flag4 ? DrawingRenameReviewReason(row.Error) : row.Error);
			list.Add(new DrawingReviewItem(UiText.L("文件"), "", row.RelativePath, UiText.LF($"读取或文件操作错误：{text4}"), "$source"));
		}
		if (row.Template == null || template == null)
		{
			string text5 = UiText.L("未匹配或无法加载图框样板。");
			if (hashSet.Count == 0)
			{
				text5 = text5 + "\n" + UiText.L("本次未使用图框字段命名，不依赖图框样板。");
			}
			list.Add(new DrawingReviewItem(UiText.L("图框样板"), "", template?.Name ?? "", text5, "$template"));
		}
		HashSet<string> fieldWarnings = row.Fields.SelectMany((DrawingFolderField f) => f.Warnings).ToHashSet(StringComparer.Ordinal);
		string[] array3 = row.Warnings.Where((string code) => !code.StartsWith("revisionTable", StringComparison.Ordinal) && !fieldWarnings.Contains(code)).Distinct(StringComparer.Ordinal).ToArray();
		if (array3.Length != 0)
		{
			list.Add(new DrawingReviewItem(UiText.L("页面 / 样板"), "", "", string.Join("\n", array3.Select(DrawingRenameReviewReason))));
		}
		return list.AsReadOnly();
		string FieldName(string key)
		{
			return definitions.GetValueOrDefault(key)?.Name ?? fields.GetValueOrDefault(key)?.Name ?? key;
		}
		static string Scope(string text6, bool relevant)
		{
			return text6 + "\n" + (relevant ? UiText.L("识别或版次提示不阻止本次重命名，仍需人工核对。") : UiText.L("此字段未参与本次命名；该字段问题不阻断本次命名。"));
		}
	}

	private static string DrawingRenameReviewReason(string code)
	{
		switch (code)
		{
		case "requiredEmpty":
			return UiText.L("必填字段未识别到文字，请检查选区或使用 OCR。");
		case "patternMismatch":
			return UiText.L("当前内容不符合样板定义的格式规则。");
		case "fieldOutOfPage":
			return UiText.L("字段选区超出此页范围，请修改样板位置。");
		case "ocrUnavailable":
			return UiText.L("OCR 引擎或模型不可用；本次未获得有效 OCR 结果。");
		case "textTruncated":
			return UiText.L("识别原文已被截断；此处仅展示实际保存的部分，请回看 PDF 原文。");
		case "frameMismatch":
			return UiText.L("图签无法定位或分格不匹配，请核对样板及页面位置。");
		case "pageCornerOnly":
			return UiText.L("此次按页面角点定位，未校验图签格线。");
		case "croppedPage":
			return UiText.L("页面使用裁剪边界，请核对字段相对位置。");
		case "ambiguousPaperSize":
			return UiText.L("图幅匹配不唯一，请手动指定合适的图框样板。");
		case "duplicateNumberRevision":
			return UiText.L("图号及版本与其他图纸重复，请核对。");
		case "revisionTableMismatch":
			return UiText.L("已有记录提示版次表最新记录与图纸版本不一致，请核对。");
		case "revisionTableGap":
			return UiText.L("版次记录存在跳号，请核对缺失记录。");
		case "revisionTableSequence":
			return UiText.L("版次存在重复、倒序或编码系列不一致。");
		case "revisionTableAmbiguous":
			return UiText.L("不能唯一确定版次列，请缩小选区到版次列或人工复核。");
		case "revisionTableEmpty":
			return UiText.L("未读取到版次记录，请检查版次表范围。");
		case "revisionTableOutside":
			return UiText.L("版次表范围超出页面，或图签定位失败。");
		case "revisionTableLowConfidence":
			return UiText.L("版次识别置信度不足，请核对版次原文。");
		case "revisionTableTooManyRows":
			return UiText.L("版次记录超过 200 行，请缩小选区。");
		case "unreadField":
			return UiText.L("文件名组合包含尚未读取的字段。");
		case "notRead":
			return UiText.L("尚未获得本次命名所需的字段信息。");
		case "needsReview":
			return UiText.L("命名字段或关联版次仍需复核，请查看对应问题条目。");
		case "duplicateName":
			return UiText.L("本批次有多个文件将使用同一目标名称，请调整组合或字段值。");
		case "invalidName":
		case "invalidCharacters":
			return UiText.L("目标文件名含 Windows 不允许的字符。");
		case "reservedName":
			return UiText.L("目标文件名为 Windows 保留名称，请修改。");
		case "nameTooLong":
			return UiText.L("目标文件名超过允许长度，请缩短字段或组合。");
		case "emptyName":
			return UiText.L("目标文件名为空，请添加名称字段。");
		case "trailingSpaceOrDot":
			return UiText.L("目标文件名不能以空格或点结尾。");
		case "sourceChanged":
			return UiText.L("源文件内容已变化，请重新检查并读取。");
		case "targetExists":
			return UiText.L("目标文件已存在，本次操作不会覆盖。");
		case "openInLypdf":
			return UiText.L("相关文件正在 LYPDF 中打开，请先关闭文件。");
		case "templateChanged":
		case "templateRequired":
		case "templateUnavailable":
			return UiText.L("图框样板缺失、不可用或已变化，请重新指定样板。");
		case "sourceUnavailable":
			return UiText.L("源文件被占用或无法访问，请检查文件状态。");
		case "outputDirectoryMissing":
		case "outputDirectoryUnavailable":
			return UiText.L("输出目录不可用，请检查路径和访问权限。");
		case "pathTooLong":
			return UiText.L("目标完整路径过长，请缩短目录或文件名。");
		case "outsideSourceRoot":
			return UiText.L("源文件不在所选文件夹内，请重新检查清单。");
		case "sourceSizeLimit":
			return UiText.L("源文件超过 256 MiB 读取限制。");
		default:
			return UiText.LF($"未识别的复核原因：{code}");
		}
	}

	private Flyout CreateDrawingRenameReviewFlyout(DrawingFolderRow row, DrawingInfoTemplate? template)
	{
		IReadOnlyList<DrawingReviewItem> items = BuildDrawingRenameReview(row, template);
		Grid content = DialogTheme.Load<Grid>("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource PanelBg}'/>", RootGrid);
		content.Tag = "reviewDetailsContent";
		content.RowSpacing = 7.0;
		GridLength[] array = new GridLength[4]
		{
			GridLength.Auto,
			GridLength.Auto,
			new GridLength(1.0, GridUnitType.Star),
			GridLength.Auto
		};
		foreach (GridLength height in array)
		{
			content.RowDefinitions.Add(new RowDefinition
			{
				Height = height
			});
		}
		StackPanel heading = new StackPanel
		{
			Spacing = 3.0
		};
		TextBlock textBlock = Text(UiText.L("人工复核明细"), selectable: false);
		textBlock.FontSize = UiTypography.Body;
		heading.Children.Add(textBlock);
		TextBlock textBlock2 = Text(row.RelativePath);
		textBlock2.Tag = "reviewDetailsFileSource";
		heading.Children.Add(textBlock2);
		heading.Children.Add(Text(UiText.L("复核提示不阻止重命名；文件名及来源安全检查仍生效。"), selectable: false, muted: true));
		heading.Children.Add(Text(UiText.L("识别原文可选中复制；本面板不会重新识别或确认复核。"), selectable: false, muted: true));
		content.Children.Add(heading);
		Grid header = Columns();
		int num = 0;
		string[] array2 = new string[3]
		{
			UiText.L("问题字段"),
			UiText.L("识别原文"),
			UiText.L("具体原因")
		};
		foreach (string value in array2)
		{
			TextBlock textBlock3 = Text(value, selectable: false, muted: true);
			Grid.SetColumn(textBlock3, num++);
			header.Children.Add(textBlock3);
		}
		Grid.SetRow(header, 1);
		content.Children.Add(header);
		ItemsControl itemsControl = new ItemsControl
		{
			Tag = "reviewDetailsItems",
			DataContext = items
		};
		foreach (DrawingReviewItem item in items)
		{
			Grid grid = Columns();
			grid.Padding = new Thickness(0.0, 7.0, 0.0, 7.0);
			grid.Children.Add(Text(item.Field));
			StackPanel stackPanel = new StackPanel
			{
				Spacing = 5.0
			};
			stackPanel.Children.Add((item.Raw.Length > 0) ? Text(item.Raw) : Text(UiText.L("无识别原文"), selectable: false, muted: true));
			if (item.CurrentValue != item.Raw)
			{
				stackPanel.Children.Add(Text((item.CurrentValue.Length > 0) ? UiText.LF($"当前值：{item.CurrentValue}") : UiText.L("当前值为空"), selectable: true, muted: true));
			}
			Grid.SetColumn(stackPanel, 1);
			grid.Children.Add(stackPanel);
			TextBlock textBlock4 = Text(item.Reason);
			Grid.SetColumn(textBlock4, 2);
			grid.Children.Add(textBlock4);
			Border border = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' BorderBrush='{ThemeResource CardBorder}' BorderThickness='0,0,0,1'/>", RootGrid);
			border.Child = grid;
			itemsControl.Items.Add(border);
		}
		if (items.Count == 0)
		{
			itemsControl.Items.Add(Text(UiText.L("当前没有待复核问题。"), selectable: false, muted: true));
		}
		ScrollViewer scrollViewer = new ScrollViewer
		{
			Content = new Border
			{
				Child = itemsControl,
				Padding = new Thickness(0.0, 0.0, 22.0, 0.0)
			},
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
		};
		Grid.SetRow(scrollViewer, 2);
		content.Children.Add(scrollViewer);
		Button close = new Button
		{
			Content = UiText.L("关闭"),
			Tag = "reviewDetailsClose",
			HorizontalAlignment = HorizontalAlignment.Right,
			MinHeight = 28.0,
			Padding = new Thickness(12.0, 3.0, 12.0, 3.0),
			FontSize = UiTypography.Compact
		};
		Grid.SetRow(close, 3);
		content.Children.Add(close);
		Style style = new Style(typeof(FlyoutPresenter));
		style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12.0)));
		style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
		double num2 = RootGrid.XamlRoot?.Size.Width ?? RootGrid.ActualWidth;
		double num3 = RootGrid.XamlRoot?.Size.Height ?? RootGrid.ActualHeight;
		if (!double.IsFinite(num2) || num2 <= 0.0)
		{
			num2 = 1000.0;
		}
		if (!double.IsFinite(num3) || num3 <= 0.0)
		{
			num3 = 720.0;
		}
		style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
		style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, Math.Max(124.0, num2 - 32.0)));
		style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, Math.Max(144.0, num3 - 32.0)));
		Flyout flyout = new Flyout
		{
			Content = content,
			Placement = FlyoutPlacementMode.Bottom,
			FlyoutPresenterStyle = style
		};
		Size();
		SizeChangedEventHandler resized = (object _, SizeChangedEventArgs _) =>
		{
			Size();
		};
		flyout.Opened += (object? _, object _) =>
		{
			RootGrid.SizeChanged += resized;
			DispatcherQueue.TryEnqueue(() =>
			{
				if (content.IsLoaded)
				{
					Size();
				}
			});
		};
		flyout.Closed += (object? _, object _) =>
		{
			RootGrid.SizeChanged -= resized;
		};
		close.Click += (object _, RoutedEventArgs _) =>
		{
			flyout.Hide();
		};
		content.KeyDown += (object _, KeyRoutedEventArgs args) =>
		{
			if (args.Key == VirtualKey.Escape)
			{
				args.Handled = true;
				flyout.Hide();
			}
		};
		return flyout;
		static Grid Columns()
		{
			Grid grid2 = new Grid
			{
				ColumnSpacing = 10.0
			};
			double[] array3 = new double[3] { 1.0, 2.2, 2.8 };
			foreach (double value2 in array3)
			{
				grid2.ColumnDefinitions.Add(new ColumnDefinition
				{
					Width = new GridLength(value2, GridUnitType.Star)
				});
			}
			return grid2;
		}
		void Size()
		{
			double num4 = RootGrid.XamlRoot?.Size.Width ?? RootGrid.ActualWidth;
			double num5 = RootGrid.XamlRoot?.Size.Height ?? RootGrid.ActualHeight;
			if (num4 <= 0.0)
			{
				num4 = 1000.0;
			}
			if (num5 <= 0.0)
			{
				num5 = 720.0;
			}
			content.Width = Math.Min(900.0, Math.Max(100.0, num4 - 64.0));
			content.RequestedTheme = DialogTheme.ResolveTheme(RootGrid);
			Windows.Foundation.Size availableSize = new Windows.Foundation.Size(content.Width, double.PositiveInfinity);
			heading.Measure(availableSize);
			header.Measure(availableSize);
			close.Measure(availableSize);
			double num6 = heading.DesiredSize.Height + header.DesiredSize.Height + close.DesiredSize.Height + content.RowSpacing * 3.0;
			content.Height = Math.Min(Math.Max(120.0, num5 - 96.0), Math.Max(num6 + 44.0, Math.Min(560.0, num6 + (double)(items.Count * 70))));
		}
		TextBlock Text(string text, bool selectable = true, bool muted = false)
		{
			TextBlock textBlock5 = DialogTheme.Load<TextBlock>(muted ? "<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Foreground='{ThemeResource MutedFg}'/>" : "<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Foreground='{ThemeResource ListFg}'/>", RootGrid);
			textBlock5.Text = text;
			textBlock5.FontSize = UiTypography.Compact;
			textBlock5.TextWrapping = TextWrapping.Wrap;
			textBlock5.IsTextSelectionEnabled = selectable;
			return textBlock5;
		}
	}

	private bool TryCopyDrawingReviewText()
	{
		if (!(_drawingRenameReviewFlyout?.Content is FrameworkElement { IsLoaded: not false }))
		{
			return false;
		}
		DependencyObject dependencyObject = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as DependencyObject;
		while (dependencyObject != null)
		{
			if (dependencyObject is TextBlock { IsTextSelectionEnabled: not false } textBlock)
			{
				if (textBlock.SelectedText.Length > 0)
				{
					try
					{
						DataPackage dataPackage = new DataPackage();
						dataPackage.SetText(textBlock.SelectedText);
						Clipboard.SetContent(dataPackage);
					}
					catch (Exception ex)
					{
						Logger.Warn("[DRAWING-REVIEW] clipboard copy: " + ex.Message);
					}
				}
				break;
			}
			dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
		}
		return true;
	}

	private async Task ShowDrawingSetDirectoryAsync(string? preferencesPath = null, string? testCsvPath = null,
		Action<DrawingPagePreview>? previewOpened = null, string title = "导出图纸集目录")
	{
		PdfDocument document = _doc;
		if (document == null || document.IsDisposed)
		{
			TxtStatus.Text = UiText.L("请先打开 PDF。");
			return;
		}
		TabSession session = _s;
		if (_drawingTemplateClosing is { } templateClosing)
		{
			await templateClosing.Task;
			if (_shutdownRequested || session != _s || document != _doc || document.IsDisposed)
				return;
		}
		if (_overlayOn)
		{
			TxtStatus.Text = UiText.L("请先退出对比模式，再读取图框信息。");
			return;
		}
		if (_regionDialogOpen || DialogHost.IsOpen)
		{
			TxtStatus.Text = UiText.L("请先结束当前操作，再读取图框信息。");
			return;
		}
		FinishInlineText();
		if (_contentTextEditor != null && (!await CompleteContentTextAsync() || _shutdownRequested ||
			session != _s || document != _doc || document.IsDisposed || _regionDialogOpen || DialogHost.IsOpen || _overlayOn))
			return;
		int version = document.ContentVersion;
		DrawingTemplateStore.Scheme[] schemes;
		try
		{
			schemes = UsableDrawingSchemes(DrawingTemplates.ReadCatalog());
		}
		catch (Exception error)
		{
			TxtStatus.Text = UiText.L("样板操作失败：") + DrawingTemplateError(error);
			return;
		}
		_regionDialogOpen = true;
		CancellationTokenSource workflow = new CancellationTokenSource();
		CancellationTokenSource operation;
		bool busy;
		bool closing;
		bool editing;
		int generation;
		DrawingSetDirectoryService service;
		ObservableCollection<DrawingSetDirectoryRow> rows;
		DrawingDirectoryTemplateChoice[] choices;
		Dictionary<(string Key, string Name), string> fieldIds;
		(string Key, string Name)[] columns;
		string signature;
		TextBox range;
		ComboBox schemePicker;
		ComboBox strategy;
		Button match;
		Button read;
		Button stop;
		Button stripTitleSpaces;
		Button supplementPaper;
		Button exportCsv;
		TextBlock summary;
		TextBlock status;
		DrawingTableView table;
		ContentDialog dialog;
		DialogProgress progress;
		bool refreshingSchemes = false;
		bool outputStateQueued = false;
		DrawingPagePreview? preview = null;
		var noTemplate = new DrawingDirectoryTemplateChoice(UiText.L("未匹配样板"), null);
		ViewerPreferences preferences = preferencesPath == null ? _viewerPreferences : ViewerPreferences.Load(preferencesPath);
		var (parallelOcr, ocrThreads) = CreateDrawingOcrControls(preferences.DrawingOcrWorkers, "drawingDirectory");
		try
		{
			_regionWorkflowCancel = workflow;
			operation = null;
			busy = false;
			closing = false;
			editing = false;
			bool initialized = false;
			generation = 0;
			service = new DrawingSetDirectoryService(DrawingTemplates, DrawingInfo);
			rows = new ObservableCollection<DrawingSetDirectoryRow>();
			choices = [noTemplate];
			schemePicker = CreateDrawingSchemePicker(schemes, "drawingDirectoryScheme");
			fieldIds = new Dictionary<(string, string), string>();
			columns = Array.Empty<(string, string)>();
			signature = "";
			range = new TextBox
			{
				Header = UiText.L("页范围（实际页序号）"),
				Text = $"1-{document.PageCount}",
				MinWidth = 160.0,
				Tag = "drawingDirectoryRange"
			};
			strategy = new ComboBox
			{
				Header = UiText.L("文字提取方式"),
				ItemsSource = new string[3]
				{
					UiText.L("优先原生文字，必要时 OCR"),
					UiText.L("仅原生文字"),
					UiText.L("强制 OCR")
				},
				SelectedIndex = 0,
				MinWidth = 250.0,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				Tag = "drawingDirectoryStrategy"
			};
			match = new Button
			{
				Content = UiText.L("检查图幅 / 匹配样板"),
				Style = (Style)Application.Current.Resources["AccentButtonStyle"],
				Tag = "drawingDirectoryMatch"
			};
			read = new Button
			{
				Content = UiText.L("读取图框信息"),
				Style = (Style)Application.Current.Resources["AccentButtonStyle"],
				IsEnabled = false,
				Tag = "drawingReadDirectory"
			};
			stop = new Button
			{
				Content = UiText.L("停止"),
				IsEnabled = false,
				Tag = "drawingStopDirectory"
			};
			stripTitleSpaces = DialogTheme.Load<Button>("""
				<Button xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
					Background='{ThemeResource DangerBg}' Foreground='{ThemeResource DangerFg}' BorderBrush='{ThemeResource DangerFg}' />
				""", RootGrid);
			stripTitleSpaces.Content = UiText.L("去掉图名空格");
			stripTitleSpaces.Tag = "drawingDirectoryStripTitleSpaces";
			ToolTipService.SetToolTip(stripTitleSpaces, UiText.L("清理本批已识别的图名，保留手动修改。"));
			supplementPaper = new Button { Content = UiText.L("补充图幅…"), Tag = "drawingDirectorySupplementPaper" };
			summary = new TextBlock
			{
				FontSize = UiTypography.Compact,
				TextWrapping = TextWrapping.Wrap,
				Tag = "drawingDirectorySelection"
			};
			status = new TextBlock
			{
				Text = DrawingSchemePrompt(schemes.Length),
				FontSize = UiTypography.Compact,
				TextWrapping = TextWrapping.Wrap,
				IsTextSelectionEnabled = true,
				Tag = "drawingDirectoryStatus"
			};
			table = DrawingTableView.Create(RootGrid, "drawingDirectoryRows");
			table.ItemsSource = rows;
			ScrollViewer.SetHorizontalScrollBarVisibility(table, ScrollBarVisibility.Auto);
			table.Loaded += (_, _) => table.EnableWideScrollBars();
			table.MinHeight = 100.0;
			table.Height = 256.0;
			table.MaxWidth = 1180.0;
			table.RowAppearance = (object _) => ((Microsoft.UI.Xaml.Media.Brush? Background, Microsoft.UI.Xaml.Media.Brush? Foreground))(Background: null, Foreground: table.Foreground);
			table.HeadersVisibility = TableViewHeadersVisibility.Columns;
			DrawingTableView drawingTableView = table;
			double rowHeaderWidth = (table.RowHeaderMinWidth = 0.0);
			drawingTableView.RowHeaderWidth = rowHeaderWidth;
			table.ClipboardMessage = (string message) =>
			{
				status.Text = message;
			};
			ToolbarFlowPanel toolbarFlowPanel = new ToolbarFlowPanel
			{
				Spacing = 6.0,
				Tag = "drawingDirectorySelectionCommands"
			};
			foreach (Button item3 in table.SelectionButtons("drawingDirectorySelect",
				item => ((DrawingSetDirectoryRow)item).Included,
				(item, selected) =>
				{
					var row = (DrawingSetDirectoryRow)item;
					row.Included = selected && row.CanGenerateName;
				}))
			{
				toolbarFlowPanel.Children.Add(item3);
			}
			toolbarFlowPanel.Children.Add(stripTitleSpaces);
			toolbarFlowPanel.Children.Add(supplementPaper);
			ToolbarFlowPanel toolbarFlowPanel2 = new ToolbarFlowPanel
			{
				Spacing = 6.0
			};
			UIElement[] array = [match, read, parallelOcr, new TextBlock
			{
				Text = UiText.L("线程数"), FontSize = UiTypography.Compact, VerticalAlignment = VerticalAlignment.Center
			}, ocrThreads, stop, summary];
			foreach (UIElement item in array)
			{
				toolbarFlowPanel2.Children.Add(item);
			}
			StackPanel stackPanel = new StackPanel
			{
				Spacing = 7.0
			};
			stackPanel.Children.Add(RegionDialogRow(schemePicker, strategy, range));
			stackPanel.Children.Add(toolbarFlowPanel2);
			stackPanel.Children.Add(toolbarFlowPanel);
			Grid grid = new Grid
			{
				RowSpacing = 7.0,
				MinWidth = 720.0,
				MaxWidth = 1180.0,
				Tag = "drawingDirectoryBody"
			};
			grid.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			grid.RowDefinitions.Add(new RowDefinition
			{
				Height = new GridLength(1.0, GridUnitType.Star)
			});
			grid.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			grid.Children.Add(stackPanel);
			Border previewSurface = DialogTheme.Load<Border>("""
				<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource SubtleBg}'
					BorderBrush='{ThemeResource CardBorder}' BorderThickness='1' CornerRadius='4' Padding='8' />
				""", RootGrid);
			preview = new DrawingPagePreview(previewSurface, drawingPreviewTag: "drawingDirectoryPreview");
			previewOpened?.Invoke(preview);
			Grid tableRegion = new() { MinHeight = 100 };
			ColumnDefinition tableColumn = new() { Width = new GridLength(3, GridUnitType.Star), MinWidth = 205 };
			ColumnDefinition previewColumn = new() { Width = new GridLength(1.15, GridUnitType.Star), MinWidth = 136, MaxWidth = 355 };
			var splitter = new DrawingPreviewSplitter(tableRegion, tableColumn, previewColumn) { Tag = "drawingDirectoryPreviewSplitter" };
			tableRegion.ColumnDefinitions.Add(tableColumn);
			tableRegion.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(splitter.Width) });
			tableRegion.ColumnDefinitions.Add(previewColumn);
			tableRegion.Children.Add(table);
			Grid.SetColumn(splitter, 1);
			tableRegion.Children.Add(splitter);
			Grid.SetColumn(previewSurface, 2);
			tableRegion.Children.Add(previewSurface);
			Grid.SetRow(tableRegion, 1);
			grid.Children.Add(tableRegion);
			ScrollViewer scrollViewer = new ScrollViewer
			{
				Content = status,
				MaxHeight = 80.0,
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
			};
			Grid.SetRow(scrollViewer, 2);
			grid.Children.Add(scrollViewer);
			exportCsv = new Button
			{
				Tag = "drawingDirectoryExportCsv",
				Content = UiText.L("导出 CSV"),
				Style = (Style)Application.Current.Resources["AccentButtonStyle"]
			};
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			Grid.SetRow(exportCsv, 3);
			grid.Children.Add(exportCsv);
			dialog = new ContentDialog
			{
				Content = grid,
				PrimaryButtonText = UiText.L("生成书签"),
				SecondaryButtonText = UiText.L("生成页面标签"),
				CloseButtonText = UiText.L("关闭"),
				IsPrimaryButtonEnabled = false,
				IsSecondaryButtonEnabled = false,
				PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"]
			};
			dialog.Resources["ContentDialogMaxWidth"] = 1240.0;
			MovableDialog.DragState movable = MovableDialog.Enable(dialog, UiText.L(title));
			LocalScrollDialog.Enable(dialog);
			progress = new DialogProgress(dialog, "drawingDirectoryProgress");
			_bookmarkDialog = dialog;
			table.ApplyCellEdits = (IReadOnlyList<DrawingTableView.CellEdit> edits) =>
			{
				if ((busy | closing) || !Current())
				{
					throw new OperationCanceledException();
				}
				(DrawingSetDirectoryRow Row, DrawingDirectoryTemplateChoice Choice)[] templateEdits = (from edit in edits
					where edit.Column.FieldKey == "$template"
					select (Row: (DrawingSetDirectoryRow)edit.Item, Choice: (DrawingDirectoryTemplateChoice)edit.Value)).ToArray();
				DrawingTableView.CellEdit[] fields = edits.Where((DrawingTableView.CellEdit edit) => edit.Column.FieldKey != "$template").ToArray();
				if (templateEdits.Any(((DrawingSetDirectoryRow Row, DrawingDirectoryTemplateChoice Choice) edit) => edit.Row.Assignment.Paper.Template != edit.Choice.Reference && fields.Any((DrawingTableView.CellEdit field) => field.Item == edit.Row)))
				{
					throw new FormatException(UiText.L("更换样板后请重新读取，再修改字段。"));
				}
				table.PreserveViewport(() =>
				{
					if (templateEdits.Length != 0)
					{
						AssignTemplates(templateEdits);
					}
					editing = true;
					try
					{
						DrawingTableView.CellEdit[] array2 = fields;
						foreach (DrawingTableView.CellEdit cellEdit in array2)
						{
							string key = cellEdit.Column.ElementTag.Substring("drawingResultField:".Length);
							((DrawingSetDirectoryRow)cellEdit.Item).Values[key].Text = (string)cellEdit.Value;
						}
					}
					finally
					{
						editing = false;
					}
					Revalidate();
					FitWidths(fields.Select(edit => edit.Column).Distinct());
					State();
				});
			};
			match.Click += async (object _, RoutedEventArgs _) =>
			{
				await Inspect();
			};
			read.Click += async (object _, RoutedEventArgs _) =>
			{
				await Read();
			};
			stop.Click += (object _, RoutedEventArgs _) =>
			{
				operation?.Cancel();
			};
			parallelOcr.Checked += (_, _) => SaveOcrWorkers();
			parallelOcr.Unchecked += (_, _) => SaveOcrWorkers();
			ocrThreads.SelectionChanged += (_, _) => SaveOcrWorkers();
			strategy.SelectionChanged += (_, _) => State();
			stripTitleSpaces.Click += (_, _) => StripTitleSpaces();
			table.SelectionChanged += (_, _) => UpdatePreview();
			table.CurrentCellChanged += (_, _) => UpdatePreview();
			preview.RotationRequested += (id, delta) => RotatePages(rows.Where(row => row.Assignment.Paper.Id == id), delta);
			DrawingSetDirectoryRow? supplementSource = null;
			var store = DrawingTemplates;
			supplementPaper.Flyout = DrawingLayoutSupplementFlyout.Create(store, () =>
			{
				supplementSource = !busy && Current() ? SelectedPage() : null;
				return supplementSource == null ? null : PaperFromListedRow(supplementSource.Assignment.Paper);
			}, () => schemePicker.SelectedItem is DrawingTemplateStore.Scheme scheme
				? store.ReadCatalog().Schemes.FirstOrDefault(candidate => candidate.Id == scheme.Id) : null,
				fixedScheme: true, result =>
				{
					if (supplementSource != null && !busy && Current() && rows.Contains(supplementSource))
						ApplySupplement(supplementSource, result);
				}, DrawingTemplateError);
			table.AppendRowCommands = (menu, items) =>
			{
				var selectedRows = items.OfType<DrawingSetDirectoryRow>().Where(CanPreview).ToArray();
				if (selectedRows.Length == 0 || busy || !Current())
					return;
				var reread = new MenuFlyoutItem { Name = "DirectoryRereadRow",
					Text = UiText.L(selectedRows.Length > 1 ? "重新读取所选图纸的图框信息" : "重新读取此图纸的图框信息"),
					IsEnabled = selectedRows.Any(row => row.Assignment.Paper.Template != null) };
				reread.Click += async (_, _) => await Read(selectedRows.Select(row => row.Page).ToHashSet());
				menu.Items.Add(reread);
				AddRotation("DirectoryRotateLeft", "向左旋转 90°（用于预览和读取）", -1);
				AddRotation("DirectoryRotateRight", "向右旋转 90°（用于预览和读取）", 1);

				void AddRotation(string name, string label, int delta)
				{
					var action = new MenuFlyoutItem { Name = name, Text = UiText.L(label) };
					action.Click += (_, _) => RotatePages(selectedRows, delta);
					menu.Items.Add(action);
				}
			};
			schemePicker.SelectionChanged += (_, _) =>
			{
				if (busy || refreshingSchemes)
					return;
				UpdateTemplateChoices();
				ResetMatches(schemePicker.SelectedIndex < 0 ? DrawingSchemePrompt(schemes.Length)
					: UiText.L("请检查图幅，按所选方案匹配各页样板。"));
			};
			range.TextChanged += (object _, TextChangedEventArgs _) =>
			{
				if (initialized && !busy)
					ResetMatches(schemePicker.SelectedIndex < 0 ? DrawingSchemePrompt(schemes.Length)
						: UiText.L("页范围已改变，请重新匹配样板。"));
			};
			dialog.Closing += (ContentDialog _, ContentDialogClosingEventArgs args) =>
			{
				closing = true;
				preview.CancelPending();
				if (busy)
				{
					args.Cancel = true;
					operation?.Cancel();
				}
			};
			exportCsv.Click += async (_, _) => await ExportCsvAsync();
			dialog.PrimaryButtonClick += (_, args) =>
			{
				args.Cancel = true;
				OpenNameOutput(pageLabels: false, "PrimaryButton");
			};
			dialog.SecondaryButtonClick += (_, args) =>
			{
				args.Cancel = true;
				OpenNameOutput(pageLabels: true, "SecondaryButton");
			};
			dialog.Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
			{
				DispatcherQueue.TryEnqueue(() =>
				{
					if (!initialized && Current())
					{
						initialized = true;
						FrameworkElement surface = movable.Surface;
						if ((object)surface != null && surface.ActualWidth > 0.0 && surface.ActualHeight > 0.0)
						{
							double val = surface.ActualWidth * 1.2;
							double val2 = surface.ActualHeight * 1.2;
							table.ClearValue(FrameworkElement.HeightProperty);
							table.MaxWidth = double.PositiveInfinity;
							movable.SetInitialSize(Math.Min(val, dialog.XamlRoot.Size.Width - 32.0), Math.Min(val2, dialog.XamlRoot.Size.Height - 32.0));
						}
					}
				});
			};
			State();
			try
			{
				await DialogHost.ShowAsync(dialog, RootGrid);
			}
			finally
			{
				workflow.Cancel();
				operation?.Cancel();
				_regionDialogOpen = false;
				_regionWorkflowCancel = null;
				_bookmarkDialog = null;
			}
		}
		finally
		{
			preview?.Dispose();
			if (workflow != null)
			{
				((IDisposable)workflow).Dispose();
			}
		}
		void QueueOutputState()
		{
			if (outputStateQueued)
				return;

			outputStateQueued = DispatcherQueue.TryEnqueue(() =>
			{
				outputStateQueued = false;
				if (Current())
					UpdateOutputState();
			});
		}

		void UpdateOutputState()
		{
			bool available = !busy && Current();
			exportCsv.IsEnabled = available && rows.Any(row => row.HasRead);
			bool canGenerate = available && rows.Any(row => row.Included && row.CanGenerateName);
			dialog.IsPrimaryButtonEnabled = canGenerate;
			dialog.IsSecondaryButtonEnabled = canGenerate;
		}

		async Task ExportCsvAsync()
		{
			table.FinishEdit();
			if (!Current() || busy || !rows.Any(row => row.HasRead))
				return;

			busy = true;
			State();
			try
			{
				string? path = testCsvPath;
				if (path == null)
				{
					var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(
						Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(this)))
					{
						DefaultFileExtension = ".csv",
						SuggestedFileName = "drawing-index",
						FileTypeChoices = { { UiText.L("图纸集目录"), new List<string> { ".csv" } } }
					};
					path = (await picker.PickSaveFileAsync())?.Path;
				}
				if (path == null || !Current())
					return;

				var pages = rows.Select(row => new DrawingSetPageResult(row.Assignment, row.HasRead ? row.Current : null,
					row.SelectedTemplateChoice?.Reference == null ? "" : row.SelectedTemplateChoice.Name,
					row.Error.Length != 0 ? row.Error : (row.Assignment.Paper.Template == null ? "templateRequired" : "notRead"))).ToArray();
				AtomicFile.Write(path, DrawingSetDirectoryService.Csv(pages, System.IO.Path.GetFileName(session.FilePath) ?? session.DisplayName));
				status.Text = UiText.L("已导出目录；人工修订值仅用于本次结果。");
			}
			catch (Exception error)
			{
				status.Text = UiText.L("导出图纸集目录未完成：") + DrawingTemplateError(error);
			}
			finally
			{
				FinishOutput();
			}
		}

		void OpenNameOutput(bool pageLabels, string buttonName)
		{
			table.FinishEdit();
			if (busy || !Current())
				return;
			if (SignedDocumentEditingBlocked(document))
			{
				status.Text = TxtStatus.Text;
				return;
			}

			var selected = rows.Where(row => row.Included && row.CanGenerateName).OrderBy(row => row.Page).ToArray();
			if (selected.Length == 0 || Visuals(dialog).OfType<Button>().FirstOrDefault(button => button.Name == buttonName) is not Button anchor)
				return;

			var nameOutput = CreateDrawingDirectoryNameFlyout(pageLabels, columns, selected, SelectedPage()?.Page, CommitNamesAsync);
			nameOutput.ShowAt(anchor);

			async Task CommitNamesAsync(IReadOnlyList<(int Page, string Name)> names)
			{
				if (busy || !Current())
					return;

				busy = true;
				State();
				try
				{
					if (pageLabels)
					{
						var labels = names.ToDictionary(entry => entry.Page - 1, entry => entry.Name);
						var rules = new PageLabelRule[document.PageCount];
						int changed = 0;
						for (int index = 0; index < rules.Length; index++)
						{
							string current = ThumbnailLabel(document, index);
							string label = labels.GetValueOrDefault(index, current);
							if (label != current)
								changed++;
							rules[index] = new PageLabelRule { PageIndex = index, Prefix = label };
						}
						if (changed == 0)
						{
							status.Text = UiText.L("所选页面的标签已是这些名称。");
							return;
						}

						const string command = "生成页面标签";
						if (await ApplyPageLabelChangesAsync(document, session, rules, changed, version, actionName: UiText.L(command),
							preserveRegionWorkflow: workflow))
						{
							document = session.Doc;
							version = document.ContentVersion;
						}
						status.Text = TxtStatus.Text;
					}
					else
					{
						status.Text = await AppendDrawingDirectoryBookmarksAsync(document, session, names, Current);
						TxtStatus.Text = status.Text;
					}
				}
				catch (OperationCanceledException)
				{
					status.Text = UiText.L("原文档已改变，请重试。");
				}
				catch (Exception error)
				{
					status.Text = UiText.L(pageLabels ? "生成页面标签未完成：" : "生成书签未完成：") + DrawingTemplateError(error);
					Logger.Exception("Generate names from drawing directory", error);
				}
				finally
				{
					FinishOutput();
				}
			}
		}

		void FinishOutput()
		{
			busy = false;
			State();
			if (closing)
				dialog.Hide();
		}

		void AssignTemplates(IEnumerable<(DrawingSetDirectoryRow Row, DrawingDirectoryTemplateChoice Choice)> edits)
		{
			foreach (var (drawingSetDirectoryRow, drawingDirectoryTemplateChoice) in edits)
			{
				if (rows.Contains(drawingSetDirectoryRow) && drawingSetDirectoryRow.Assignment.Paper.Status != DrawingFolderRowStatus.Unreadable && !(drawingSetDirectoryRow.Assignment.Paper.Template == drawingDirectoryTemplateChoice.Reference))
				{
					drawingSetDirectoryRow.Assignment = drawingSetDirectoryRow.Assignment with
					{
						Paper = drawingSetDirectoryRow.Assignment.Paper with
						{
							Template = drawingDirectoryTemplateChoice.Reference,
							ManualTemplate = drawingDirectoryTemplateChoice.Reference,
							MatchRule = "manual"
						}
					};
					drawingSetDirectoryRow.SelectedTemplateChoice = drawingDirectoryTemplateChoice;
					drawingSetDirectoryRow.Definition = Definition(drawingDirectoryTemplateChoice.Reference);
					drawingSetDirectoryRow.HasRead = false;
					drawingSetDirectoryRow.Included = false;
					drawingSetDirectoryRow.Error = "";
					DrawingPageInfo original = (drawingSetDirectoryRow.Current = Empty(drawingSetDirectoryRow.Assignment));
					drawingSetDirectoryRow.Original = original;
				}
			}
			BuildColumns();
			State();
		}
		void UpdateTemplateChoices()
		{
			choices = schemePicker.SelectedItem is DrawingTemplateStore.Scheme scheme
				? new[] { noTemplate }.Concat(DrawingSchemeLayouts(scheme).Select(layout =>
					new DrawingDirectoryTemplateChoice(scheme.Name,
						new DrawingFolderTemplateReference(layout.Template!.Id, layout.Template.Revision), layout.Paper))).ToArray()
				: [noTemplate];
		}

		static bool CanPreview(DrawingSetDirectoryRow row) => row.Assignment.Paper.Status != DrawingFolderRowStatus.Unreadable;

		DrawingSetDirectoryRow? SelectedPage()
		{
			object? item = table.SelectedItem;
			if (table.CurrentCellSlot is { } slot && slot.Row >= 0 && slot.Row < table.Items.Count)
				item = table.Items[slot.Row];
			return item is DrawingSetDirectoryRow row && rows.Contains(row) && CanPreview(row) ? row : null;
		}

		void UpdatePreview()
		{
			DrawingSetDirectoryRow? row = Current() ? SelectedPage() : null;
			supplementPaper.IsEnabled = !busy && row != null && schemePicker.SelectedIndex >= 0;
			preview!.SetRotationEnabled(!busy);
			if (busy)
			{
				preview.CancelPending();
				return;
			}
			if (row == null)
			{
				preview.ShowSource(null);
				return;
			}
			int page = row.Page - 1;
			var paper = row.Assignment.Paper;
			preview.ShowSource(new DrawingPagePreview.Source((document, version, page), paper.Id,
				UiText.LF($"第 {row.Page} 页"), paper.ReadRotationQuarterTurns, async (token, edge) =>
				{
					using (await PdfiumGate.EnterAsync(token))
					{
						token.ThrowIfCancellationRequested();
						if (!Current())
							throw new OperationCanceledException(token);
						return document.RenderThumbnailInteractive(page, edge, () => token.IsCancellationRequested || !Current());
					}
				}));
		}

		void SaveOcrWorkers()
		{
			int requested = RequestedDrawingOcrWorkers(parallelOcr, ocrThreads);
			int previous = preferences.DrawingOcrWorkers;
			ocrThreads.IsEnabled = parallelOcr.IsEnabled && parallelOcr.IsChecked == true;
			if (previous == requested)
				return;
			preferences.DrawingOcrWorkers = requested;
			try { preferences.Save(preferencesPath); }
			catch (Exception error) when (error is IOException or UnauthorizedAccessException)
			{
				preferences.DrawingOcrWorkers = previous;
				Logger.Exception("Save drawing directory OCR worker preference", error);
				status.Text = UiText.L("无法保存图框识别并行设置。");
			}
		}

		DrawingFieldValue? TitleWithSpaces(DrawingSetDirectoryRow row) => row.HasRead
			? row.Original.Fields.FirstOrDefault(field => field.Key == "drawingTitle" && field.Value.Any(char.IsWhiteSpace) &&
				row.Values.TryGetValue(Id((field.Key, field.Name)), out var cell) && cell.Text == field.Value)
			: null;

		void StripTitleSpaces()
		{
			if (busy || !Current())
				return;
			table.FinishEdit();
			int changed = 0;
			table.PreserveViewport(() =>
			{
				editing = true;
				try
				{
					foreach (var row in rows)
					{
						if (TitleWithSpaces(row) is not { } field)
							continue;
						string cleaned = string.Concat(field.Value.Where(character => !char.IsWhiteSpace(character)));
						row.Original = row.Original with
						{
							Fields = row.Original.Fields.Select(value => value == field ? value with { Value = cleaned } : value).ToArray()
						};
						row.Values[Id((field.Key, field.Name))].Text = cleaned;
						changed++;
					}
				}
				finally { editing = false; }
				Revalidate();
				FitWidths(table.Columns.OfType<DrawingValueColumn>().Where(column => column.FieldKey == "drawingTitle"));
			});
			status.Text = UiText.LF($"已去掉 {changed} 份图纸图名中的空格。");
			State();
		}

		void RotatePages(IEnumerable<DrawingSetDirectoryRow> selection, int delta)
		{
			if (busy || !Current() || schemePicker.SelectedItem is not DrawingTemplateStore.Scheme scheme)
				return;
			table.FinishEdit();
			var targets = selection.Where(row => rows.Contains(row) && CanPreview(row)).ToArray();
			if (targets.Length == 0)
				return;
			var rotated = targets.Select(row => row.Assignment with
			{
				Paper = row.Assignment.Paper with
				{
					ReadRotationQuarterTurns = (row.Assignment.Paper.ReadRotationQuarterTurns + delta + 4) % 4,
					ManualTemplate = null
				}
			}).ToArray();
			try
			{
				ApplyMatches(targets, service.MatchScheme(rotated, scheme.Id));
				status.Text = rotated.Length == 1 ? UiText.L("已更新图纸方向，请重新读取图框信息。")
					: UiText.LF($"已更新 {rotated.Length} 份图纸方向，请重新读取图框信息。");
			}
			catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException)
			{
				status.Text = DrawingTemplateError(error);
			}
		}

		void ApplySupplement(DrawingSetDirectoryRow target, DrawingTemplateStore.SupplementResult result)
		{
			table.FinishEdit();
			var revisions = DrawingSchemeLayouts(result.Scheme).Select(layout => layout.Template!)
				.ToDictionary(template => template.Id, template => template.Revision);
			var updated = rows.Select(row => row.Assignment with
			{
				Paper = row.Assignment.Paper with
				{
					ManualTemplate = row != target && row.Assignment.Paper.ManualTemplate is { } old &&
						revisions.TryGetValue(old.Id, out int revision) ? old with { Revision = revision } : null
				}
			}).ToArray();
			try
			{
				var matched = service.MatchScheme(updated, result.Scheme.Id);
				schemes = UsableDrawingSchemes(DrawingTemplates.ReadCatalog());
				refreshingSchemes = true;
				try
				{
					schemePicker.ItemsSource = schemes;
					schemePicker.SelectedItem = schemes.FirstOrDefault(scheme => scheme.Id == result.Scheme.Id);
					UpdateTemplateChoices();
				}
				finally { refreshingSchemes = false; }
				ApplyMatches(rows.ToArray(), matched);
				status.Text = result.Layout.Template == null ? UiText.L("此图幅已存在，但尚无可用识别区域。")
					: result.Created ? UiText.L("已补充图幅并重新匹配，可读取图框信息。") : UiText.L("已匹配到方案中的现有图幅。");
			}
			catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException)
			{
				status.Text = DrawingTemplateError(error);
			}
		}

		void ApplyMatches(DrawingSetDirectoryRow[] targets, DrawingSetPageMatch[] assignments)
		{
			table.PreserveViewport(() =>
			{
				foreach (var (row, assignment) in targets.Zip(assignments))
				{
					DrawingInfoTemplate? definition = Definition(assignment.Paper.Template);
					if (!SameDirectoryRecognition(row.Definition, definition) ||
						row.Assignment.Paper.ReadRotationQuarterTurns != assignment.Paper.ReadRotationQuarterTurns)
					{
						row.HasRead = false;
						row.Included = false;
						row.Original = row.Current = Empty(assignment);
						row.Error = assignment.Paper.Error;
					}
					row.Assignment = assignment;
					row.Definition = definition;
					row.SelectedTemplateChoice = choices.FirstOrDefault(choice => choice.Reference == assignment.Paper.Template) ?? noTemplate;
					row.Paper = DisplayPaper(assignment.Paper);
				}
				BuildColumns();
			});
			State();
		}

		static string DisplayPaper(DrawingFolderRow row)
		{
			DrawingTemplatePaper paper = PaperFromListedRow(row);
			return row.PaperName + FormattableString.Invariant($" · {paper.VisibleWidthMm:0.#} × {paper.VisibleHeightMm:0.#}");
		}

		void BuildColumns()
		{
			(string Key, string Name)[] fields = rows.SelectMany((DrawingSetDirectoryRow row) => row.Definition?.Fields.Select((DrawingInfoField f) => (Key: f.Key, Name: f.Name)) ?? Array.Empty<(string, string)>()).Distinct().ToArray();
			columns = fields;
			EnsureValues();
			string text = string.Join("\u001f", fields.Select(((string Key, string Name) field) => Id(field)));
			if (text == signature && table.Columns.Count > 0)
			{
				Revalidate();
			}
			else
			{
				signature = text;
				table.PreserveViewport(() =>
				{
					table.Columns.Clear();
					table.Columns.Add(new DrawingValueColumn
					{
						Header = UiText.L("页码"),
						Width = new GridLength(44.0),
						IsReadOnly = true,
						IsRowHeader = true,
						Read = (object obj) => ((DrawingSetDirectoryRow)obj).Page.ToString()
					});
					table.Columns.Add(new DrawingValueColumn
					{
						Header = UiText.L("选择"),
						Width = new GridLength(48.0),
						IsReadOnly = true,
						UseSingleElement = true,
						TogglePath = nameof(DrawingSetDirectoryRow.Included),
						ToggleEnabledPath = nameof(DrawingSetDirectoryRow.CanGenerateName),
						ElementTag = "drawingInclude",
						Read = item => ((DrawingSetDirectoryRow)item).Included.ToString()
					});
					table.Columns.Add(new DrawingValueColumn
					{
						Header = UiText.L("图幅 / 纸张尺寸"),
						Width = new GridLength(110.0),
						IsReadOnly = true,
						DisplayPath = nameof(DrawingSetDirectoryRow.Paper),
						Read = (object obj) => ((DrawingSetDirectoryRow)obj).Paper
					});
					table.Columns.Add(new DrawingValueColumn
					{
						Header = UiText.L("图框样板"),
						Width = new GridLength(110.0),
						DisplayPath = "SelectedTemplateChoice.DisplayName",
						ElementTag = "drawingDirectoryTemplateChoice",
						FieldKey = "$template",
						Read = (object obj) => ((DrawingSetDirectoryRow)obj).SelectedTemplateChoice?.DisplayName ?? UiText.L("未匹配样板"),
						Choices = (object _) => choices,
						Choice = (object obj) => ((DrawingSetDirectoryRow)obj).SelectedTemplateChoice,
						ChoiceDisplayMemberPath = "DisplayName",
						CanEdit = (object obj) => ((DrawingSetDirectoryRow)obj).Assignment.Paper.Status != DrawingFolderRowStatus.Unreadable,
						HasValidationError = (object obj) => ((DrawingSetDirectoryRow)obj).Assignment.Paper.Template == null,
						ParseClipboardValue = (object _, string text2) =>
						{
							DrawingDirectoryTemplateChoice[] array3 = choices.Where((DrawingDirectoryTemplateChoice c) => c.Name == text2 || c.DisplayName == text2 || c.Reference?.Id == text2).ToArray();
							if (array3.Length != 1)
							{
								throw new FormatException(UiText.L("请选择已保存样板。"));
							}
							return array3[0];
						},
						Write = (object obj, object? value, IReadOnlyList<object> selected) =>
						{
							DrawingDirectoryTemplateChoice choice = value as DrawingDirectoryTemplateChoice;
							if ((object)choice != null)
							{
								table.PreserveViewport(() =>
								{
									AssignTemplates(from row in selected.OfType<DrawingSetDirectoryRow>()
										select (row: row, choice: choice));
								});
							}
						}
					});
					(string, string)[] array2 = fields;
					for (int num3 = 0; num3 < array2.Length; num3++)
					{
						(string Key, string Name) field = array2[num3];
						string id = Id(field);
						string header = ((fields.Count(((string Key, string Name) other) => other.Name == field.Name) > 1) ? (field.Name + " [" + field.Key + "]") : field.Name);
						double minimum = field.Key == "revision" ? 44 : 56;
						table.Columns.Add(new DrawingValueColumn
						{
							Header = header,
							FieldKey = field.Key,
							Width = new GridLength(minimum),
							MinWidth = minimum,
							DisplayPath = "Values[" + id + "].Text",
							ElementTag = "drawingResultField:" + id,
							Read = (object obj) => ((DrawingSetDirectoryRow)obj).Values[id].Text,
							CanEdit = (object obj) => ((DrawingSetDirectoryRow)obj).HasRead && ((DrawingSetDirectoryRow)obj).Original.Fields.Any((DrawingFieldValue f) => f.Key == field.Key && f.Name == field.Name),
							HasValidationError = (object obj) =>
							{
								bool flag2 = ((DrawingSetDirectoryRow)obj).Current.Fields.Any((DrawingFieldValue f) => f.Key == field.Key && f.Name == field.Name && f.NeedsReview) || (field.Key == (((DrawingSetDirectoryRow)obj).Definition?.RevisionHistory?.RevisionFieldKey ?? "revision") && (((DrawingSetDirectoryRow)obj).Current.RevisionHistory?.NeedsReview ?? false));
								if (!flag2)
								{
									string item2 = field.Key;
									bool flag3 = ((item2 == "drawingNumber" || item2 == "revision"));
									flag2 = flag3 && ((DrawingSetDirectoryRow)obj).Current.Warnings.Contains("duplicateNumberRevision");
								}
								return flag2;
							},
							Write = (object obj, object? value, IReadOnlyList<object> selected) =>
							{
								editing = true;
								try
								{
									foreach (DrawingSetDirectoryRow item4 in from row in selected.OfType<DrawingSetDirectoryRow>()
										where row.HasRead && row.Original.Fields.Any((DrawingFieldValue f) => f.Key == field.Key && f.Name == field.Name)
										select row)
									{
										item4.Values[id].Text = ((string)value) ?? "";
									}
								}
								finally
								{
									editing = false;
								}
								Revalidate();
								FitWidths(table.Columns.OfType<DrawingValueColumn>().Where(column => column.ElementTag == "drawingResultField:" + id));
							}
						});
					}
					table.Columns.Add(new DrawingValueColumn
					{
						Header = UiText.L("校验结果"),
						Width = new GridLength(1.0, GridUnitType.Star),
						MinWidth = 150.0,
						IsReadOnly = true,
						DisplayPath = "RevisionCheckText",
						Read = (object obj) => ((DrawingSetDirectoryRow)obj).RevisionCheckText,
						HasValidationError = (object obj) => (!((DrawingSetDirectoryRow)obj).HasRead) ? (((DrawingSetDirectoryRow)obj).Error.Length > 0 || ((DrawingSetDirectoryRow)obj).Assignment.Paper.Template == null) : ((DrawingSetDirectoryRow)obj).Current.NeedsReview,
						Display = (object obj) =>
						{
							DrawingSetDirectoryRow row = (DrawingSetDirectoryRow)obj;
							TextBlock textBlock = new TextBlock
							{
								FontSize = UiTypography.Caption,
								TextTrimming = TextTrimming.CharacterEllipsis,
								VerticalAlignment = VerticalAlignment.Center
							};
							textBlock.SetBinding(TextBlock.TextProperty, new Binding
							{
								Source = row,
								Path = new PropertyPath("RevisionCheckText")
							});
							Button button = new Button
							{
								Content = textBlock,
								Tag = row.RevisionTag,
								Background = new SolidColorBrush(Colors.Transparent),
								BorderThickness = new Thickness(0.0),
								Padding = new Thickness(6.0, 0.0, 6.0, 0.0),
								MinHeight = 28.0,
								HorizontalAlignment = HorizontalAlignment.Stretch,
								HorizontalContentAlignment = HorizontalAlignment.Left
							};
							button.Click += (object _, RoutedEventArgs _) =>
							{
								StackPanel stackPanel2 = new StackPanel
								{
									Spacing = 8.0,
									MaxWidth = 520.0
								};
								foreach (DrawingFieldValue item5 in row.Current.Fields.Where((DrawingFieldValue f) => f.NeedsReview))
								{
									stackPanel2.Children.Add(new TextBlock
									{
										Text = item5.Name + "\n" + item5.RawText + "\n" + string.Join(" · ", item5.Warnings.Select(DrawingWarning)),
										TextWrapping = TextWrapping.Wrap,
										IsTextSelectionEnabled = true
									});
								}
								stackPanel2.Children.Add(new TextBlock
								{
									Text = row.RevisionCheckText,
									TextWrapping = TextWrapping.Wrap,
									IsTextSelectionEnabled = true
								});
								Flyout flyout = new Flyout();
								flyout.Content = new ScrollViewer
								{
									Content = new Border
									{
										Child = stackPanel2,
										Padding = new Thickness(0.0, 0.0, 20.0, 0.0)
									},
									MaxHeight = 360.0,
									VerticalScrollBarVisibility = ScrollBarVisibility.Auto
								};
								flyout.ShowAt(button);
							};
							return button;
						}
					});
				});
				Revalidate();
			}
			FitWidths();
		}
		bool Current()
		{
			if (!closing && !workflow.IsCancellationRequested && !_shutdownRequested && session == _s && document == session.Doc && !document.IsDisposed)
			{
				return document.ContentVersion == version;
			}
			return false;
		}
		DrawingInfoTemplate? Definition(DrawingFolderTemplateReference? reference)
		{
			return reference != null && schemePicker.SelectedItem is DrawingTemplateStore.Scheme scheme
				? DrawingSchemeLayouts(scheme).Select(layout => layout.Template!)
					.FirstOrDefault(template => template.Id == reference.Id && template.Revision == reference.Revision)
				: null;
		}
		static DrawingPageInfo Empty(DrawingSetPageMatch assignment)
		{
			return new DrawingPageInfo(assignment.Page, assignment.Paper.VisibleWidthMm * 72.0 / 25.4, assignment.Paper.VisibleHeightMm * 72.0 / 25.4, assignment.Paper.PaperName, Located: false, Array.Empty<DrawingFieldValue>(), "", NeedsReview: false, Array.Empty<string>());
		}
		void EnsureValues()
		{
			editing = true;
			try
			{
				foreach (DrawingSetDirectoryRow item6 in rows)
				{
					(string, string)[] array2 = columns;
					for (int i = 0; i < array2.Length; i++)
					{
						(string Key, string Name) field = array2[i];
						string text = Id(field);
						if (!item6.Values.TryGetValue(text, out DrawingDirectoryCell value))
						{
							value = new DrawingDirectoryCell
							{
								Tag = "drawingResult:" + item6.Page + ":" + text
							};
							item6.Values[text] = value;
							value.Changed = () =>
							{
								if (!editing)
								{
									Revalidate();
								}
							};
						}
						value.Text = item6.Current.Fields.FirstOrDefault((DrawingFieldValue f) => f.Key == field.Key && f.Name == field.Name)?.Value ?? "";
					}
				}
			}
			finally
			{
				editing = false;
			}
		}
		static string ErrorText(string code)
		{
			return code switch
			{
				"pageGeometryUnavailable" => UiText.L("无法读取页面尺寸，请检查文件。"), 
				"drawingReadFailed" => UiText.L("此页图框读取失败，请检查选区或重新读取。"), 
				"templateRequired" => UiText.L("请先指定图框样板"), 
				"templateChanged" => UiText.L("样板已变化，请重新选择"), 
				_ => DrawingWarning(code), 
			};
		}
		void FitWidths(IEnumerable<DrawingValueColumn>? affected = null)
		{
			foreach (var column in affected ?? table.Columns.OfType<DrawingValueColumn>())
			{
				if (column.Width.IsStar)
					continue;

				double minimum = Math.Max(44, column.MinWidth ?? 0);
				IEnumerable<string> values = column.TogglePath == null
					? rows.Select(row => column.Read(row)).Distinct(StringComparer.Ordinal)
					: Array.Empty<string>();
				double width = DrawingColumnSizing.Fit(table, column.HeaderText, values, minimum, double.PositiveInfinity);
				if (column.FieldKey == "$template")
					width += 24;
				else if (column.DisplayPath != null)
					width += 8; // Allow for the TableView cell presenter and grid line in addition to text margins.
				if (column.Width.Value != width)
					column.Width = new GridLength(width);
			}
		}
		string Id((string Key, string Name) field)
		{
			if (fieldIds.TryGetValue(field, out string value))
			{
				return value;
			}
			value = field.Key;
			int count = fieldIds.Count;
			while (fieldIds.Values.Contains(value))
			{
				value = "_column" + count++;
			}
			return fieldIds[field] = value;
		}
		async Task Inspect()
		{
			if (busy || !Current())
			{
				return;
			}
			if (schemePicker.SelectedItem is not DrawingTemplateStore.Scheme scheme)
			{
				status.Text = DrawingSchemePrompt(schemes.Length);
				schemePicker.Focus(FocusState.Programmatic);
				return;
			}
			busy = true;
			operation = CancellationTokenSource.CreateLinkedTokenSource(workflow.Token);
			int run = ++generation;
			State();
			progress.Update(UiText.L("正在检查图幅并推荐样板…"));
			try
			{
				int[] selected = RegionBookmarkText.ParsePages(range.Text, document.PageCount);
				Progress<(int Done, int Total)> updates = new Progress<(int, int)>(((int Done, int Total) p) =>
				{
					if (busy && run == generation && Current())
					{
						progress.Update(UiText.LF($"匹配样板：{p.Done}/{p.Total} 页"), p.Done, p.Total);
					}
				});
				DrawingSetPageMatch[] array2 = await Task.Run(() => service.RecommendAsync(document, version, Current, selected, operation.Token, updates, scheme.Id));
				if (!Current())
				{
					throw new OperationCanceledException();
				}
				table.FinishEdit();
				rows.Clear();
				DrawingSetPageMatch[] array3 = array2;
				foreach (DrawingSetPageMatch assignment in array3)
				{
					DrawingSetDirectoryRow item2 = new DrawingSetDirectoryRow
					{
						Assignment = assignment,
						Original = Empty(assignment),
						Current = Empty(assignment),
						Definition = Definition(assignment.Paper.Template),
						Error = assignment.Paper.Error,
						Paper = DisplayPaper(assignment.Paper),
						SelectedTemplateChoice = (choices.FirstOrDefault((DrawingDirectoryTemplateChoice c) => c.Reference == assignment.Paper.Template) ?? choices[0])
					};
					item2.PropertyChanged += (_, args) =>
					{
						if (args.PropertyName == nameof(DrawingSetDirectoryRow.Included))
							QueueOutputState();
					};
					rows.Add(item2);
				}
				BuildColumns();
				table.SelectedItem = rows.FirstOrDefault(CanPreview);
				progress.Complete(UiText.L("样板推荐完成"));
				status.Text = rows.Any(row => row.Assignment.Paper.Template != null) ? ""
					: UiText.L("所选方案没有匹配的图幅。可检查表格中的图幅，或选择其他方案。");
			}
			catch (OperationCanceledException)
			{
				progress.Stop(UiText.L("识别已取消或文档已改变。"));
			}
			catch (Exception error2)
			{
				status.Text = UiText.L("图纸信息识别失败：") + DrawingTemplateError(error2);
				progress.Stop(status.Text);
			}
			finally
			{
				operation.Dispose();
				operation = null;
				busy = false;
				State();
				if (closing)
				{
					dialog.Hide();
				}
			}
		}
		async Task Read(IReadOnlySet<int>? pages = null)
		{
			if (busy || !Current())
			{
				return;
			}
			table.FinishEdit();
			var selectedRows = rows.Where(row => pages == null || pages.Contains(row.Page)).ToDictionary(row => row.Page);
			if (!selectedRows.Values.Any(row => row.Assignment.Paper.Template != null))
				return;
			busy = true;
			operation = CancellationTokenSource.CreateLinkedTokenSource(workflow.Token);
			int run = ++generation;
			State();
			progress.Update(UiText.L("正在读取图框信息…"));
			try
			{
				DrawingSetPageMatch[] selected = selectedRows.Values.Select(row => row.Assignment).ToArray();
				OcrStrategy mode = (OcrStrategy)strategy.SelectedIndex;
				int requestedWorkers = mode == OcrStrategy.NativeOnly ? DrawingFolderOcrConcurrency.SingleWorker :
					RequestedDrawingOcrWorkers(parallelOcr, ocrThreads);
				int usedWorkers = DrawingFolderOcrConcurrency.SingleWorker;
				Progress<(int Done, int Total)> updates = new Progress<(int, int)>(((int Done, int Total) p) =>
				{
					if (busy && run == generation && Current())
					{
						progress.Update(UiText.LF($"识别 {p.Done}/{p.Total} 页…"), p.Done, p.Total);
					}
				});
				DrawingSetPageResult[] array2 = await Task.Run(() =>
				{
					Func<int, OcrService>? workerFactory = null;
					if (requestedWorkers > DrawingFolderOcrConcurrency.SingleWorker)
					{
						try { workerFactory = AutomationOcrFactory.CreateWorkerFactory(AppContext.BaseDirectory, OcrModelDirectory); }
						catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
						{
							Logger.Exception("Initialize drawing directory OCR workers", ex);
						}
					}
					return service.ReadAsync(document, version, Current, selected, mode, operation.Token, updates,
						createWorkerOcr: workerFactory, requestedWorkers: requestedWorkers, reportWorkerCount: count => usedWorkers = count);
				});
				if (!Current())
				{
					throw new OperationCanceledException();
				}
				DrawingSetPageResult[] array3 = array2;
				foreach (DrawingSetPageResult value in array3)
				{
					DrawingSetDirectoryRow drawingSetDirectoryRow = selectedRows[value.Match.Page];
					bool couldGenerate = drawingSetDirectoryRow.CanGenerateName;
					drawingSetDirectoryRow.Error = value.Error;
					drawingSetDirectoryRow.Original = drawingSetDirectoryRow.Current = value.Information ?? Empty(drawingSetDirectoryRow.Assignment);
					drawingSetDirectoryRow.HasRead = value.Information != null;
					if (!couldGenerate || !drawingSetDirectoryRow.CanGenerateName)
						drawingSetDirectoryRow.Included = drawingSetDirectoryRow.CanGenerateName;
				}
				BuildColumns();
				progress.Complete(UiText.L("读取完成"));
				status.Text = UiText.LF($"已读取 {selectedRows.Values.Count(row => row.HasRead)}/{selectedRows.Count} 页；未匹配或读取失败的页面在目录中保留空值及提示。");
				if (requestedWorkers > DrawingFolderOcrConcurrency.SingleWorker)
					status.Text += " " + UiText.LF($"OCR 并行工作器 {usedWorkers}/{requestedWorkers}。");
			}
			catch (OperationCanceledException)
			{
				progress.Stop(UiText.L("识别已取消或文档已改变。"));
			}
			catch (Exception error2)
			{
				status.Text = UiText.L("图纸信息识别失败：") + DrawingTemplateError(error2);
				progress.Stop(status.Text);
			}
			finally
			{
				operation.Dispose();
				operation = null;
				busy = false;
				State();
				if (closing)
				{
					dialog.Hide();
				}
			}
		}
		void Revalidate()
		{
			foreach (DrawingSetDirectoryRow row in rows)
			{
				if (!row.HasRead || row.Definition == null)
				{
					DrawingSetDirectoryRow drawingSetDirectoryRow = row;
					string revisionCheckText;
					if (row.Error.Length > 0)
					{
						revisionCheckText = ErrorText(row.Error);
					}
					else
					{
						revisionCheckText = ((row.Assignment.Paper.Template == null) ? UiText.L("请先指定图框样板") : UiText.L("等待读取"));
					}
					drawingSetDirectoryRow.RevisionCheckText = revisionCheckText;
				}
				else
				{
					DrawingFieldValue[] array2 = row.Original.Fields.Select((DrawingFieldValue field) =>
					{
						string text = row.Values.GetValueOrDefault(Id((Key: field.Key, Name: field.Name)))?.Text ?? field.Value;
						if (text == field.Value)
						{
							return field;
						}
						DrawingInfoField drawingInfoField = row.Definition.Fields.Single((DrawingInfoField f) => f.Key == field.Key);
						List<string> list = new List<string>();
						if (drawingInfoField.Required && string.IsNullOrWhiteSpace(text))
						{
							list.Add("requiredEmpty");
						}
						if (drawingInfoField.Pattern.Length > 0 && !Regex.IsMatch(text, drawingInfoField.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50L)))
						{
							list.Add("patternMismatch");
						}
						if (text.Length > 1024)
						{
							list.Add("textTruncated");
						}
						return field with
						{
							Value = text,
							NeedsReview = (list.Count > 0),
							Warnings = ((list.Count > 0) ? list.ToArray() : new string[1] { "userCorrected" })
						};
					}).ToArray();
					DrawingRevisionCheck revisionHistory = row.Original.RevisionHistory;
					DrawingRevisionCheck drawingRevisionCheck = (((object)revisionHistory != null) ? DrawingRevisionHistory.Compare(revisionHistory, array2.FirstOrDefault((DrawingFieldValue f) => f.Key == (row.Definition.RevisionHistory?.RevisionFieldKey ?? "revision"))?.Value ?? "") : null);
					string[] array3 = row.Original.Warnings.Where((string code) => code != "duplicateNumberRevision").ToArray();
					row.Current = row.Original with
					{
						Fields = array2,
						RevisionHistory = drawingRevisionCheck,
						Warnings = array3,
						NeedsReview = (!row.Original.Located || array2.Any((DrawingFieldValue f) => f.NeedsReview) || ((object)drawingRevisionCheck != null && drawingRevisionCheck.NeedsReview) || array3.Contains("invalidBookmarkTitle"))
					};
				}
			}
			foreach (IGrouping<(string, string), DrawingSetDirectoryRow> item7 in from drawingSetDirectoryRow2 in rows
				where drawingSetDirectoryRow2.HasRead
				group drawingSetDirectoryRow2 by (drawingSetDirectoryRow2.Current.Fields.FirstOrDefault((DrawingFieldValue f) => f.Key == "drawingNumber")?.Value ?? "", drawingSetDirectoryRow2.Current.Fields.FirstOrDefault((DrawingFieldValue f) => f.Key == "revision")?.Value ?? "") into @group
				where @group.Count() > 1 && @group.Key.Item1.Length > 0
				select @group)
			{
				foreach (DrawingSetDirectoryRow item8 in item7)
				{
					item8.Current = item8.Current with
					{
						NeedsReview = true,
						Warnings = item8.Current.Warnings.Append("duplicateNumberRevision").ToArray()
					};
				}
			}
			foreach (DrawingSetDirectoryRow item9 in rows.Where((DrawingSetDirectoryRow drawingSetDirectoryRow2) => drawingSetDirectoryRow2.HasRead))
			{
				IEnumerable<string> enumerable = item9.Current.Warnings.Select(DrawingWarning).Concat(from f in item9.Current.Fields
					where f.NeedsReview
					select f.Name + ": " + ((f.Warnings.Count > 0) ? string.Join(" · ", f.Warnings.Select(DrawingWarning)) : UiText.L("字段识别需复核。")));
				DrawingRevisionCheck revisionHistory2 = item9.Current.RevisionHistory;
				if ((object)revisionHistory2 != null)
				{
					enumerable = enumerable.Concat(revisionHistory2.Warnings.Select(DrawingWarning));
				}
				item9.RevisionCheckText = string.Join(" · ", enumerable.Distinct());
			}
			table.RefreshValidationColors();
		}
		void ResetMatches(string message)
		{
			table.FinishEdit();
			rows.Clear();
			signature = "";
			table.Columns.Clear();
			progress.Panel.Visibility = Visibility.Collapsed;
			status.Text = message;
			State();
		}
		void State()
		{
			schemePicker.IsEnabled = !busy && schemes.Length > 0;
			Button button = match;
			TextBox textBox = range;
			bool flag2 = (strategy.IsEnabled = !busy);
			bool isEnabled = (textBox.IsEnabled = flag2);
			button.IsEnabled = isEnabled;
			read.IsEnabled = !busy && rows.Any((DrawingSetDirectoryRow row) => row.Assignment.Paper.Template != null);
			stop.IsEnabled = busy && operation != null;
			table.IsEnabled = !busy;
			parallelOcr.IsEnabled = !busy && strategy.SelectedIndex != (int)OcrStrategy.NativeOnly;
			ocrThreads.IsEnabled = parallelOcr.IsEnabled && parallelOcr.IsChecked == true;
			stripTitleSpaces.IsEnabled = !busy && rows.Any(row => TitleWithSpaces(row) != null);
			UpdatePreview();
			UpdateOutputState();
			summary.Text = rows.Count == 0 ? "" :
				UiText.LF($"已匹配 {rows.Count(row => row.Assignment.Paper.Template != null)}/{rows.Count} 页");
		}
	}

	private static (CheckBox Toggle, ComboBox Threads) CreateDrawingOcrControls(int requestedWorkers, string prefix)
	{
		var toggle = new CheckBox
		{
			Content = UiText.L("启用 OCR 多线程"),
			IsChecked = requestedWorkers > DrawingFolderOcrConcurrency.SingleWorker,
			MinWidth = 0,
			FontSize = UiTypography.Compact,
			Tag = prefix + "ParallelOcr"
		};
		var threads = new ComboBox
		{
			ItemsSource = new[] { DrawingFolderOcrConcurrency.DefaultWorkers, 4, DrawingFolderOcrConcurrency.MaximumWorkers },
			SelectedItem = Math.Max(DrawingFolderOcrConcurrency.DefaultWorkers, requestedWorkers),
			IsEnabled = toggle.IsChecked == true,
			MinWidth = 64,
			FontSize = UiTypography.Compact,
			Tag = prefix + "OcrThreads"
		};
		AutomationProperties.SetName(threads, UiText.L("线程数"));
		ToolTipService.SetToolTip(threads, UiText.L("实际并行数取决于处理器、可用内存和文件大小。"));
		return (toggle, threads);
	}

	private static int RequestedDrawingOcrWorkers(CheckBox toggle, ComboBox threads) =>
		toggle.IsChecked == true && threads.SelectedItem is int count ? count : DrawingFolderOcrConcurrency.SingleWorker;

	private static DrawingTemplatePaper PaperFromListedRow(DrawingFolderRow row)
	{
		bool sideways = (row.ReadRotationQuarterTurns & 1) != 0;
		return new DrawingTemplatePaper(row.PaperId, row.WidthMm, row.HeightMm,
			sideways ? row.VisibleHeightMm : row.VisibleWidthMm, sideways ? row.VisibleWidthMm : row.VisibleHeightMm,
			(row.Rotation + 90 * row.ReadRotationQuarterTurns) % 360, row.UserUnit);
	}

	private static bool SameDirectoryRecognition(DrawingInfoTemplate? left, DrawingInfoTemplate? right) => left == right ||
		(left != null && right != null && left.Id == right.Id && left.DefinitionPaper == right.DefinitionPaper &&
			left.RevisionHistory == right.RevisionHistory && left.Fields.SequenceEqual(right.Fields) &&
			left.SharedLayout?.RevisionRegion == right.SharedLayout?.RevisionRegion &&
			(ReferenceEquals(left.SharedLayout, right.SharedLayout) || left.SharedLayout is { } a && right.SharedLayout is { } b &&
				a.Orientation == b.Orientation && a.ToleranceMm == b.ToleranceMm && a.Regions.Count == b.Regions.Count &&
				a.Regions.All(region => b.Regions.GetValueOrDefault(region.Key) == region.Value)));

	private static IEnumerable<DrawingTemplateStore.Layout> DrawingSchemeLayouts(DrawingTemplateStore.Scheme scheme) =>
		scheme.Layouts.Where(layout => layout is { State: DrawingTemplateStore.LayoutState.Ready, Template: not null } &&
			(scheme.Shared || layout.Paper != null));

	private static DrawingTemplateStore.Scheme[] UsableDrawingSchemes(DrawingTemplateStore.Catalog catalog) =>
		catalog.Schemes.Where(scheme => DrawingSchemeLayouts(scheme).Any()).ToArray();

	private static ComboBox CreateDrawingSchemePicker(DrawingTemplateStore.Scheme[] schemes, string tag) => new()
	{
		Header = UiText.L("图框样板方案"),
		PlaceholderText = UiText.L("选择图框样板方案"),
		DisplayMemberPath = nameof(DrawingTemplateStore.Scheme.Name),
		ItemsSource = schemes,
		HorizontalAlignment = HorizontalAlignment.Stretch,
		Tag = tag
	};

	private static string DrawingSchemePrompt(int schemeCount) => schemeCount == 0
		? UiText.L("请先在“图框样板定义”中保存样板，再打开此功能。")
		: UiText.L("请先选择图框样板方案。");

	private static string DrawingTemplateDisplayName(DrawingInfoTemplate template)
	{
		return DrawingTemplateDisplayName(template.Name, template.DefinitionPaper);
	}

	private static string DrawingTemplateDisplayName(string name, DrawingTemplatePaper? paper)
	{
		return name + " · " + DrawingTemplatePaperLabel(paper, includeCustomDimensions: true);
	}

	private static string DrawingTemplatePaperLabel(DrawingTemplatePaper? paper, bool includeCustomDimensions = false)
	{
		if (paper == null || !double.IsFinite(paper.WidthMm) || !double.IsFinite(paper.HeightMm) || paper.WidthMm <= 0.0 || paper.HeightMm <= 0.0)
		{
			return UiText.L("未记录图幅");
		}
		return DrawingFolderPaperCatalog.Recognize(paper.WidthMm, paper.HeightMm).Paper?.Name ?? (UiText.L("自定义图幅") + (includeCustomDimensions ? FormattableString.Invariant($" {paper.WidthMm:0.#} × {paper.HeightMm:0.#} mm") : ""));
	}

	private async void DrawingRename_Click(object sender, RoutedEventArgs e)
	{
		await ShowDrawingRenameAsync();
	}

	private void SyncDrawingToolbarState()
	{
		if (!(MenuDrawingDirectory == null) && !(BtnDrawingDirectory == null))
		{
			PdfDocument doc = _doc;
			bool flag = doc != null && !doc.IsDisposed;
			MenuFlyoutItem menuDrawingDirectory = MenuDrawingDirectory;
			bool isEnabled = (BtnDrawingDirectory.IsEnabled = flag);
			menuDrawingDirectory.IsEnabled = isEnabled;
			ToolTipService.SetToolTip(BtnDrawingDirectory, flag ? UiText.L("导出图纸集目录…") : UiText.L("打开 PDF 后可导出图纸集目录"));
		}
	}
}
