#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using PdfViewer.Annotations;
using PdfViewer.UndoRedo;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunAnnotationSaveProbeAsync(string directory)
	{
		var observations = new List<object>();
		var currentRuns = new List<object>();
		string report = Path.Combine(directory, "annotation-save.json");
		try
		{
			bool reverse = Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_SAVE_REVERSE") == "1";
			int repetitions = int.TryParse(Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_SAVE_REPEATS"), out int n)
				? Math.Clamp(n, 1, 10) : 5;
			string[] names = ["mix-200", "mix-500", "mix-1000", "rect-200", "rect-500", "rect-1000"];
			foreach (string name in reverse ? names.Reverse() : names)
			{
				currentRuns = new();
				string path = Path.Combine(directory, name + ".pdf");
				int count = int.Parse(name.Split('-')[1]);
				RegionCheck(await OpenPdfAsync(path), "open private " + name);
				var session = _s;
				RegionCheck(session.FilePath == path && AnnotsHere.Count == count && !session.HasUnsavedAnnotations,
					"load exact original annotation count");
				var before = AnnotsHere.ToDictionary(spec => spec.Id, spec => (spec.Type, spec.GroupId, spec.Text), StringComparer.Ordinal);
				long startBytes = new FileInfo(path).Length;
				var primary = AnnotsHere[0];
				for (int iteration = 0; iteration < repetitions; iteration++)
				{
					MoveSaveProbeAnnotations([primary], 2.0, 1.0);
					await SaveAsync("single-edit");
				}
				File.Copy(path, Path.Combine(directory, name + "-single.pdf"));
				await SaveAsync("no-change");
				await SaveAsync("no-change");

				var group = primary.GroupId == null
					? new[] { primary }
					: AnnotsHere.Where(spec => spec.GroupId == primary.GroupId).ToArray();
				var deleted = AnnotsHere[group.Length + 7];
				RegionCheck(deleted.GroupId == null, "remove an ungrouped test annotation");
				var oldGroup = group.Select(spec => spec.Pts.ToArray()).ToArray();
				MoveSaveProbeAnnotations(group, 14, 9);
				SelectAnnotationSet([deleted], deleted);
				DeleteSelectedAnnotationSet();
				RegionCheck(!AnnotsHere.Contains(deleted), "delete through annotation command");
				var extra = new AnnotSpec
				{
					Id = "p1-added", Type = "rect", Created = new DateTime(2026, 12, 4),
					Pts = [new(325, 96), new(400, 136)], FillColor = 0xFFD6CCFF
				};
				CommitSpec(extra);
				await SaveAsync("combined-edit");
				File.Copy(path, Path.Combine(directory, name + "-combined.pdf"));

				for (int i = 0; i < 3; i++)
				{
					RegionCheck(_undo.CanUndo, "undo the combined edit steps");
					await _undo.UndoAsync();
				}
				RegionCheck(AnnotsHere.Count == count && AnnotsHere.Contains(deleted) && !AnnotsHere.Contains(extra) &&
					group.Zip(oldGroup).All(pair => pair.First.Pts.SequenceEqual(pair.Second)), "restore deleted, added and moved data");
				await SaveAsync("undo-save");
				RegionCheck(!session.HasUnsavedAnnotations, "update the save point after undo");
				File.Copy(path, Path.Combine(directory, name + "-undo.pdf"));
				await CloseCurrentFileAsync();
				RegionCheck(await OpenPdfAsync(path) && _s != session && AnnotsHere.Count == count &&
					AnnotsHere.All(spec => before.TryGetValue(spec.Id, out var initial) &&
						initial == (spec.Type, spec.GroupId, spec.Text)), "reopen keeps IDs, types, text and group membership");
				RegionCheck(AnnotsHere.Where(spec => oldGroup.Length == 1 ? spec.Id == primary.Id : spec.GroupId == primary.GroupId)
					.Zip(oldGroup).All(pair => pair.First.Pts.SequenceEqual(pair.Second)), "read back undo geometry");
				RegionCheck(!_s.HasUnsavedAnnotations, "reopened document is clean");
				await CloseCurrentFileAsync();
				observations.Add(new { Name = name, Count = count, Group = group.Length, StartBytes = startBytes, Runs = currentRuns });
				Record(false);

				async Task SaveAsync(string step)
				{
					long start = Stopwatch.GetTimestamp();
					bool success = await SaveCurrentPdfAsync();
					double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
					RegionCheck(success, "save " + name + " at " + step + " " + TxtStatus.Text);
					currentRuns.Add(new { Step = step, Milliseconds = milliseconds, Bytes = new FileInfo(path).Length });
				}
			}
			Record(true);
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			Record(false, error.ToString());
			Environment.Exit(1);
		}

		void Record(bool passed, string? error = null)
		{
			File.WriteAllText(report + ".tmp", JsonSerializer.Serialize(new { Passed = passed, Error = error, Cases = observations, Current = currentRuns }));
			File.Move(report + ".tmp", report, true);
		}
	}

	private void MoveSaveProbeAnnotations(AnnotSpec[] specs, double x, double y)
	{
		var prior = specs.Select(AnnotationGrouping.Geometry.Capture).ToArray();
		_undo.Push(new LambdaCommand("Move save fixture", _ => Apply(x, y), _ => Apply(0, 0)));
		Apply(x, y);

		void Apply(double dx, double dy)
		{
			for (int i = 0; i < specs.Length; i++)
				prior[i].Apply(specs[i], dx, dy);
			RebuildAnnotLayer(refreshPanels: false);
		}
	}
}
#endif
