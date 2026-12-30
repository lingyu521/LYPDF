using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PdfViewer.Annotations;

public static class AnnotPdfReader
{
	public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		IncludeFields = true
	};

	public static void SynchronizePage(nint page, IReadOnlyCollection<AnnotSpec> desired)
	{
		HashSet<string> hashSet = desired.Select((AnnotSpec a) => a.Id).ToHashSet(StringComparer.Ordinal);
		var native = AnnotationAppearanceInterop.Classify(page).Native;
		bool syncClouds = false;
		for (int num = PdfiumNative.FPDFPage_GetAnnotCount(page) - 1; num >= 0; num--)
		{
			if (native.Contains(num))
				continue;
			nint num2 = PdfiumNative.FPDFPage_GetAnnot(page, num);
			if (num2 != IntPtr.Zero)
			{
				bool flag;
				try
				{
					AnnotSpec annotSpec = ReadOwnedAnnotation(num2);
					flag = annotSpec != null && !hashSet.Contains(annotSpec.Id);
					syncClouds |= flag && HasCloudPart(num2);
				}
				finally
				{
					PdfiumNative.FPDFPage_CloseAnnot(num2);
				}
				if (flag && PdfiumNative.FPDFPage_RemoveAnnot(page, num) == 0)
				{
					throw new IOException("Cannot remove deleted annotation");
				}
			}
		}
		if (syncClouds)
			AnnotPdfWriter.SyncCloudParts(page);
	}

	public static string StringValue(nint annot, string key)
		=> StringValue(annot, key, key == "PV_Spec" ? 201326594u : 67108864u);

	internal static string StringValue(nint annot, string key, uint limit)
	{
		uint num = PdfiumNative.FPDFAnnot_GetStringValue(annot, key, IntPtr.Zero, 0u);
		if (num < 2 || num > limit)
		{
			return "";
		}
		nint num3 = Marshal.AllocHGlobal(checked((int)num));
		try
		{
			uint num4 = PdfiumNative.FPDFAnnot_GetStringValue(annot, key, num3, num);
			if (num4 < 2 || num4 > num)
			{
				return "";
			}
			byte[] array = new byte[num4];
			Marshal.Copy(num3, array, 0, array.Length);
			return Encoding.Unicode.GetString(array).TrimEnd('\0');
		}
		finally
		{
			Marshal.FreeHGlobal(num3);
		}
	}

	internal static bool HasOwnedMetadata(nint annot) =>
		PdfiumNative.FPDFAnnot_HasKey(annot, "PV_Spec") != 0 ||
		PdfiumNative.FPDFAnnot_HasKey(annot, "PV_Ext") != 0 ||
		PdfiumNative.FPDFAnnot_HasKey(annot, AnnotationAssetStorage.PackedMetadata) != 0;

	internal static bool HasCloudPart(nint annot) => PdfiumNative.FPDFAnnot_HasKey(annot, "PV_CloudPart") != 0;

	internal static bool IsCloudPart(nint annot) => PdfiumNative.FPDFAnnot_HasKey(annot, "PV_CloudOwner") != 0;

	internal static AnnotSpec? ReadOwnedAnnotation(nint annot, AnnotationAssetStorage.ReadCache? assets = null)
	{
		try
		{
			if (PdfiumNative.FPDFAnnot_HasKey(annot, AnnotationAssetStorage.PackedMetadata) != 0)
				return ValidOwnedSpec(annot, AnnotationAssetStorage.Read(annot, assets ?? new()));

			string text = StringValue(annot, "PV_Spec");
			bool flag = string.IsNullOrEmpty(text);
			if (flag)
			{
				text = StringValue(annot, "PV_Ext");
			}
			if (string.IsNullOrEmpty(text))
			{
				return null;
			}
			if (flag)
			{
				if (!(JsonNode.Parse(text) is JsonObject jsonObject))
				{
					return null;
				}
				(string, string)[] array = new (string, string)[3]
				{
					("ColorArgb", "Color"),
					("FillColorArgb", "FillColor"),
					("HatchColorArgb", "HatchColor")
				};
				for (int i = 0; i < array.Length; i++)
				{
					var (propertyName, propertyName2) = array[i];
					if (jsonObject[propertyName] != null)
					{
						jsonObject[propertyName2] = (uint)jsonObject[propertyName].GetValue<int>();
					}
				}
				if (jsonObject["FillScale"] != null)
				{
					jsonObject["FillScaleOverride"] = jsonObject["FillScale"].DeepClone();
				}
				if (jsonObject["Created"] != null)
				{
					jsonObject["Created"] = new DateTime(jsonObject["Created"].GetValue<long>()).ToString("O");
				}
				text = jsonObject.ToJsonString();
			}
			AnnotSpec annotSpec = JsonSerializer.Deserialize<AnnotSpec>(text, JsonOptions);
			return ValidOwnedSpec(annot, annotSpec);
		}
		catch (JsonException)
		{
			return null;
		}
		catch (ArgumentOutOfRangeException)
		{
			return null;
		}
		catch (InvalidOperationException)
		{
			return null;
		}
		catch (FormatException)
		{
			return null;
		}
		catch (OverflowException)
		{
			return null;
		}
		catch (InvalidDataException)
		{
			return null;
		}
		catch (IOException)
		{
			return null;
		}
	}

	private static AnnotSpec? ValidOwnedSpec(nint annot, AnnotSpec? spec)
	{
		if (spec?.Pts == null || string.IsNullOrWhiteSpace(spec.Id) || spec.Id != StringValue(annot, "NM") ||
			spec.Type == "arc" && !AnnotationArcGeometry.IsValid(spec.Arc) ||
			spec.LineStyle == LineStyles.TextLine && (!TextLinePattern.Supports(spec) || spec.TextLine?.IsValid() != true) ||
			!AnnotationCurveGeometry.IsValid(spec))
			return null;
		if (spec.Type is ("rect" or "ellipse" or "polygon" or "arc") && spec.HasFillContent &&
			spec.Measurement == null && spec.PageMeasurementScale == null)
			spec.IsFillHighlight = SharedMarkupFields.FillHighlight(StringValue(annot, "BM", 64), spec.IsFillHighlight);
		spec.HasLegacyInkLine = spec.Type == "line" && spec.Measurement == null && spec.Pts.Count >= 2 &&
			PdfiumNative.FPDFAnnot_GetSubtype(annot) == PdfiumNative.FPDF_ANNOT_INK;
		spec.RequiresSharedMarkupSave =
			spec.Type == "text" && spec.Pts.Count != 0 && PdfiumNative.FPDFAnnot_HasKey(annot, "RC") == 0 ||
			spec.Type == "polyline" && spec.Measurement == null && spec.Pts.Count >= 2 &&
			(spec.Arrow != ArrowStyles.None || spec.ArrowTail != ArrowStyles.None || spec.LineStyle == LineStyles.Wavy) &&
			PdfiumNative.FPDFAnnot_HasKey(annot, "LE") == 0 ||
			BluebeamHatchInterop.Supports(spec) && PdfiumNative.FPDFAnnot_HasKey(annot, "PatternName") == 0;
		spec.Author = PdfiumNative.FPDFAnnot_HasKey(annot, "T") != 0 ? StringValue(annot, "T", 8192) : spec.Author ?? "";
		if (PdfiumNative.FPDFAnnot_HasKey(annot, "Subj") != 0)
		{
			string subject = StringValue(annot, "Subj", 8192);
			spec.Subject = subject == AnnotationAppearanceInterop.DefaultSubject(spec) ||
				spec.Callout == AnnotationCallout.Cloud && subject == "Callout" && spec.Subject == null ? null : subject;
		}
		if (spec.Measurement == null && spec.PageMeasurementScale == null && spec.Type is not ("text" or "reply") &&
			PdfiumNative.FPDFAnnot_HasKey(annot, "Contents") != 0)
		{
			string contents = StringValue(annot, "Contents", 65536);
			if (spec.IssueDescription == null)
				spec.Note = contents;
			else if (contents != spec.Note)
				// Early beta.7 files stored the note in /Contents even when an issue existed.
				spec.IssueDescription = contents;
		}
		if (spec.Type == "stamp" && spec.StampLabel is "图片" or "Image")
			spec.IsImageAnnotation = true;
		if (RevisionCloudGeometry.Supports(spec) && PdfiumNative.FPDFAnnot_HasKey(annot, "BE") != 0 &&
			PdfiumNative.FPDFAnnot_GetCloudyBorderIntensity(annot, out float intensity) != 0)
		{
			spec.LineStyle = LineStyles.RevisionCloud;
			if (Math.Abs(intensity - RevisionCloudGeometry.Intensity(spec.CloudIntensity)) > 1E-06)
				spec.CloudIntensity = Math.Round(intensity, 6);
		}
		return spec;
	}

	internal static void RenewImportedIds(nint page)
	{
		Dictionary<string, string> ids = new(StringComparer.Ordinal);
		Dictionary<string, string> groups = new(StringComparer.Ordinal);
		List<(int Index, AnnotSpec Spec)> annotations = new();
		var assets = new AnnotationAssetStorage.ReadCache();
		for (int i = 0; i < PdfiumNative.FPDFPage_GetAnnotCount(page); i++)
		{
			nint handle = PdfiumNative.FPDFPage_GetAnnot(page, i);
			if (handle == IntPtr.Zero)
			{
				throw new IOException("Unable to access an imported PDF annotation.");
			}
			try
			{
				if (ReadOwnedAnnotation(handle, assets) is { } spec)
				{
					if (!ids.TryAdd(spec.Id, Guid.NewGuid().ToString("N")))
					{
						throw new IOException("Imported annotation IDs are ambiguous.");
					}
					if (!string.IsNullOrEmpty(spec.GroupId) && !groups.ContainsKey(spec.GroupId))
					{
						groups.Add(spec.GroupId, Guid.NewGuid().ToString("N"));
					}
					annotations.Add((i, spec));
				}
			}
			finally
			{
				PdfiumNative.FPDFPage_CloseAnnot(handle);
			}
		}
		foreach (var (index, spec) in annotations)
		{
			spec.Id = ids[spec.Id];
			spec.ParentId = spec.ParentId == null ? null : ids.GetValueOrDefault(spec.ParentId);
			spec.GroupId = spec.GroupId == null ? null : groups.GetValueOrDefault(spec.GroupId);
			nint handle = PdfiumNative.FPDFPage_GetAnnot(page, index);
			try
			{
				WriteMetadata(handle, spec);
			}
			finally
			{
				if (handle != IntPtr.Zero)
				{
					PdfiumNative.FPDFPage_CloseAnnot(handle);
				}
			}
		}
		if (annotations.Any(item => item.Spec.Callout == AnnotationCallout.Cloud))
			AnnotPdfWriter.SyncCloudParts(page);
		if (annotations.Any(item => item.Spec.Draft != null))
			AnnotPdfWriter.LinkDraftGroups(page, annotations.Select(item => item.Spec).ToArray());
	}

	internal static void TranslateAnnotationMetadata(nint handle, double dy)
	{
		if (ReadOwnedAnnotation(handle) is { } spec)
		{
			AnnotationClipboard.Translate([spec], 0, dy);
			WriteMetadata(handle, spec);
		}
	}

	private static void WriteMetadata(nint handle, AnnotSpec spec)
	{
		if (handle == IntPtr.Zero || PdfiumNative.FPDFAnnot_SetStringValue(handle, "NM", spec.Id) == 0)
			throw new IOException("Unable to preserve editable annotation metadata.");
		if (PdfiumNative.FPDFAnnot_HasKey(handle, "PV_ParentId") != 0 &&
			PdfiumNative.FPDFAnnot_SetStringValue(handle, "PV_ParentId", spec.ParentId ?? "") == 0)
			throw new IOException("Unable to preserve the reply relationship.");
		if (AnnotationAssetStorage.ReadMetadata(handle) is { } packed)
			AnnotationAssetStorage.WriteMetadata(handle, packed with { Spec = spec });
		else if (PdfiumNative.FPDFAnnot_SetStringValue(handle, "PV_Spec", JsonSerializer.Serialize(spec, JsonOptions)) == 0)
			throw new IOException("Unable to preserve editable annotation metadata.");
	}


	public static Dictionary<int, List<AnnotSpec>> Read(PdfDocument doc)
	{
		Dictionary<int, List<AnnotSpec>> dictionary = new Dictionary<int, List<AnnotSpec>>();
		var assets = AnnotationAssetStorage.For(doc);
		for (int i = 0; i < doc.PageCount; i++)
		{
			nint num = PdfiumNative.FPDF_LoadPageMetadata(doc.DocPtr, i);
			if (num == IntPtr.Zero)
			{
				continue;
			}
			try
			{
				// This metadata page is immutable during the gated read. Empty pages
				// need neither appearance classification nor a per-page cache.
				int count = PdfiumNative.FPDFPage_GetAnnotCount(num);
				if (count == 0) continue;
				var appearance = doc.GetAnnotationAppearanceUsage(i, num);
				double pageHeight = doc.GetMediaBox(i).Height;
				List<AnnotSpec> list = new List<AnnotSpec>();
				var ids = new Dictionary<string, AnnotSpec>(StringComparer.Ordinal);
				for (int j = 0; j < count; j++)
				{
					if (appearance.Native.Contains(j) || appearance.SharedShapeParts.Contains(j))
						continue;
					nint num2 = PdfiumNative.FPDFPage_GetAnnot(num, j);
					if (num2 == IntPtr.Zero)
					{
						continue;
					}
					try
					{
						AnnotSpec? spec = ReadOwnedAnnotation(num2, assets);
						if (appearance.Images.TryGetValue(j, out var image))
							spec = image.Create(num2, pageHeight);
						else if (appearance.RevisedGroupOvals.Contains(j))
							spec = RevuMarkupInterop.ReadRevisedOval(num2, pageHeight, spec?.GroupId)
								?? throw new IOException("The revised label changed during loading.");
						else if (appearance.DirectMarkups.TryGetValue(j, out string? group))
						{
							spec = PdfDocument.ReadAdoptableMarkup(num2, pageHeight, inGroup: group != null)
								?? throw new IOException("The external markup changed during loading.");
							spec.GroupId = group;
						}
						else if (appearance.SharedShapes.TryGetValue(j, out int partIndex))
							spec = AnnotationAppearanceInterop.ReadSharedShape(num, num2, partIndex, pageHeight, spec);
						else if (appearance.SharedHatches.Contains(j))
							spec = BluebeamHatchInterop.Read(num2, pageHeight, spec);
						if (spec != null)
						{
							spec.SourceSlot = j;
							if (ids.TryAdd(spec.Id, spec)) list.Add(spec);
							else ids[spec.Id].AmbiguousSourceId = true;
						}
					}
					finally
					{
						PdfiumNative.FPDFPage_CloseAnnot(num2);
					}
				}
				if (list.Count > 0)
				{
					dictionary[i] = list;
				}
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(num);
			}
		}
		return dictionary;
	}
}
