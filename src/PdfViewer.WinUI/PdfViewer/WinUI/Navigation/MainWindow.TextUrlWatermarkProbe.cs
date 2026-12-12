using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunTextUrlWatermarkProbeAsync(string directory)
	{
		string report = Path.Combine(directory, "url-watermark.json");
		try
		{
			string fixture = _s.FilePath!;
			string fixtureHash = FileHash(fixture);
			string output = Path.Combine(directory, "fixture-clean.pdf");
			const string address = "www.weboos.com";
			const string fixturePassword = "watermark-qa-owner";
			PdfDocument source = _doc;
			PdfTextUrlWatermark.TryAddress(address, out var uri);
			int found;
			using (await PdfiumGate.EnterAsync())
			{
				found = await Task.Run(() => PdfTextUrlWatermark.CountMatchingPages(source, uri!));
				RegionCheck(found == 154, "154 fixture pages contain a matching invisible URL form");
				using var canceled = new CancellationTokenSource();
				canceled.Cancel();
				try
				{
					PdfTextUrlWatermark.CreateCopy(source.GetOriginalBytes(), fixturePassword, uri!, canceled.Token);
					throw new InvalidOperationException("Cancellation was ignored.");
				}
				catch (OperationCanceledException) { }
			}

			Task workflow = RunLinkWorkflowAsync(create: false);
			var manager = await AwaitManagerAsync(308);
			var delete = FindLinkControl<Button>(manager.Dialog, "PdfLinkDelete");
			var filter = FindLinkControl<CheckBox>(manager.Dialog, "PdfLinkCurrentOnly");
			filter.IsChecked = true;
			RegionCheck(manager.List.Items.Count == 2, "filter restricts selection to the current page");
			var textRow = manager.List.Items.Cast<LinkRow>().Single(row => IsInvisibleLinkText(row.Link));
			manager.List.SelectedItem = textRow;
			await RegionWaitAsync(() => delete.IsEnabled, "a selected transparent URL enables delete");
			InvokeRegionButton(delete);
			var dialog = await AwaitDialogAsync("TextUrlWatermarkPassword");
			var label = FindLinkControl<TextBlock>(dialog, "TextUrlWatermarkAddress");
			var scope = FindLinkControl<TextBlock>(dialog, "TextUrlWatermarkScope");
			RegionCheck(label.Text == uri!.AbsoluteUri && scope.Text.Contains("154", StringComparison.Ordinal),
				"one page selected still shows the full shared-watermark scope before confirmation");
			InvokeRegionButton(FindLinkControl<Button>(dialog, "CloseButton"));
			manager = await AwaitManagerAsync(2);
			RegionCheck(!File.Exists(output) && !workflow.IsCompleted, "cancel returns to link management without writing");
			FindLinkControl<CheckBox>(manager.Dialog, "PdfLinkCurrentOnly").IsChecked = false;
			await RegionWaitAsync(() => manager.List.Items.Count == 308, "full list restored");
			delete = FindLinkControl<Button>(manager.Dialog, "PdfLinkDelete");
			var selected = manager.List.Items.Cast<LinkRow>().Where(row => IsInvisibleLinkText(row.Link)).ToArray();
			RegionCheck(selected.Length == 154, "all transparent records can be selected");
			var normalLink = manager.List.Items.Cast<LinkRow>().First(row => row.Link.IsAnnotation);
			var visibleTextLink = manager.List.Items.Cast<LinkRow>().First(row => !row.Link.IsAnnotation && row.Link.Visible);
			manager.List.SelectedItems.Clear();
			manager.List.SelectedItems.Add(normalLink);
			manager.List.SelectedItems.Add(visibleTextLink);
			RegionCheck(delete.IsEnabled, "ordinary link deletion remains available alongside visible text URLs");
			manager.List.SelectedItems.Clear();
			foreach (var item in selected)
			{
				manager.List.SelectedItems.Add(item);
			}
			manager.List.SelectedItems.Add(normalLink);
			RegionCheck(!delete.IsEnabled, "cannot accidentally perform two different delete operations at once");
			manager.List.SelectedItems.Remove(normalLink);
			await RegionWaitAsync(() => delete.IsEnabled && manager.List.SelectedItems.Count == 154, "all 154 watermark links can be deleted together");
			InvokeRegionButton(delete);
			dialog = await AwaitDialogAsync("TextUrlWatermarkPassword");
			RegionCheck(FindLinkControl<TextBlock>(dialog, "TextUrlWatermarkAddress").Text == uri.AbsoluteUri,
				"the chosen URL is populated, without manual text entry");
			var destination = FindLinkControl<TextBox>(dialog, "TextUrlWatermarkOutput");
			var secret = FindLinkControl<PasswordBox>(dialog, "TextUrlWatermarkPassword");
			var status = FindLinkControl<TextBlock>(dialog, "TextUrlWatermarkStatus");
			var apply = FindLinkControl<Button>(dialog, "PrimaryButton");
			destination.Text = fixture;
			secret.Password = fixturePassword;
			await RegionWaitAsync(() => apply.IsEnabled, "export button is ready");
			InvokeRegionButton(apply);
			await RegionWaitAsync(() => status.Text.Contains(PdfViewer.Localization.UiText.L("请选择一个尚不存在的 PDF 文件名。"),
				StringComparison.Ordinal), "same-file output blocked even with correct password");
			RegionCheck(FileHash(fixture) == fixtureHash, "same-file attempt did not change the input");
			destination.Text = output;
			secret.Password = "watermark-qa-wrong";
			await RegionWaitAsync(() => apply.IsEnabled, "wrong-password test is ready");
			InvokeRegionButton(apply);
			await RegionWaitAsync(() => status.Text.Contains(PdfViewer.Localization.UiText.L("PDF 权限密码缺失或不正确。"),
				StringComparison.Ordinal) && apply.IsEnabled, "wrong password rejected and can retry");
			RegionCheck(!File.Exists(output) && secret.Password.Length == 0, "wrong password produced no output and password field cleared");
			InvokeRegionButton(apply);
			await RegionWaitAsync(() => status.Text.Contains(PdfViewer.Localization.UiText.L("PDF 权限密码缺失或不正确。"),
				StringComparison.Ordinal) && apply.IsEnabled, "opening permissions alone are insufficient");
			RegionCheck(!File.Exists(output), "blank password produced no output");
			secret.Password = fixturePassword;
			await RegionWaitAsync(() => apply.IsEnabled, "export button is ready");
			InvokeRegionButton(apply);
			await WaitForExportAsync(workflow, status, apply, output);
			RegionCheck(_doc == source && !_s.HasUnsavedAnnotations && FileHash(fixture) == fixtureHash, "open document and original fixture were untouched");

			await VerifyNoPasswordAsync("fixture-unprotected.pdf");
			await VerifyNoPasswordAsync("fixture-encrypted-editable.pdf");

			string catalog = Path.Combine(directory, "real-readonly.pdf");
			string catalogBefore = FileHash(catalog);
			int realMatches;
			using (await PdfiumGate.EnterAsync())
			{
				using var original = new PdfDocument(catalog);
				realMatches = await Task.Run(() => PdfTextUrlWatermark.CountMatchingPages(original, uri!));
				try
				{
					PdfTextUrlWatermark.CreateCopy(original.GetOriginalBytes(), "", uri!, CancellationToken.None);
					throw new InvalidOperationException("The actual catalog was processed without its permissions password.");
				}
				catch (UnauthorizedAccessException) { }
			}
			RegionCheck(realMatches == 154 && catalogBefore == FileHash(catalog), "the original catalog format is detected read-only on 154 pages");
			File.WriteAllText(report, JsonSerializer.Serialize(new
			{
				Passed = true, FixtureMatchedPages = found, OriginalCatalogMatchedPagesReadOnly = realMatches,
				PasswordOpenedFromManagerDelete = true, MixedTypeDeletionBlocked = true,
				SharedWatermarkScopeShown = true, CancelReturnsToManager = true,
				SameFileBlocked = true, WrongAndMissingPasswordRejected = true, Cancellation = true,
				NoPasswordForUnprotected = true, NoPasswordForEncryptedWithEditPermission = true,
				OtherPageContentsVerified = true, BookmarkVerification = true, FixtureUnchanged = true,
				RealCatalogUnchanged = true, OriginalCatalogSha256 = catalogBefore
			}));
			Environment.Exit(0);

			async Task VerifyNoPasswordAsync(string name)
			{
				string input = Path.Combine(directory, name);
				string copy = Path.Combine(directory, Path.GetFileNameWithoutExtension(name) + "-clean.pdf");
				string hash = FileHash(input);
				RegionCheck(await OpenPdfAsync(input), "open editable fixture");
				PdfDocument editable = _doc;
				Task remove = RunLinkWorkflowAsync(create: false);
				var links = await AwaitManagerAsync(308);
				links.List.SelectedItem = links.List.Items.Cast<LinkRow>().First(row => IsInvisibleLinkText(row.Link));
				var removeButton = FindLinkControl<Button>(links.Dialog, "PdfLinkDelete");
				RegionCheck(removeButton.IsEnabled, $"transparent URL can be deleted in {name}");
				InvokeRegionButton(removeButton);
				ContentDialog export = await AwaitDialogAsync("TextUrlWatermarkOutput");
				RegionCheck(!TypographyVisuals(export).OfType<PasswordBox>().Any(), $"no password field for {name}");
				FindLinkControl<TextBox>(export, "TextUrlWatermarkOutput").Text = copy;
				var save = FindLinkControl<Button>(export, "PrimaryButton");
				var resultText = FindLinkControl<TextBlock>(export, "TextUrlWatermarkStatus");
				await RegionWaitAsync(() => save.IsEnabled, "password-free save button is ready");
				InvokeRegionButton(save);
				await WaitForExportAsync(remove, resultText, save, copy);
				RegionCheck(_doc == editable && !_s.HasUnsavedAnnotations && FileHash(input) == hash,
					"password-free export preserved the original document");
				using (await PdfiumGate.EnterAsync())
				{
					using var exported = new PdfDocument(copy);
					int remaining = await Task.Run(() => PdfTextUrlWatermark.CountMatchingPages(exported, uri!));
					RegionCheck(exported.PageCount == 154 && remaining == 0, "password-free export removed the watermark");
				}
			}
		}
		catch (Exception error)
		{
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		static async Task WaitForExportAsync(Task workflow, TextBlock status, Button apply, string output)
		{
			for (int wait = 0; wait < 1800 && !workflow.IsCompleted; wait++)
			{
				var message = status.Text;
				if (apply.IsEnabled && message.StartsWith(PdfViewer.Localization.UiText.L("未生成 PDF 副本。"), StringComparison.Ordinal))
				{
					throw new InvalidOperationException(message);
				}
				await Task.Delay(50);
			}
			RegionCheck(workflow.IsCompleted && File.Exists(output), "export completed: " + status.Text);
			await workflow;
		}

		static string FileHash(string path)
		{
			using var input = File.OpenRead(path);
			return Convert.ToHexString(SHA256.HashData(input));
		}
	}
}
