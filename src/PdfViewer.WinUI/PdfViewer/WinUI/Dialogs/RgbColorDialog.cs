using System;
using System.CodeDom.Compiler;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using PdfViewer.Localization;
using WinRT;
using WinRT.LYPDF_WinUIVtableClasses;

namespace PdfViewer.WinUI.Dialogs;

[WinRTRuntimeClassName("Microsoft.UI.Xaml.IUIElementOverrides")]
[WinRTExposedType(typeof(PdfViewer_WinUI_Dialogs_GeneralSettingsDialogWinRTTypeDetails))]
public sealed partial class RgbColorDialog : ContentDialog
{
	public uint Selected => Editor.Value;

	internal string RText => Editor.ChannelText(0);

	internal string GText => Editor.ChannelText(1);

	internal string BText => Editor.ChannelText(2);

	internal string HexText => Editor.HexText;

	internal double RSliderValue => Editor.SliderValue(0);

	internal ColorEditor TestEditor => Editor;

	public RgbColorDialog(uint initial)
	{
		InitializeComponent();
		MovableDialog.Enable(this, UiText.L("选择颜色"));
		Editor.SetValue(initial);
		PrimaryButtonClick += (ContentDialog _, ContentDialogButtonClickEventArgs e) =>
		{
			if (!Editor.TryCommit())
			{
				e.Cancel = true;
			}
			else
			{
				Editor.Remember();
			}
		};
	}

	internal void CommitTextInputs()
	{
		Editor.TryCommit();
	}

	internal void SetRSlider(double v)
	{
		Editor.SetSlider(0, v);
	}

	internal void SetTextInputs(string r, string g, string b)
	{
		Editor.SetTextInputs(r, g, b);
	}
}
