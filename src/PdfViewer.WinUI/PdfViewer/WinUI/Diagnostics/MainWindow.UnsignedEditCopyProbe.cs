#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.Services.Signatures;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunUnsignedEditCopyProbeAsync(string directory)
	{
		var evidence = new List<object>();
		var log = System.IO.Path.Combine(directory, "unsigned-edit-copy.json");
		try
		{
			string language = UiText.CurrentLanguage;
			try
			{
				UiText.Initialize("zh-CN");
				string chinese = AboutProjectText();
				UiText.Initialize("en-US");
				string english = AboutProjectText();
				RegionCheck(chinese.Contains("作者：王凌宇Lucian") && chinese.Contains("© 2026 王凌宇。") &&
					english.Contains("Author: 王凌宇Lucian") && english.Contains("© 2026 Lingyu Wang."),
					"the actual bilingual About view updates the author and preserves copyright");
			}
			finally
			{
				UiText.Initialize(language);
			}

			foreach (var (name, signatures, restricted) in new[]
				{ ("single", 1, false), ("multi", 2, false), ("restricted", 1, true) })
			{
				string signed = System.IO.Path.Combine(directory, name + "-signed.pdf");
				string output = System.IO.Path.Combine(directory, name + "-unsigned.pdf");
				string original = Hash(signed);
				RegionCheck(await OpenPdfAsync(signed) && _doc.HasSignatures && _doc.SignatureCount == signatures,
					"open " + name + " source in a real tab");
				VerifyResult[] before = await CheckSignatures();
				RegionCheck(before.Length == signatures && (restricted || before.All(result => result.Cryptographic == "valid")),
					"verify the expected signed revisions with fixture certificates: " + JsonSerializer.Serialize(before));

				if (name == "single")
				{
					var cancelled = await OpenOffer();
					string cancelledPath = System.IO.Path.Combine(directory, "cancelled-copy.pdf");
					Target(cancelled).Text = cancelledPath;
					await ClickDocumentProbeDialogAsync(() => cancelled, "CloseButton");
					await RegionWaitAsync(() => !_unsignedEditCopyPending, "close the original's editing prompt");
					RegionCheck(!File.Exists(cancelledPath) && _doc.HasSignatures && Hash(signed) == original,
						"cancel leaves the original and destination untouched");
				}

				var dialog = await OpenOffer();
				var password = TypographyVisuals(dialog).OfType<PasswordBox>().SingleOrDefault();
				RegionCheck((password != null) == restricted, "show permission password only for restricted source");
				if (name == "single")
				{
					Target(dialog).Text = signed;
					await ClickDocumentProbeDialogAsync(() => dialog, "PrimaryButton");
					await RegionWaitAsync(() => Status(dialog).Text == UiText.L("请选择一个尚不存在的 PDF 文件名。"),
						"reject the original path as the destination");
					RegionCheck(Hash(signed) == original, "original hash stays unchanged");
					string existing = System.IO.Path.Combine(directory, "existing.pdf");
					byte[] sentinel = [2, 9, 7];
					File.WriteAllBytes(existing, sentinel);
					Target(dialog).Text = existing;
					await ClickDocumentProbeDialogAsync(() => dialog, "PrimaryButton");
					RegionCheck(File.ReadAllBytes(existing).SequenceEqual(sentinel), "same-name output does not overwrite a file");
				}
				if (password != null)
				{
					Target(dialog).Text = output;
					password.Password = "incorrect-fixture-password";
					await ClickDocumentProbeDialogAsync(() => dialog, "PrimaryButton");
					await RegionWaitAsync(() => Status(dialog).Text == UiText.L("PDF 权限密码缺失或不正确。"),
						"reject an incorrect owner password");
					RegionCheck(!File.Exists(output) && Hash(signed) == original, "failed authorization writes nothing");
					password.Password = "fixture-only-owner";
				}

				var copyStatus = Status(dialog);
				Target(dialog).Text = output;
				await ClickDocumentProbeDialogAsync(() => dialog, "PrimaryButton");
				await RegionWaitAsync(() => !_unsignedEditCopyPending && _doc?.FilePath == output,
					"save and activate the output tab (" + name + "; " + copyStatus.Text + ")");
				RegionCheck(!_doc.HasSignatures && _doc.PageCount == 2 && Hash(signed) == original,
					"auto-open the unsigned copy and retain all original bytes");
				using (await PdfiumGate.EnterAsync())
				{
					var remaining = _doc.ReadSignatureInventory();
					RegionCheck(remaining.Signatures.Count == 0, "no certificate signature remains in the new tab");
				}
				File.Copy(output, System.IO.Path.Combine(directory, name + "-unsigned-before-edit.pdf"));
				SetAnnotTool("rect");
				RegionCheck(AnnotPointerPressed((220, 227)), "start an annotation in the new copy");
				AnnotPointerReleased((220, 227));
				AnnotPointerMoved((300, 271));
				AnnotPointerPressed((300, 271));
				AnnotPointerReleased((300, 271));
				RegionCheck(_s.HasUnsavedAnnotations, "the unsigned document accepts editing");
				await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "read the output bookmarks before saving");
				RegionCheck(await SaveCurrentPdfAsync() && Hash(signed) == original,
					"save the edit in the new PDF through the normal save command");
				RegionCheck(await OpenPdfAsync(signed), "return to the original tab");
				VerifyResult[] after = await CheckSignatures();
				RegionCheck(before.SequenceEqual(after) && Hash(signed) == original, "the original signature results stay identical");
				evidence.Add(new { Name = name, OriginalSha256 = original, VerifiedSignatures = before,
					RequiresPassword = restricted, Cancelled = name == "single", EditedAndSaved = true, Output = output });
			}
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, AboutBilingual = true, Cases = evidence }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString(), Cases = evidence }));
			Environment.Exit(1);
		}

		string AboutProjectText() => AboutProjectTextBlock((Pivot)BuildAboutContent()).Text;
		static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
		static TextBox Target(ContentDialog dialog) => TypographyVisuals(dialog).OfType<TextBox>()
			.Single(box => box.Name == "UnsignedEditCopyPath");
		static TextBlock Status(ContentDialog dialog) => TypographyVisuals(dialog).OfType<TextBlock>()
			.Single(text => text.Name == "UnsignedEditCopyStatus");

		async Task<ContentDialog> OpenOffer()
		{
			SetAnnotTool("rect");
			RegionCheck(_annotTool == null, "the signed original remains protected at the annotation tool entry point");
			// Kept for the legacy Debug fixture only. User edit commands no longer open a copy prompt.
			OfferUnsignedEditCopy(_doc);
			ContentDialog? dialog = null;
			await RegionWaitAsync(() =>
			{
				dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
					.SelectMany(popup => TypographyVisuals(popup.Child)).OfType<ContentDialog>()
					.FirstOrDefault(item => item.Name == "UnsignedEditCopyDialog");
				return dialog?.IsLoaded == true;
			}, "show the edit-copy prompt after invoking an edit command");
			return dialog!;
		}

		async Task<VerifyResult[]> CheckSignatures()
		{
			PdfSignatureInventory inventory;
			byte[] bytes;
			using (await PdfiumGate.EnterAsync())
			{
				inventory = _doc.ReadSignatureInventory();
				bytes = _doc.GetOriginalBytes();
			}
			var report = await PdfSignatureVerifier.VerifyAsync(bytes, inventory);
			return report.Signatures.Select(result => new VerifyResult(result.ByteRange.Status, result.Cryptographic.Status,
				result.SignedRevisionLength, result.CertificateTrust.Status)).ToArray();
		}
	}

	private sealed record VerifyResult(string ByteRange, string Cryptographic, long RevisionLength, string Trust);
}
#endif
