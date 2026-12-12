using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.Windows.Storage.Pickers;
using PdfViewer.Localization;
using WinRT.Interop;

namespace PdfViewer.WinUI.Dialogs;

internal static class FilePickers
{
	private static WindowId WinId(Window w)
	{
		return Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(w));
	}

	public static Task<string?> PickPdfAsync(Window owner, string? initialDir, string commitText = "选择")
	{
		return Task.FromResult(Win32FileDialog.OpenFile(WindowNative.GetWindowHandle(owner), initialDir, UiText.L("PDF 文件"), "*.pdf", UiText.L(commitText) + " " + UiText.L("对比文档")));
	}

	public static Task<string?> PickSavePdfAsync(Window owner, string? initialDir, string suggestedName, string commitText = "保存") =>
		PickSaveAsync(owner, initialDir, suggestedName, commitText, UiText.L("PDF 文件"), ".pdf");

	public static async Task<string?> PickSaveAsync(Window owner, string? initialDir, string suggestedName, string commitText, string type, string extension)
	{
		FileSavePicker fileSavePicker = new FileSavePicker(WinId(owner))
		{
			SuggestedFileName = suggestedName,
			DefaultFileExtension = extension,
			CommitButtonText = UiText.L(commitText)
		};
		fileSavePicker.FileTypeChoices.Add(type, new List<string> { extension });
		if (IsUsableDir(initialDir))
		{
			fileSavePicker.SuggestedFolder = initialDir;
		}
		return (await fileSavePicker.PickSaveFileAsync())?.Path;
	}

	public static bool IsUsableDir(string? dir)
	{
		if (string.IsNullOrWhiteSpace(dir))
		{
			return false;
		}
		try
		{
			return Directory.Exists(dir);
		}
		catch
		{
			return false;
		}
	}

	public static string? DirOf(string? file)
	{
		if (string.IsNullOrWhiteSpace(file))
		{
			return null;
		}
		try
		{
			string directoryName = Path.GetDirectoryName(file);
			return IsUsableDir(directoryName) ? directoryName : null;
		}
		catch
		{
			return null;
		}
	}

	public static string? FirstUsableDir(params string?[] candidates)
	{
		foreach (string text in candidates)
		{
			if (IsUsableDir(text))
			{
				return text;
			}
		}
		return null;
	}
}
