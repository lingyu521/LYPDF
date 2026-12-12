using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PdfViewer.Services.Cad;

public static class CadConversionErrors
{
	private static readonly IReadOnlyDictionary<string, string> Messages = new Dictionary<string, string>(StringComparer.Ordinal)
	{
		["cancelled"] = "CAD conversion was cancelled. The PDF source was not modified.",
		["invalid_job"] = "The CAD worker request is invalid or exceeds the request budget. Use matching LYPDF components.",
		["invalid_options"] = "The selected CAD pages, scale, format or export options are invalid. Check the export settings.",
		["entity_limit"] = "The selected pages exceed the CAD entity/geometry budget (default: 1,000,000 entities). Export fewer pages in separate batches; the PDF source was not modified.",
		["image_budget"] = "The selected pages exceed the CAD image-memory or image-dimension budget (default: 256 MiB decoded images). Export fewer pages in separate batches.",
		["complexity_limit"] = "The PDF structure exceeds the safe CAD conversion complexity. Select fewer or simpler pages; no incomplete drawing was published.",
		["incomplete_content"] = "Some PDF content could not be converted completely. No incomplete drawing was published; try a smaller page range or a simplified PDF copy.",
		["hidden_layer_content"] = "Special content on a hidden PDF layer cannot be converted completely. Show the required layers first, or export only the currently visible layers; no incomplete drawing was published.",
		["pattern_content"] = "The selected PDF pages contain Pattern color resources that cannot be converted reliably to CAD in this version. Prepare a simplified PDF copy or select pages without this fill; no drawing with substituted placeholder colors was published.",
		["unsupported_content"] = "This PDF structure or conversion mode is not supported by the current CAD converter. Try a compatible PDF copy; the original remains unchanged.",
		["input_missing"] = "The immutable input PDF snapshot is missing. Restart the export from the original document.",
		["component_missing"] = "The CAD conversion component or a required native dependency is missing. Reinstall the complete matching LYPDF distribution.",
		["component_start_failed"] = "The isolated CAD conversion process could not start. Check the complete installation and local execution permissions.",
		["output_exists"] = "The CAD, report or image-asset destination already exists. Choose a different output name; existing files will not be overwritten.",
		["output_directory_missing"] = "The selected CAD output directory does not exist. Create or choose an existing directory.",
		["output_io"] = "The CAD output could not be written. Check directory permissions, available space and file locks; the PDF source was not modified.",
		["access_denied"] = "Access to the CAD input or output was denied. Check local file and directory permissions.",
		["memory_budget"] = "The CAD conversion process ran out of available memory. Export fewer pages in separate batches.",
		["native_failure"] = "The PDF/CAD engine could not complete this conversion. Try fewer pages or another PDF copy; the PDF source was not modified.",
		["worker_start_timeout"] = "The isolated CAD worker did not start reporting in time. Retry the export.",
		["worker_idle_timeout"] = "The isolated CAD worker stopped reporting progress. Retry with fewer pages.",
		["worker_total_timeout"] = "The CAD job exceeded its total run time. Export fewer pages in batches.",
		["worker_exit_timeout"] = "The isolated CAD worker failed to exit cleanly. Retry the export.",
		["worker_protocol"] = "The CAD conversion components returned an incompatible or incomplete response. Use a complete matching LYPDF installation.",
		["conversion_failed"] = "CAD conversion could not be completed. Try a smaller page range; the PDF source was not modified."
	};

	public static string Normalize(string? code)
	{
		if (code == null || !Messages.ContainsKey(code))
		{
			return "conversion_failed";
		}
		return code;
	}

	public static string MessageFor(string? code)
	{
		return Messages[Normalize(code)];
	}

	public static string Classify(Exception error, bool conversionStarted = true)
	{
		List<Exception> list = new List<Exception>();
		Exception ex = error;
		while (ex != null && list.Count < 8)
		{
			list.Add(ex);
			ex = ex.InnerException;
		}
		foreach (Exception item in list)
		{
			if (item is CadConversionException ex2)
			{
				return ex2.Code;
			}
			string message = item.Message;
			if (Starts("CAD_ENTITY_BUDGET_EXCEEDED") || Starts("CAD entity count exceeds the configured limit") || Starts("PDF geometry exceeds the CAD conversion budget"))
			{
				return "entity_limit";
			}
			if (Starts("CAD_IMAGE_BUDGET_EXCEEDED") || Starts("CAD raster image memory exceeds the configured limit") || Starts("CAD raster fallback exceeds the image-memory budget") || Starts("CAD raster fallback exceeds the retained image-memory budget") || Starts("CAD raster fallback dimensions exceed the safety budget"))
			{
				return "image_budget";
			}
			if (Starts("CAD_INCOMPLETE_CONTENT") || Starts("CAD_WRITER_REJECTED_ENTITY") || Starts("CAD_PATH_WITHOUT_MOVE") || Starts("CAD_ANNOTATION_APPEARANCE_FLATTEN_FAILED") || Starts("Incomplete PDF cubic curve"))
			{
				return "incomplete_content";
			}
			if (Starts("CAD raster fallback cannot preserve hidden PDF layer content"))
			{
				return "hidden_layer_content";
			}
			if (Starts("CAD_PATTERN_COLOR_NOT_SUPPORTED"))
			{
				return "pattern_content";
			}
			if (Starts("CAD_OUTPUT_EXISTS"))
			{
				return "output_exists";
			}
			if (Starts("CAD_TEXT_OUTLINES_NOT_AVAILABLE") || Starts("Text outlines are not available") || Starts("CAD_NO_PAGES") || Starts("CAD_OUTPUT_EXTENSION_MISMATCH") || Starts("CAD_OUTPUT_EQUALS_SOURCE"))
			{
				return "invalid_options";
			}
			if (Starts("PDF form nesting exceeds") || Starts("PDF Form nesting exceeds") || Starts("PDF page tree exceeds CAD safety limits") || Starts("PDF dictionary nesting exceeds CAD safety limits") || Starts("PDF dash array exceeds CAD limits") || Starts("PDF clip-path count exceeds the CAD safety budget") || Starts("PDF clip geometry exceeds the cumulative CAD safety budget") || Starts("Private clip-rule stream exceeds the read budget") || Starts("Invalid or oversized PDF path") || Starts("Invalid or oversized PDF clip") || Starts("Unable to inspect the native PDF clipping operators") || Starts("Clipped PDF curve exceeds the conversion point budget"))
			{
				return "complexity_limit";
			}
			if (Starts("CAD_PAGE_LOAD_FAILED") || Starts("CAD_ANNOTATION_CONTENT_FAILED") || Starts("Unable to load PDF") || Starts("Invalid PDF") || Starts("Unable to read PDF") || Starts("Unable to read a PDF") || Starts("无法打开 PDF 文件（PDFium 错误码") || Starts("该 PDF 文件中没有可渲染的页面") || Starts("Unable to allocate the CAD raster fallback bitmap") || Starts("Unable to restore the isolated PDF snapshot"))
			{
				return "native_failure";
			}
			bool Starts(string value)
			{
				return message.StartsWith(value, StringComparison.Ordinal);
			}
		}
		if (list.Any((Exception ex3) => ex3 is OperationCanceledException))
		{
			return "cancelled";
		}
		if (list.Any((Exception ex3) => (ex3 is DllNotFoundException || ex3 is EntryPointNotFoundException || ex3 is BadImageFormatException)))
		{
			return "component_missing";
		}
		if (list.Any((Exception ex3) => ex3 is FileNotFoundException))
		{
			return "input_missing";
		}
		if (list.Any((Exception ex3) => ex3 is DirectoryNotFoundException))
		{
			return "output_directory_missing";
		}
		if (list.Any((Exception ex3) => ex3 is UnauthorizedAccessException))
		{
			return "access_denied";
		}
		if (list.Any((Exception ex3) => ex3 is OutOfMemoryException))
		{
			return "memory_budget";
		}
		if (!conversionStarted)
		{
			return "invalid_job";
		}
		if (list.Any((Exception ex3) => (ex3 is ArgumentException || ex3 is JsonException)))
		{
			return "invalid_options";
		}
		if (list.Any((Exception ex3) => ex3 is NotSupportedException))
		{
			return "unsupported_content";
		}
		if (list.Any((Exception ex3) => (ex3 is SEHException || ex3 is AccessViolationException)))
		{
			return "native_failure";
		}
		if (list.Any((Exception ex3) => (ex3 is IOException || ex3 is ExternalException)))
		{
			return "output_io";
		}
		return "conversion_failed";
	}
}
