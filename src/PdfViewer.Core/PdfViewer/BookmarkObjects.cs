using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PdfViewer;

public static class BookmarkObjects
{
	private const int MaxNodes = 10000;

	private const int MaxDepth = 128;

	private const int MaxPayload = 33554432;

	internal static BookmarkRootPayload ReadRootMetadata(nint context)
	{
		uint num = PdfiumNative.FPDFBookmark_ExportRootPayload(context, null, 0u);
		if (num == 0 || num > 33554432)
		{
			throw new IOException("书签根对象数据无效或超过读取上限。");
		}
		byte[] array = new byte[num];
		if (PdfiumNative.FPDFBookmark_ExportRootPayload(context, array, num) != num)
		{
			throw new IOException("书签根对象读取不完整。");
		}
		return new BookmarkRootPayload(array);
	}

	internal static void ReadMetadata(nint document, nint context, nint bookmark, OutlineItem item)
	{
		uint num = PdfiumNative.FPDFBookmark_ExportPayload(context, bookmark, null, 0u);
		if (num == 0 || num > 33554432)
		{
			throw new IOException("书签对象图损坏或超过安全读取上限，未载入可编辑书签。");
		}
		byte[] array = new byte[num];
		if (PdfiumNative.FPDFBookmark_ExportPayload(context, bookmark, array, num) != num)
		{
			throw new IOException("书签对象数据读取不完整。");
		}
		item.Payload = new BookmarkObjectPayload
		{
			Data = array
		};
		item.IsOpen = PdfiumNative.FPDFBookmark_GetCount(bookmark) >= 0;
		item.StyleFlags = PdfiumNative.FPDFBookmark_GetStyleFlags(bookmark);
		if (PdfiumNative.FPDFBookmark_GetSafeColor(bookmark, out var r, out var g, out var b) != 0)
		{
			item.Color = new float[3] { r, g, b };
		}
		item.ActionType = ReadText(bookmark, 0);
		string actionType = item.ActionType;
		bool flag = (((actionType != null && actionType.Length == 0) || actionType == "GoTo"));
		nint destination = (flag ? PdfiumNative.FPDFBookmark_GetDest(document, bookmark) : IntPtr.Zero);
		if (destination == IntPtr.Zero && item.ActionType == "GoTo")
		{
			destination = PdfiumNative.FPDFAction_GetDest(document, PdfiumNative.FPDFBookmark_GetAction(bookmark));
		}
		string text = ReadText(bookmark, 1);
		if (destination == IntPtr.Zero)
		{
			item.Page = -1;
			item.Destination = (string.IsNullOrEmpty(text) ? null : new BookmarkDestination
			{
				NamedDestination = text
			});
			return;
		}
		item.Page = PdfiumNative.FPDFDest_GetDestPageIndex(document, destination);
		float[] array2 = new float[4];
		uint num2 = PdfiumNative.FPDFDest_GetView(destination, out var count, array2);
		BookmarkDestination bookmarkDestination = new BookmarkDestination
		{
			View = ((num2 <= 8) ? ((BookmarkView)num2) : BookmarkView.Unknown),
			NamedDestination = (string.IsNullOrEmpty(text) ? null : text),
			Parameters = array2.Take((int)Math.Min(count, 4u)).Select((Func<float, double>)((float num3) => num3)).ToArray()
		};
		bookmarkDestination.NullableParameters = (from i in Enumerable.Range(0, (int)Math.Min(count, 4u))
			select (PdfiumNative.FPDFDest_GetNullableParameter(destination, i, out var value) == 0) ? ((double?)null) : new double?(value)).ToArray();
		BookmarkView view = bookmarkDestination.View;
		if ((view == BookmarkView.FitH || view == BookmarkView.FitBH))
		{
			bookmarkDestination.Y = bookmarkDestination.NullableParameters.FirstOrDefault();
		}
		view = bookmarkDestination.View;
		if ((view == BookmarkView.FitV || view == BookmarkView.FitBV))
		{
			bookmarkDestination.X = bookmarkDestination.NullableParameters.FirstOrDefault();
		}
		if (PdfiumNative.FPDFDest_GetLocationInPage(destination, out var hasX, out var hasY, out var hasZoom, out var x, out var y, out var zoom) != 0)
		{
			bookmarkDestination.X = ((hasX != 0) ? new double?(x) : ((double?)null));
			bookmarkDestination.Y = ((hasY != 0) ? new double?(y) : ((double?)null));
			bookmarkDestination.Zoom = ((hasZoom != 0) ? new double?(zoom) : ((double?)null));
		}
		item.Destination = bookmarkDestination;
	}

	private static string ReadText(nint bookmark, int field)
	{
		uint num = PdfiumNative.FPDFBookmark_GetPayloadText(bookmark, field, null, 0u);
		if (num <= 2)
		{
			return "";
		}
		if (num > 1048576)
		{
			throw new IOException("书签字段超过读取上限。");
		}
		byte[] array = new byte[num];
		if (PdfiumNative.FPDFBookmark_GetPayloadText(bookmark, field, array, num) != num)
		{
			throw new IOException("书签字段读取失败。");
		}
		return Encoding.Unicode.GetString(array, 0, (int)(num - 2));
	}

	public static void Write(nint document, IReadOnlyList<OutlineItem> tree, int pageCount)
	{
		if (document == IntPtr.Zero)
		{
			throw new ArgumentException("文档已关闭。", "document");
		}
		List<(OutlineItem Item, int Parent)> flat = new List<(OutlineItem, int)>();
		long payloadBytes = 0L;
		HashSet<OutlineItem> visited = new HashSet<OutlineItem>(ReferenceEqualityComparer.Instance);
		Visit(tree, -1, 0);
		nint[] array = new nint[flat.Count];
		int[] array2 = new int[flat.Count];
		int[] array3 = new int[flat.Count];
		for (int i = 0; i < flat.Count; i++)
		{
			(OutlineItem Item, int Parent) tuple = flat[i];
			OutlineItem item = tuple.Item;
			int item2 = tuple.Parent;
			byte[] array4 = item.Payload?.Data;
			if ((array4 != null && array4.Length == 0) || (array4 != null && array4.Length > 33554432))
			{
				throw new IOException("书签原始对象数据无效。");
			}
			array[i] = PdfiumNative.FPDFBookmark_CreateFromPayload(document, array4, (uint)(array4?.Length ?? 0), item.Title, item.Page);
			if (array[i] == IntPtr.Zero)
			{
				throw new IOException("书签“" + item.Title + "”的目标或共享对象已失效，未保存文档。");
			}
			array2[i] = item2;
			array3[i] = (item.IsOpen ? 1 : 0);
		}
		BookmarkRootPayload bookmarkRootPayload = flat.Select(((OutlineItem Item, int Parent) x) => x.Item.RootPayload).FirstOrDefault((BookmarkRootPayload x) => x != null);
		nint num = IntPtr.Zero;
		if (bookmarkRootPayload != null)
		{
			if (payloadBytes + bookmarkRootPayload.Data.Length > 67108864)
			{
				throw new IOException("书签对象数据总量超过 64 MiB。");
			}
			num = PdfiumNative.FPDFBookmark_CreateRootFromPayload(document, bookmarkRootPayload.Data, (uint)bookmarkRootPayload.Data.Length);
			if (num == IntPtr.Zero)
			{
				throw new IOException("书签根共享对象已失效，未保存文档。");
			}
		}
		if (PdfiumNative.FPDFBookmark_CommitTree(document, array, array2, array3, flat.Count, num) == 0)
		{
			throw new IOException("书签结构提交失败，未保存文档。");
		}
		void Visit(IEnumerable<OutlineItem> nodes, int parent, int depth)
		{
			foreach (OutlineItem node in nodes)
			{
				if (depth > 128)
				{
					throw new IOException("书签层级超过 128 层。");
				}
				if (!visited.Add(node) || flat.Count >= 10000)
				{
					throw new IOException("书签树存在重复节点、循环或超过 10000 项。");
				}
				if (node.Title.Contains('\0'))
				{
					throw new IOException("书签标题含无效字符。");
				}
				if (node.Payload == null && (node.Page < -1 || node.Page >= pageCount))
				{
					throw new IOException("新书签目标页面无效。");
				}
				payloadBytes += node.Payload?.Data.Length ?? 0;
				if (payloadBytes > 67108864)
				{
					throw new IOException("书签对象数据总量超过 64 MiB。");
				}
				int count = flat.Count;
				flat.Add((node, parent));
				Visit(node.Children, count, depth + 1);
			}
		}
	}
}
