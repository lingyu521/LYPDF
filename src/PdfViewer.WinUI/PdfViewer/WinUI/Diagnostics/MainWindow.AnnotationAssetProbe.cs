#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunAnnotationAssetProbeAsync(string directory)
	{
		string evidence = Path.Combine(directory, "annotation-assets.json");
		var cases = new List<object>();
		object? workflow = null;
		try
		{
			foreach (string name in new[] { "flat-010", "detail-003", "vector-010" })
			{
				string source = Path.Combine(directory, name + ".pdf");
				byte[] originalHash = AssetProbeFileHash(source);
				RegionCheck(await OpenPdfAsync(source) && AnnotsHere.Count > 1, "open legacy asset fixture");
				var original = Fingerprints(AnnotsHere);
				long start = Stopwatch.GetTimestamp();
				string compact = Path.Combine(directory, name + "-packed.pdf");
				RegionCheck(await SaveAnnotationCopyAsync(compact, AnnotationStorageMode.RepackAllAssets),
					"repack media " + name + " " + TxtStatus.Text);
				double repackMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
				RegionCheck(AssetProbeFileHash(source).SequenceEqual(originalHash) && _s.FilePath == source && !_s.HasUnsavedAnnotations,
					"copy leaves the open legacy PDF and its save point intact");
				await CloseCurrentFileAsync();
				RegionCheck(await OpenPdfAsync(compact) && Fingerprints(AnnotsHere).SequenceEqual(original), "reopen compressed editable media");
				RegionCheck(AnnotsHere.All(spec => !spec.Locked), "old lock state preserved on the sample");
				int distinctPayloads = AnnotsHere.Select(spec => spec.VectorPdf ?? spec.RasterBgra)
					.Distinct(ReferenceEqualityComparer.Instance).Count();
				RegionCheck(distinctPayloads == 1, "identical media share the decoded byte buffer");
				string compatible = Path.Combine(directory, name + "-compatible.pdf");
				RegionCheck(await SaveAnnotationCopyAsync(compatible, AnnotationStorageMode.LegacyEditableCopy),
					"write the legacy editable copy " + name + " " + TxtStatus.Text);
				using (await PdfiumGate.EnterAsync())
				{
					using var restored = new PdfDocument(compatible);
					RegionCheck(Fingerprints(AnnotPdfReader.Read(restored)[0]).SequenceEqual(original), "legacy copy round-trips the original asset data");
					RegionCheck(_doc.ReadExternalAnnotations().Count == 0, "packed media are not duplicated as external annotations");
				}
				RegionCheck(!await SaveAnnotationCopyAsync(compatible, AnnotationStorageMode.LegacyEditableCopy),
					"existing copy output is protected");

				await CloseCurrentFileAsync();
				string edited = Path.Combine(directory, name + "-edit.pdf");
				File.Copy(compact, edited);
				RegionCheck(await OpenPdfAsync(edited), "open working copy of packed media");
				var selected = AnnotsHere[0];
				MoveSaveProbeAnnotations([selected], 12, 8);
				RegionCheck(await SaveCurrentPdfAsync(), "save an edited packed image or vector");
				await _undo.UndoAsync();
				RegionCheck(await SaveCurrentPdfAsync(), "save undo of packed media");
				await CloseCurrentFileAsync();
				RegionCheck(await OpenPdfAsync(edited) && Fingerprints(AnnotsHere).SequenceEqual(original), "packed asset data and geometry survive undo and reopen");
				await CloseCurrentFileAsync();
				cases.Add(new
				{
					Name = name, Count = original.Length, SharedEditableBuffers = distinctPayloads, RepackMs = repackMs,
					OriginalBytes = new FileInfo(source).Length, PackedBytes = new FileInfo(compact).Length,
					CompatibleBytes = new FileInfo(compatible).Length, SavedUndoBytes = new FileInfo(edited).Length
				});
			}
			string groupPath = Path.Combine(directory, "grouped-media.pdf");
			File.Copy(Path.Combine(directory, "flat-010-packed.pdf"), groupPath);
			RegionCheck(await OpenPdfAsync(groupPath), "open group workflow fixture");
			GroupAnnots(AnnotsHere.Take(2).ToList());
			var groupId = AnnotsHere[0].GroupId;
			RegionCheck(!string.IsNullOrEmpty(groupId) && AnnotsHere[1].GroupId == groupId &&
				await SaveCurrentPdfAsync(), "save a group of two packed images");
			await CloseCurrentFileAsync();
			string targetPath = Path.Combine(directory, "packed-target.pdf");
			await Task.Run(() => PdfBlankDocument.WriteNew(targetPath, 600, 500, 2));
			using (await PdfiumGate.EnterAsync())
			{
				using var source = new PdfDocument(groupPath);
				using var target = new PdfDocument(targetPath);
				var replaced = PdfPageReplacement.Replace(target, new PdfAssemblyInput(source, [0], "packed"), [1]);
				using var reopened = new PdfDocument(replaced);
				var annotationPages = AnnotPdfReader.Read(reopened);
				RegionCheck(!annotationPages.ContainsKey(0) && annotationPages.TryGetValue(1, out var imported) &&
					imported.Count == 10 && imported.Count(item => item.GroupId != null) == 2 &&
					imported[0].GroupId == imported[1].GroupId && imported[0].GroupId != groupId &&
					imported.All(item => item.RasterBgra is { Length: > 0 }),
					"page replacement renews packed IDs and group while preserving media");
				nint page = PdfiumNative.FPDF_LoadPageMetadata(source.DocPtr, 0);
				try
				{
					nint handle = PdfiumNative.FPDFPage_GetAnnot(page, 0);
					try
					{
						RegionCheck(PdfiumNative.FPDFAnnot_SetStringValue(handle, "PV_SpecV2", "{") != 0,
							"prepare invalid private metadata on a test object");
					}
					finally { PdfiumNative.FPDFPage_CloseAnnot(handle); }
				}
				finally { PdfiumNative.FPDF_ClosePage(page); }
				RegionCheck(AnnotPdfReader.Read(source)[0].Count == 9 && source.ReadExternalAnnotations().Count == 1,
					"damaged private metadata falls back to the standard appearance");
			}
			workflow = new { PackedGroup = true, ImportRenewsIds = true, InvalidPrivateMetadataFallback = true };
			Record(true);
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			Record(false, error.ToString());
			Environment.Exit(1);
		}

		void Record(bool passed, string? error = null) =>
			File.WriteAllText(evidence, JsonSerializer.Serialize(new { Passed = passed, Error = error, Cases = cases, Workflow = workflow }));

		static byte[] AssetProbeFileHash(string path)
		{
			using var stream = File.OpenRead(path);
			return SHA256.HashData(stream);
		}

		static string[] Fingerprints(IEnumerable<AnnotSpec> annotations) => annotations.Select(spec =>
			Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(spec, AnnotPdfReader.JsonOptions)))).ToArray();
	}
}
#endif
