// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task ProbeReviewLayerRoundtripAsync(DrawingReview w, Action<bool,string> check,
		Func<DrawingReview,Task> frame, Func<FrameworkElement,string,Task> capture)
	{
		var original = w.Last!;
		var sheet = w.A.Current!;
		var key = original.First.Key;
		await RegionWaitAsync(() => w.A.LayerPage == w.A.Index && w.A.Checks.Count != 0, "review layer list ready");
		var name = Environment.GetEnvironmentVariable("LYPDF_WORKFLOW_LAYER");
		int? layer = string.IsNullOrEmpty(name) ? null : sheet.Layers.Single(l => l.Name == name &&
			w.A.Checks.ContainsKey(l.Index) && l.Visible && !l.Locked && !l.ViewReadOnly).Index;
		if (layer == null)
		using (await PdfiumGate.EnterAsync())
		{
			await Task.Run(() =>
			{
				int probes = 0;
				for (int i=0; i<12 && layer == null && probes<60; ++i)
				{
					int x = key.Width / 2 + (i-6)*key.Width/40;
					for (int y=key.Height/4; y<key.Height*3/4; ++y)
					{
						if (original.First.Pixels[(y*key.Width+x)*4] > 145) continue;
						if (++probes > 60) break;
						var point = new PdfPoint((x+.5-key.Left)/key.Density,(y+.5-key.Top)/key.Density);
						var hit = LayerObjectPicker.Pick(sheet.Document, key.Page, point, .2, sheet.Layers);
						if (hit is { Locked:false, Layer.ViewReadOnly:false, Layer.Visible:true })
						{
							layer = hit.Layer.Index;
							break;
						}
					}
				}
			});
		}
		check(layer.HasValue && w.A.Checks.ContainsKey(layer.Value), "visible object has a page layer");
		var toggle = w.A.Checks[layer!.Value];
		void Change() => ((IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
		Change();
		await frame(w);
		check(!w.Last!.First.Pixels.SequenceEqual(original.First.Pixels) &&
			w.Last.Second.Pixels.SequenceEqual(original.Second.Pixels) &&
			!w.Last.Blend!.SequenceEqual(original.Blend!), "only the chosen sheet changes the overlay");
		await capture(RootGrid,"workflow-layer-hidden");
		Change();
		await frame(w);
		check(w.Last.Blend!.SequenceEqual(original.Blend!) &&
			w.Last.Second.Pixels.SequenceEqual(original.Second.Pixels), "restored layers match before further edits");
	}

	private async Task ProbeReviewMigrationAsync(string origin, string destination, string directory, Action<bool,string> check)
	{
		static string Hash(string path)
		{
			using var file = File.OpenRead(path);
			return Convert.ToHexString(SHA256.HashData(file));
		}
		string digest = Hash(origin);
		var source = _book.Sessions.Single(s => s.FilePath == origin);
		await ActivateSessionAsync(_book.Sessions.Single(s => s.FilePath == destination));
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0 && _doc?.PageCount >= 3, "ready for migration");
		int target = 2;
		var sourceLabels = source.AnnotsByPage[0].Where(a => a.Draft?.Kind == DraftKind.Level).ToArray();
		var existing = _s.AnnotsByPage[target].Select(a => a.Id).ToHashSet();
		AnnotSpec[] Added() => _s.AnnotsByPage[target].Where(a => !existing.Contains(a.Id)).ToArray();
		int depth = _undo.UndoCount;
		var open = ShowMigrationAsync();
		await RegionWaitAsync(() => _migrationDialog?.IsLoaded == true, "migration dialog opened");
		var dlg = _migrationDialog!;
		T Field<T>(string tag) where T:FrameworkElement =>
			TypographyVisuals(dlg).OfType<T>().Single(c => Equals(c.Tag, tag));
		var from = Field<ComboBox>("migrationSource");
		from.SelectedItem = from.Items.OfType<ComboBoxItem>().Single(i => i.Tag == source);
		Field<ComboBox>("migrationMode").SelectedIndex = 2;
		Field<TextBox>("migrationCustom").Text = "1=3";
		var kinds = Field<ComboBox>("migrationKind");
		kinds.SelectedItem = kinds.Items.OfType<ComboBoxItem>().Single(i => Equals(i.Tag, "draft:Level"));
		await Task.Delay(100);
		await ClickDocumentProbeDialogAsync(() => dlg, "SecondaryButton");
		await RegionWaitAsync(() => dlg.IsPrimaryButtonEnabled, "custom migration prepared");
		check(Added().Length == 0 && _undo.UndoCount == depth, "preview keeps destination pristine");
		await CaptureDialogAsync(dlg,Path.Combine(directory,"workflow-migration.png"));
		await ClickDocumentProbeDialogAsync(() => dlg, "PrimaryButton");
		await open.WaitAsync(TimeSpan.FromSeconds(30));
		var copied = Added();
		var groups = copied.GroupBy(a => a.GroupId).ToArray();
		bool verifyStacking = Environment.GetEnvironmentVariable("LYPDF_WORKFLOW_EXPECT_STACKING") == "1";
		check(_undo.UndoCount == depth + 1 && groups.Length == (verifyStacking ? 4 : 3) && copied.Length == sourceLabels.Length &&
			copied.All(a => a.Draft?.Kind == DraftKind.Level && !string.IsNullOrEmpty(a.GroupId) &&
			!sourceLabels.Any(s => s.Id == a.Id || s.GroupId == a.GroupId)), "level groups migrated with independent identities");
		await _undo.UndoAsync();
		check(Added().Length == 0 && existing.SetEquals(_s.AnnotsByPage[target].Select(a => a.Id)), "undo whole migration");
		await _undo.RedoAsync();
		check(Added().Select(a => a.Id).ToHashSet().SetEquals(copied.Select(a => a.Id)), "redo without duplicates");
		check(await SaveCurrentPdfAsync() && await OpenPdfAsync(destination, forceReload:true), "save and reopen receiving document");
		var ids = copied.Select(a => a.Id).ToHashSet();
		check(ids.SetEquals(Added().Select(a => a.Id)) && !_s.AnnotsByPage.Where(p => p.Key != target)
			.SelectMany(p => p.Value).Any(a => ids.Contains(a.Id)), "new members only on mapped sheet");
		string saved = Hash(destination);
		var snapshot = await InspectFlattenAsync(destination, _s);
		var plans = groups.Select(g => (Group: g, Plan: FlattenSelection.ByMembers(snapshot.Items,
			target, null, new HashSet<string> { g.First().Id }))).ToArray();
		int protectedCount = plans.Count(p => p.Plan.Decisions.Single().Reason == FlattenProtection.Stacking);
		if (verifyStacking)
			check(protectedCount == 3 && plans.Single(p => p.Plan.Selected.Length == 1)
				.Group.Single(a => a.Type == "text").Pts[0].Y < groups.SelectMany(g => g)
					.Where(a => a.Type == "text").Average(a => a.Pts[0].Y),
				"three overlapping symbols protected and clear control eligible");
		var chosen = plans.First(p => p.Plan.Selected.Length == 1);
		var selection = chosen.Plan;
		var group = selection.Selected.Single();
		check(group.Members.ToHashSet().SetEquals(chosen.Group.Select(a => a.Id)), "member resolves to only its migrated group");
		string output = Path.Combine(directory, "workflow-flattened.pdf");
		await PrepareFlattenAsync(snapshot, selection, output, null, default);
		var after = await InspectFlattenAsync(output, null);
		check(after.Pages == snapshot.Pages && after.Items.Count == snapshot.Items.Count-1 &&
			after.Items.Where(a => a.Page == target).SelectMany(a => a.Members).ToHashSet().SetEquals(
				snapshot.Items.Where(a => a.Page == target).SelectMany(a => a.Members).Except(group.Members)),
			"one group flattened and all other members retained");
		check(Hash(origin) == digest && Hash(destination) == saved && !_s.HasUnsavedChanges, "both input files intact after selective flatten");
	}
}
