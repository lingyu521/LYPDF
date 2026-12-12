using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace PdfViewer;

public enum PdfLinkKind
{
	Page,
	Uri,
	Other
}

public sealed record PdfLinkTarget(PdfLinkKind Kind, int Page = -1, string? Address = null,
	BookmarkDestination? Destination = null, string? ActionType = null);

public sealed record PdfLinkAnnotation(int Page, int Index, PdfRect Area, IReadOnlyList<PdfPoint[]> Quads,
	PdfLinkTarget Target, bool Visible)
{
	public bool IsAnnotation => Index >= 0;

	public bool Contains(PdfPoint point) =>
		Visible && ContainsInArea(Area, point) &&
		(Quads.Count == 0 || Quads.Any(quad => ContainsQuad(quad, point)));

	internal static bool ContainsInArea(PdfRect area, PdfPoint point) =>
		point.X >= area.X && point.X <= area.X + area.Width &&
		point.Y >= area.Y && point.Y <= area.Y + area.Height && area.Width > 0 && area.Height > 0;

	private static bool ContainsQuad(PdfPoint[] quad, PdfPoint point)
	{
		bool positive = false;
		bool negative = false;
		for (int i = 0; i < quad.Length; i++)
		{
			PdfPoint a = quad[i];
			PdfPoint b = quad[(i + 1) % quad.Length];
			double cross = (b.X - a.X) * (point.Y - a.Y) - (b.Y - a.Y) * (point.X - a.X);
			positive |= cross > 0;
			negative |= cross < 0;
		}
		return (positive || negative) && !(positive && negative);
	}
}

public static partial class PdfLinks
{
	private const int LinkSubtype = 2;
	private const int NonInteractiveFlags = 1 | 2 | 32;
	private const int MaxAddressBytes = 65536;

	// Call through the PDFium gate. Page metadata can be used without parsing page contents.
	public static IReadOnlyList<PdfLinkAnnotation> ReadPage(PdfDocument doc, int pageIndex)
	{
		nint page = OpenPage(doc, pageIndex);
		try
		{
			var result = new List<PdfLinkAnnotation>();
			if (!PdfiumNative.FPDF_GetPageBoundingBox(page, out var bounds))
			{
				throw new IOException("Could not read the link page bounds.");
			}
			int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
			for (int index = 0; index < count; index++)
			{
				nint annot = PdfiumNative.FPDFPage_GetAnnot(page, index);
				if (annot == 0)
				{
					continue;
				}
				try
				{
					if (PdfiumNative.FPDFAnnot_GetSubtype(annot) != LinkSubtype)
					{
						continue;
					}
					var area = PdfiumNative.FPDFAnnot_GetRect(annot, out var rect) != 0
						? new PdfRect(Math.Min(rect.left, rect.right) - bounds.left, bounds.top - Math.Max(rect.top, rect.bottom),
							Math.Abs(rect.right - rect.left), Math.Abs(rect.top - rect.bottom))
						: default;
					var quads = new List<PdfPoint[]>();
					nint link = FPDFAnnot_GetLink(annot);
					int quadCount = link == 0 ? 0 : FPDFLink_CountQuadPoints(link);
					// Ignore malformed or excessively large quadrilateral arrays and use the link rectangle.
					if (quadCount <= 16384)
					{
						for (int i = 0; i < quadCount; i++)
						{
							if (!FPDFLink_GetQuadPoints(link, i, out var q))
							{
								quads.Clear();
								break;
							}
							PdfPoint[] points = [Point(q.x1, q.y1), Point(q.x2, q.y2), Point(q.x3, q.y3), Point(q.x4, q.y4)];
							if (points.Any(p => !PdfLinkAnnotation.ContainsInArea(area, p)) || points.Distinct().Count() != 4)
							{
								quads.Clear();
								break;
							}
							double x = points.Average(p => p.X);
							double y = points.Average(p => p.Y);
							var polygon = points.OrderBy(p => Math.Atan2(p.Y - y, p.X - x)).ToArray();
							double twiceArea = 0;
							for (int j = 0; j < polygon.Length; j++)
							{
								var a = polygon[j];
								var b = polygon[(j + 1) % polygon.Length];
								twiceArea += (a.X - x) * (b.Y - y) - (a.Y - y) * (b.X - x);
							}
							if (twiceArea == 0)
							{
								quads.Clear();
								break;
							}
							quads.Add(polygon);
						}
					}
					bool visible = (PdfiumNative.FPDFAnnot_GetFlags(annot) & NonInteractiveFlags) == 0;
					result.Add(new PdfLinkAnnotation(pageIndex, index, area, quads, ReadTarget(doc, link), visible));
				}
				finally
				{
					PdfiumNative.FPDFPage_CloseAnnot(annot);
				}
			}
			return result;

			PdfPoint Point(float x, float y) => new(x - bounds.left, bounds.top - y);
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(page);
		}
	}

	public static bool TryUri(string? address, out Uri? uri)
	{
		uri = null;
		if (string.IsNullOrWhiteSpace(address) || address.Length > MaxAddressBytes || address.Any(char.IsControl) ||
			!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var parsed))
		{
			return false;
		}
		if (parsed.Scheme == Uri.UriSchemeMailto ||
			((parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps) && parsed.Host.Length != 0))
		{
			uri = parsed;
			return true;
		}
		return false;
	}

	// Exactly one annotation array entry is written. Other actions and annotation objects retain their identity.
	public static byte[] Change(PdfDocument doc, byte[] snapshot, int page, int? index, PdfRect? area,
		PdfLinkTarget? target, bool delete = false)
	{
		if (doc.HasSignatures)
		{
			throw new IOException("Signed PDF links cannot be changed.");
		}
		if (index < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(index));
		}
		if (!index.HasValue && (!area.HasValue || target == null || delete))
		{
			throw new ArgumentException("A new link requires an area and a target.");
		}
		if (target is { Kind: PdfLinkKind.Page } && (target.Page < 0 || target.Page >= doc.PageCount))
		{
			throw new ArgumentException("Invalid link destination page.");
		}
		if (target is { Kind: PdfLinkKind.Uri })
		{
			if (!TryUri(target.Address, out Uri? uri))
			{
				throw new ArgumentException("Invalid web or email address.");
			}
			target = target with { Address = uri!.AbsoluteUri };
		}
		if (target is { Kind: PdfLinkKind.Other })
		{
			throw new ArgumentException("This link action cannot be created.");
		}
		PdfiumNative.FS_RECTF? nativeRect = area.HasValue ? ToPageRectangle(doc, page, area.Value) : null;
		byte[] updated = PdfPageInheritance.ChangeLinkEntry(snapshot, doc.PageCount, page, index, nativeRect, target, delete);
		using var verification = new PdfDocument(updated, doc.FilePath);
		var links = ReadPage(verification, page);
		int previousCount = ReadPage(doc, page).Count;
		int expectedCount = previousCount + (delete ? -1 : index.HasValue ? 0 : 1);
		if (verification.PageCount != doc.PageCount || links.Count != expectedCount)
		{
			throw new IOException("The PDF link could not be verified.");
		}
		if (!delete)
		{
			PdfLinkAnnotation? result = index.HasValue ? links.FirstOrDefault(link => link.Index == index.Value) : links.LastOrDefault();
			if (result == null || (target != null && (result.Target.Kind != target.Kind ||
				(target.Kind == PdfLinkKind.Page ? result.Target.Page != target.Page : result.Target.Address != target.Address))))
			{
				throw new IOException("The PDF link target could not be verified.");
			}
		}
		return updated;
	}

	// Call through the PDFium gate. A selection spanning any number of pages is one document edit.
	public static byte[] DeleteAnnotations(PdfDocument doc, byte[] snapshot, IReadOnlyList<PdfLinkAnnotation> links)
	{
		if (doc.HasSignatures)
		{
			throw new IOException("Signed PDF links cannot be changed.");
		}
		if (links.Count == 0 || links.Any(link => !link.IsAnnotation || link.Page < 0 || link.Page >= doc.PageCount))
		{
			throw new ArgumentException("The selection must contain PDF Link annotations.", nameof(links));
		}

		var byPage = links.GroupBy(link => link.Page)
			.ToDictionary(group => group.Key, group => group.Select(link => link.Index).Distinct().OrderDescending().ToArray());
		byte[] updated = PdfPageInheritance.DeleteLinkEntries(snapshot, doc.PageCount, byPage);
		using var verification = new PdfDocument(updated, doc.FilePath);
		if (verification.PageCount != doc.PageCount || byPage.Any(pair =>
			ReadPage(verification, pair.Key).Count != ReadPage(doc, pair.Key).Count - pair.Value.Length))
		{
			throw new IOException("The deleted PDF links could not be verified.");
		}
		return updated;
	}

	private static PdfiumNative.FS_RECTF ToPageRectangle(PdfDocument doc, int pageIndex, PdfRect area)
	{
		nint page = OpenPage(doc, pageIndex);
		try
		{
			if (!PdfiumNative.FPDF_GetPageBoundingBox(page, out var bounds) ||
				!double.IsFinite(area.X + area.Y + area.Width + area.Height) ||
				area.X < 0 || area.Y < 0 || area.Width <= 0 || area.Height <= 0 ||
				area.X + area.Width > bounds.right - bounds.left + 0.1 ||
				area.Y + area.Height > bounds.top - bounds.bottom + 0.1)
			{
				throw new ArgumentException("The link area must fit inside the page.");
			}
			return new PdfiumNative.FS_RECTF
			{
				left = (float)(bounds.left + area.X),
				right = (float)Math.Min(bounds.right, bounds.left + area.X + area.Width),
				top = (float)(bounds.top - area.Y),
				bottom = (float)Math.Max(bounds.bottom, bounds.top - area.Y - area.Height)
			};
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(page);
		}
	}

	private static nint OpenPage(PdfDocument doc, int index)
	{
		if (doc.IsDisposed || index < 0 || index >= doc.PageCount)
		{
			throw new ArgumentOutOfRangeException(nameof(index));
		}
		nint page = PdfiumNative.FPDF_LoadPageMetadata(doc.DocPtr, index);
		return page != 0 ? page : throw new IOException("Could not read the PDF link page.");
	}

	private static PdfLinkTarget ReadTarget(PdfDocument doc, nint link)
	{
		if (link == 0)
		{
			return new(PdfLinkKind.Other);
		}
		nint action = FPDFLink_GetAction(link);
		uint kind = action == 0 ? 0 : FPDFAction_GetType(action);
		switch (kind)
		{
			case 1:
				return ReadDestination(doc, PdfiumNative.FPDFAction_GetDest(doc.DocPtr, action));
			case 2:
				return new(PdfLinkKind.Other, Address: ReadActionText(doc.DocPtr, action, true), ActionType: "GoToR");
			case 3:
				return new(PdfLinkKind.Uri, Address: ReadActionText(doc.DocPtr, action, false), ActionType: "URI");
			case 4:
				return new(PdfLinkKind.Other, Address: ReadActionText(doc.DocPtr, action, true), ActionType: "Launch");
			default:
				return action == 0 ? ReadDestination(doc, FPDFLink_GetDest(doc.DocPtr, link)) :
					new(PdfLinkKind.Other, ActionType: kind == 5 ? "GoToE" : null);
		}
	}

	private static PdfLinkTarget ReadDestination(PdfDocument doc, nint dest)
	{
		int page = dest == 0 ? -1 : PdfiumNative.FPDFDest_GetDestPageIndex(doc.DocPtr, dest);
		if (page < 0 || page >= doc.PageCount)
		{
			return new(PdfLinkKind.Other);
		}
		float[] values = new float[4];
		uint mode = PdfiumNative.FPDFDest_GetView(dest, out uint count, values);
		double?[] parameters = new double?[Math.Min(count, 4)];
		for (int i = 0; i < parameters.Length; i++)
		{
			if (PdfiumNative.FPDFDest_GetNullableParameter(dest, i, out float value) != 0 && float.IsFinite(value))
			{
				parameters[i] = value;
			}
		}
		var destination = new BookmarkDestination
		{
			View = mode <= 8 ? (BookmarkView)mode : BookmarkView.Unknown,
			Parameters = parameters.Select(value => value.GetValueOrDefault()).ToArray(),
			NullableParameters = parameters
		};
		switch (destination.View)
		{
			case BookmarkView.FitH:
			case BookmarkView.FitBH:
				destination.Y = parameters.FirstOrDefault();
				break;
			case BookmarkView.FitV:
			case BookmarkView.FitBV:
				destination.X = parameters.FirstOrDefault();
				break;
			case BookmarkView.XYZ:
				destination.X = Element(0);
				destination.Y = Element(1);
				destination.Zoom = Element(2);
				break;
		}
		return new(PdfLinkKind.Page, page, Destination: destination);

		double? Element(int index) => index < parameters.Length ? parameters[index] : null;
	}

	private static string? ReadActionText(nint doc, nint action, bool file)
	{
		uint size = file ? FPDFAction_GetFilePath(action, null, 0) : FPDFAction_GetURIPath(doc, action, null, 0);
		if (size <= 1 || size > MaxAddressBytes)
		{
			return null;
		}
		byte[] bytes = new byte[size];
		uint read = file ? FPDFAction_GetFilePath(action, bytes, size) : FPDFAction_GetURIPath(doc, action, bytes, size);
		return read == size ? Encoding.UTF8.GetString(bytes, 0, (int)size - 1) : null;
	}

	private const string Dll = "pdfium.dll";

	[DllImport(Dll)]
	private static extern nint FPDFAnnot_GetLink(nint annotation);

	[DllImport(Dll)]
	private static extern nint FPDFLink_GetAction(nint link);

	[DllImport(Dll)]
	private static extern nint FPDFLink_GetDest(nint document, nint link);

	[DllImport(Dll)]
	private static extern int FPDFLink_CountQuadPoints(nint link);

	[DllImport(Dll)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool FPDFLink_GetQuadPoints(nint link, int index, out PdfiumNative.FS_QUADPOINTSF points);

	[DllImport(Dll)]
	private static extern uint FPDFAction_GetType(nint action);

	[DllImport(Dll)]
	private static extern uint FPDFAction_GetURIPath(nint document, nint action, [Out] byte[]? buffer, uint length);

	[DllImport(Dll)]
	private static extern uint FPDFAction_GetFilePath(nint action, [Out] byte[]? buffer, uint length);
}
