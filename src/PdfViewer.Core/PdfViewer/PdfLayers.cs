using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace PdfViewer;

public static partial class PdfLayers
{
	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int LayerMergeProgress(int objects, nint state);

	private const string Dll = "pdfium.dll";

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_GetCount(nint doc);

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_GetOrder(nint doc, [Out] int[] indices, [Out] int[] depths, int count);

	[DllImport("pdfium.dll")]
	private static extern uint FPDFLayer_GetInfo(nint doc, int position, out int index, out int depth, out int flags, [Out] byte[]? buffer, uint size);

	[DllImport("pdfium.dll", CharSet = CharSet.Unicode)]
	private static extern int FPDFLayer_Edit(nint doc, int index, int kind, int value, [MarshalAs(UnmanagedType.LPWStr)] string? name);

	[DllImport("pdfium.dll")]
	private static extern uint FPDFLayer_ExportState(nint doc, [Out] byte[]? buffer, uint size);

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_RestoreState(nint doc, byte[] buffer, uint size);

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_ObjectMatches(nint doc, nint obj, int[] indices, int count);

	[DllImport("pdfium.dll")]
	internal static extern int FPDFLayer_RewriteFormIsolated(nint obj);

	[DllImport("pdfium.dll")]
	internal static extern int FPDFLayer_IsolateImage(nint doc, nint obj);

	[DllImport("pdfium.dll", CharSet = CharSet.Unicode)]
	private static extern int FPDFLayer_AddDefinition(nint doc, [MarshalAs(UnmanagedType.LPWStr)] string name, int parent, int visible, int locked);

	internal static bool Matches(PdfDocument doc, nint obj, int[] indices)
	{
		return FPDFLayer_ObjectMatches(doc.DocPtr, obj, indices, indices.Length) != 0;
	}

	public static string ExportDefinitions(PdfDocument doc)
	{
		PdfLayerDefinitions pdfLayerDefinitions = new PdfLayerDefinitions();
		Stack<int> stack = new Stack<int>();
		foreach (PdfLayer item in Read(doc))
		{
			while (stack.Count > 0 && stack.Peek() >= item.Depth)
			{
				stack.Pop();
			}
			pdfLayerDefinitions.Layers.Add(new PdfLayerDefinition(item.Name, stack.Count, item.Visible, item.Locked));
			stack.Push(item.Depth);
		}
		return JsonSerializer.Serialize(pdfLayerDefinitions, new JsonSerializerOptions
		{
			WriteIndented = true
		});
	}

	public static void ImportDefinitions(PdfDocument doc, PdfLayerDefinitions definitions)
	{
		definitions.Validate();
		if (Read(doc).Count + definitions.Layers.Count > 10000)
		{
			throw new IOException("导入后图层数量不能超过 10000。");
		}
		List<int> list = new List<int>();
		foreach (PdfLayerDefinition layer in definitions.Layers)
		{
			int parent = ((layer.Depth == 0) ? (-1) : list[layer.Depth - 1]);
			int num = FPDFLayer_AddDefinition(doc.DocPtr, layer.Name, parent, layer.Visible ? 1 : 0, layer.Locked ? 1 : 0);
			if (num < 0)
			{
				throw new IOException("创建图层定义失败。");
			}
			if (list.Count > layer.Depth)
			{
				list.RemoveRange(layer.Depth, list.Count - layer.Depth);
			}
			list.Add(num);
		}
		doc.InvalidatePageHandle();
	}

	public static List<PdfLayer> Read(PdfDocument doc)
	{
		ObjectDisposedException.ThrowIf(doc.IsDisposed, doc);
		List<PdfLayer> list = new List<PdfLayer>();
		int num = FPDFLayer_GetCount(doc.DocPtr);
		int[] array = new int[num];
		int[] array2 = new int[num];
		if (num > 0 && FPDFLayer_GetOrder(doc.DocPtr, array, array2, num) != num)
		{
			throw new IOException("读取图层顺序失败。");
		}
		for (int i = 0; i < num; i++)
		{
			uint num2 = FPDFLayer_GetInfo(doc.DocPtr, array[i], out var index, out var depth, out var flags, null, 0u);
			if (num2 == 0 || num2 > 131072)
			{
				throw new IOException("图层名称或字典无效。");
			}
			byte[] array3 = new byte[num2];
			if (FPDFLayer_GetInfo(doc.DocPtr, array[i], out index, out depth, out flags, array3, num2) != num2)
			{
				throw new IOException("读取图层失败。");
			}
			list.Add(new PdfLayer(index, array2[i], Encoding.Unicode.GetString(array3).TrimEnd('\0'), (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0));
		}
		return list;
	}

	public static byte[] Capture(PdfDocument doc)
	{
		uint num = FPDFLayer_ExportState(doc.DocPtr, null, 0u);
		if (num == 0 || num > 33554432)
		{
			throw new IOException("无法建立图层状态快照。");
		}
		byte[] array = new byte[num];
		if (FPDFLayer_ExportState(doc.DocPtr, array, num) != num)
		{
			throw new IOException("读取图层状态失败。");
		}
		return array;
	}

	public static void Edit(PdfDocument doc, int index, PdfLayerEdit edit, bool value = false, string? name = null)
	{
		if (edit == PdfLayerEdit.Name && (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 1024))
		{
			throw new ArgumentException("图层名称须为 1–1024 个字符。");
		}
		if (FPDFLayer_Edit(doc.DocPtr, index, (int)edit, value ? 1 : 0, name?.Trim()) == 0)
		{
			throw new IOException("图层已锁定、互斥组受限，或当前自动显隐规则暂不支持编辑。");
		}
		doc.InvalidatePageHandle();
	}

	public static void Restore(PdfDocument doc, byte[] data)
	{
		if (FPDFLayer_RestoreState(doc.DocPtr, data, (uint)data.Length) == 0)
		{
			throw new IOException("图层状态与当前文档不匹配。");
		}
		doc.InvalidatePageHandle();
	}

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_PrepareDelete(nint document, int[] indices, int count);

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_DeletePageObjects(nint document, nint page, int[] indices, int count, int apply);

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_ClassifyDeleteAnnotation(nint document, nint page, int annotation, int[] indices, int count);

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_CommitDeleteDefinitions(nint document, int[] indices, int count);

	private static void CheckDeletion(int code)
	{
		if (code >= 0)
		{
			return;
		}
		throw new IOException(code switch
		{
			-2 => "选中的图层已锁定，请先解锁。", 
			-3 => "内容同时关联选中和未选图层，无法安全删除，请调整图层选择。", 
			-4 => "图层内容包含当前无法安全重写的对象，已停止删除。", 
			_ => "图层对象或内容关联无效，已停止删除。", 
		});
	}

	private static string AnnotationName(nint annotation)
	{
		uint num = PdfiumNative.FPDFAnnot_GetStringValue(annotation, "NM", IntPtr.Zero, 0u);
		if (num <= 2)
		{
			return "";
		}
		if (num > 1048576)
		{
			throw new IOException("批注标识超过读取上限。");
		}
		checked
		{
			nint num2 = Marshal.AllocHGlobal((int)num);
			try
			{
				if (PdfiumNative.FPDFAnnot_GetStringValue(annotation, "NM", num2, num) != num)
				{
					throw new IOException("读取批注标识失败。");
				}
				return Marshal.PtrToStringUni(num2, unchecked(checked((int)num) / 2) - 1) ?? "";
			}
			finally
			{
				Marshal.FreeHGlobal(num2);
			}
		}
	}

	public static PdfLayerDeletionResult Delete(PdfDocument doc, int[] indices, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null)
	{
		ObjectDisposedException.ThrowIf(doc.IsDisposed, doc);
		if (doc.HasSignatures)
		{
			throw new SignedDocumentProtectedException();
		}
		int[] array = indices.Distinct().Order().ToArray();
		if (array.Length == 0)
		{
			throw new ArgumentException("请先选择要删除的图层。", "indices");
		}
		CheckDeletion(FPDFLayer_PrepareDelete(doc.DocPtr, array, array.Length));
		List<int>[] array2 = new List<int>[doc.PageCount];
		int[] array3 = new int[doc.PageCount];
		var removedByPage = new Dictionary<int, HashSet<string>>();
		int arg = checked(doc.PageCount * 2);
		int num = 0;
		progress?.Invoke(0, arg);
		for (int i = 0; i < doc.PageCount; i++)
		{
			cancellation.ThrowIfCancellationRequested();
			nint page = doc.OpenPage(i);
			try
			{
				array3[i] = FPDFLayer_DeletePageObjects(doc.DocPtr, page, array, array.Length, 0);
				CheckDeletion(array3[i]);
				array2[i] = new List<int>();
				for (int j = 0; j < PdfiumNative.FPDFPage_GetAnnotCount(page); j++)
				{
					int num2 = FPDFLayer_ClassifyDeleteAnnotation(doc.DocPtr, page, j, array, array.Length);
					CheckDeletion(num2);
					if (num2 != 1)
					{
						continue;
					}
					nint num3 = PdfiumNative.FPDFPage_GetAnnot(page, j);
					try
					{
						if (PdfiumNative.FPDFAnnot_GetSubtype(num3) == 20)
						{
							throw new IOException("图层包含交互表单或签名域，无法安全删除。");
						}
						string text = AnnotationName(num3);
						if (!string.IsNullOrEmpty(text))
						{
							if (!removedByPage.TryGetValue(i, out var names))
								removedByPage.Add(i, names = new(StringComparer.Ordinal));
							names.Add(text);
						}
					}
					finally
					{
						PdfiumNative.FPDFPage_CloseAnnot(num3);
					}
					array2[i].Add(j);
				}
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page);
			}
			progress?.Invoke(++num, arg);
		}
		int num4 = 0;
		int num5 = 0;
		for (int k = 0; k < doc.PageCount; k++)
		{
			cancellation.ThrowIfCancellationRequested();
			nint page2 = doc.OpenPage(k);
			try
			{
				int num6 = FPDFLayer_DeletePageObjects(doc.DocPtr, page2, array, array.Length, 1);
				CheckDeletion(num6);
				if (num6 != array3[k])
				{
					throw new IOException("图层内容在删除前发生变化，已停止操作。");
				}
				foreach (int item in array2[k].AsEnumerable().Reverse())
				{
					if (PdfiumNative.FPDFPage_RemoveAnnot(page2, item) == 0)
					{
						throw new IOException("删除图层批注失败。");
					}
				}
				if (num6 > 0 && PdfiumNative.FPDFPage_GenerateContent(page2) == 0)
				{
					throw new IOException("保存图层内容删除失败。");
				}
				if (num6 > 0 || array2[k].Count > 0)
				{
					num4++;
				}
				num5 += num6 + array2[k].Count;
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page2);
			}
			progress?.Invoke(++num, arg);
		}
		cancellation.ThrowIfCancellationRequested();
		int num7 = FPDFLayer_CommitDeleteDefinitions(doc.DocPtr, array, array.Length);
		CheckDeletion(num7);
		if (num7 != array.Length)
		{
			throw new IOException("删除图层定义失败。");
		}
		doc.InvalidatePageHandle();
		return new PdfLayerDeletionResult(num7, num4, num5, removedByPage);
	}

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_AssignMarks(nint document, nint page, int firstObjectIndex);

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_CopyAnnotationMembership(nint page, int sourceIndex, int destinationIndex);

	public static void CopyAnnotationMembership(nint page, int sourceIndex, int destinationIndex)
	{
		if (page == IntPtr.Zero)
		{
			throw new ArgumentException("Invalid PDF page handle.");
		}
		ArgumentOutOfRangeException.ThrowIfNegative(sourceIndex, "sourceIndex");
		ArgumentOutOfRangeException.ThrowIfNegative(destinationIndex, "destinationIndex");
		if (FPDFLayer_CopyAnnotationMembership(page, sourceIndex, destinationIndex) == 0)
		{
			throw new IOException("无法保留批注的图层关联。");
		}
	}

	public static void AssignToMarkLayer(nint document, nint page, int firstObjectIndex)
	{
		if (document == IntPtr.Zero || page == IntPtr.Zero)
		{
			throw new ArgumentException("Invalid PDF document/page handle.");
		}
		ArgumentOutOfRangeException.ThrowIfNegative(firstObjectIndex, "firstObjectIndex");
		string message;
		switch (FPDFLayer_AssignMarks(document, page, firstObjectIndex))
		{
		case 1:
			return;
		case -1:
			message = "存在多个同名 LY-Marks 图层，无法确定批注扁平化目标。";
			break;
		case -2:
			message = "LY-Marks 图层已锁定，请先解锁后再扁平化。";
			break;
		default:
			message = "无法将扁平化批注关联到 LY-Marks 图层。";
			break;
		}
		throw new IOException(message);
	}

	[DllImport("pdfium.dll")]
	private static extern int FPDFLayer_Merge(nint document, int[] indices, int count, int target, [MarshalAs(UnmanagedType.LPWStr)] string? name, int nameLength, LayerMergeProgress progress, nint state, out int targetResult, out int references);

	public static PdfLayerMergeResult Merge(PdfDocument doc, int[] selected, int? targetIndex, string? newName, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null)
	{
		ObjectDisposedException.ThrowIf(doc.IsDisposed, doc);
		if (doc.HasSignatures)
		{
			throw new SignedDocumentProtectedException();
		}
		cancellation.ThrowIfCancellationRequested();
		int[] array = selected.Distinct().Order().ToArray();
		if (array.Length < 2)
		{
			throw new ArgumentException("请至少选择两个需要合并的图层。");
		}
		if (targetIndex.HasValue && !array.Contains(targetIndex.Value))
		{
			throw new ArgumentException("目标图层必须是选中的图层。");
		}
		if (!targetIndex.HasValue && (string.IsNullOrWhiteSpace(newName) || newName.Length > 1024 || newName.Contains('\0')))
		{
			throw new ArgumentException("请输入有效的新目标图层名称。");
		}
		string text = (targetIndex.HasValue ? Read(doc).Single((PdfLayer layer) => layer.Index == targetIndex.Value).Name : newName);
		Exception callbackError = null;
		LayerMergeProgress layerMergeProgress = (int objects, nint _) =>
		{
			try
			{
				progress?.Invoke(objects, 0);
				return (!cancellation.IsCancellationRequested) ? 1 : 0;
			}
			catch (Exception ex)
			{
				callbackError = ex;
				return 0;
			}
		};
		int num = FPDFLayer_Merge(doc.DocPtr, array, array.Length, targetIndex ?? (-1), targetIndex.HasValue ? null : text, (!targetIndex.HasValue) ? text.Length : 0, layerMergeProgress, IntPtr.Zero, out var targetResult, out var references);
		GC.KeepAlive(layerMergeProgress);
		if (callbackError != null)
		{
			throw callbackError;
		}
		cancellation.ThrowIfCancellationRequested();
		if (num == 1)
		{
			doc.InvalidatePageHandle();
			return new PdfLayerMergeResult(array.Length, references, targetResult, text);
		}
		throw new IOException(num switch
		{
			-2 => "选中的图层已锁定，请先解锁。",
			-3 => "新目标图层名称为空或已经存在，请使用其他名称。",
			-4 => "图层引用图超过安全处理范围或包含无法安全合并的结构，已停止合并。",
			-5 => "图层合并已取消。",
			_ => "图层或配置无效，无法安全合并。"
		});
	}
}
