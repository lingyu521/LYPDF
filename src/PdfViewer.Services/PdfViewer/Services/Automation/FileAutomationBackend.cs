using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Annotations;
using PdfViewer.Automation;
using PdfViewer.Cad;
using PdfViewer.Drawings;
using PdfViewer.Ocr;
using PdfViewer.Services.Annotations;
using PdfViewer.Services.Cad;
using PdfViewer.Services.Drawings;
using PdfViewer.Services.Ocr;
using PdfViewer.Services.Signatures;

namespace PdfViewer.Services.Automation;

public sealed partial class FileAutomationBackend : IAutomationBackend, IDisposable, IAsyncDisposable
{
	private sealed class CadJobProgress(Action<CadProgress> callback) : IProgress<CadProgress>
	{
		public void Report(CadProgress value)
		{
			callback(value);
		}
	}

	private sealed class DocumentEntry
	{
		public required string Id;

		public required string Owner;

		public required string DisplayName;

		public required string Sha256;

		public required string AuthorizationFingerprint;

		public required byte[] Bytes;

		public string? SourcePath;

		public long Revision;

		public int PageCount;

		public int SignatureCount;

		public JsonElement Pages;

		public bool Closed;
	}

	private sealed class NativeLease : IDisposable
	{
		private int _done;

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _done, 1) == 0)
			{
				PdfiumGate.Instance.Release();
			}
		}
	}

	private sealed record SourceManifest(string SourceId, string Path, long Length, string Sha256);

	private sealed record FieldEvidence(string RawText, string Value, string Source, double? MinimumConfidence, bool NeedsReview, string[] Warnings, PdfRect? Region = null, string? ModelVersion = null);

	private sealed record DrawingRow(string SourceId, string FileName, int PageCount, int RecognitionPage, FieldEvidence DrawingNumber, FieldEvidence DrawingTitle, string BookmarkTitle, bool NeedsReview, string[] Warnings, bool UserCorrected = false, DrawingPageInfo? Information = null, bool SinglePage = false);

	private sealed class DrawingPlan
	{
		public required string Id;

		public required string Owner;

		public required string OutputPath;

		public required string Hash;

		public required string TitleFormat;

		public required string SortBy;

		public required SourceManifest[] Sources;

		public required DrawingRow[] Rows;

		public required JsonElement Template;

		public DateTime CreatedUtc = DateTime.UtcNow;

		public DateTime ExpiresUtc = DateTime.UtcNow.AddHours(2.0);

		public bool Committed;

		public string? CheckpointPath;
	}

	private sealed record EditingStep(string Type, JsonElement Input, int[] Pages, WatermarkOptions? Watermark = null, HeaderFooterOptions? HeaderFooter = null, string? ImagePath = null);

	private sealed record ResolvedEditingStep(EditingStep Step, PdfContentObject Object);

	private sealed class EditingOutputBudget(Stream inner, long maximum) : Stream
	{
		public bool Exceeded { get; private set; }

		public override bool CanRead => false;

		public override bool CanSeek => false;

		public override bool CanWrite => true;

		public override long Length => inner.Length;

		public override long Position
		{
			get
			{
				return inner.Position;
			}
			set
			{
				throw new NotSupportedException();
			}
		}

		public override void Flush()
		{
			inner.Flush();
		}

		public override int Read(byte[] buffer, int offset, int count)
		{
			throw new NotSupportedException();
		}

		public override long Seek(long offset, SeekOrigin origin)
		{
			throw new NotSupportedException();
		}

		public override void SetLength(long value)
		{
			throw new NotSupportedException();
		}

		public override void Write(byte[] buffer, int offset, int count)
		{
			if (inner.Position + count > maximum)
			{
				Exceeded = true;
				throw new IOException("Edited PDF output budget exceeded.");
			}
			inner.Write(buffer, offset, count);
		}

		public override void Write(ReadOnlySpan<byte> buffer)
		{
			if (inner.Position + buffer.Length > maximum)
			{
				Exceeded = true;
				throw new IOException("Edited PDF output budget exceeded.");
			}
			inner.Write(buffer);
		}
	}

	private sealed class Job
	{
		public required string Id;

		public required string Owner;

		public required string ClientScope;

		public required string AuthorizationFingerprint;

		public required CancellationTokenSource Cancellation;

		public Task? Task;

		public string State = "queued";

		public string Stage = "排队中";

		public double Progress;

		public JsonElement? Result;

		public DrawingRenameDraft? RenameDraft;

		public object? Error;

		public DateTime CreatedUtc = DateTime.UtcNow;

		public bool Committed;

		public string Tool = "";

		public string RequestHash = "";

		public string? JournalPath;

		public string? CheckpointPath;

		public string? PersistenceWarning;

		public string[] PlannedOutputPaths = Array.Empty<string>();

		public DateTime LastPersistUtc;
	}

	private const long MaxFileBytes = 134217728L;

	private const long MaxSessionBytes = 536870912L;

	private readonly object _sync = new object();

	private readonly Dictionary<string, DocumentEntry> _documents = new Dictionary<string, DocumentEntry>(StringComparer.Ordinal);

	private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();

	private readonly Dictionary<string, CancellationTokenSource> _scopeCancellations = new Dictionary<string, CancellationTokenSource>(StringComparer.Ordinal);

	private readonly Func<OcrService>? _ocrFactory;

	private readonly Func<AutomationGrant>? _grantProvider;

	private readonly string? _stateDirectory;

	private int _activeCalls;

	private long _retainedJobBytes;

	private TaskCompletionSource _callsDrained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

	private OcrService? _ocr;

	private bool _ownsOcr;

	private bool _disposed;

	private DrawingTemplateStore? _drawingTemplateStore;

	private DrawingInfoService? _drawingInfoService;

	private readonly Dictionary<string, DrawingPlan> _plans = new Dictionary<string, DrawingPlan>(StringComparer.Ordinal);

	private const string EditingCoordinates = "unrotatedMediaBoxTopLeftPt";

	private readonly Dictionary<string, Job> _jobs = new Dictionary<string, Job>(StringComparer.Ordinal);

	private readonly Dictionary<string, (string Hash, string JobId)> _operations = new Dictionary<string, (string, string)>(StringComparer.Ordinal);

	private readonly SemaphoreSlim _jobQueue = new SemaphoreSlim(1, 1);

	private readonly SemaphoreSlim _signatureVerificationSlots = new SemaphoreSlim(1, 1);

	private DrawingTemplateStore DrawingTemplates => _drawingTemplateStore ?? (_drawingTemplateStore = new DrawingTemplateStore());

	private JsonElement ExportCad(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		EditingProperties(args, "documentId", "expectedRevision", "outputPath", "operationId", "pages", "format", "version", "scale", "arrangement", "columns", "pageGapMm", "ignoreLineWeights", "pageBlocks", "visibleOnly", "textAsOutlines");
		RequireEditingRevision(args);
		DocumentEntry entry = GetDocument(args, context);
		int[] pages = Pages(args, entry.PageCount).Distinct().ToArray();
		if (pages.Length > 500)
		{
			throw Error("resource_limit", "CAD export is limited to 500 selected pages per job.");
		}
		string text = OptionalString(args, "format", "dwg");
		CadExportFormat cadExportFormat;
		if (!(text == "dwg"))
		{
			if (!(text == "dxf"))
			{
				throw Error("invalid_arguments", "format must be dwg or dxf.");
			}
			cadExportFormat = CadExportFormat.Dxf;
		}
		else
		{
			cadExportFormat = CadExportFormat.Dwg;
		}
		CadExportFormat format = cadExportFormat;
		text = OptionalString(args, "version", "2018");
		CadDrawingVersion cadDrawingVersion;
		if (!(text == "2013"))
		{
			if (!(text == "2018"))
			{
				throw Error("invalid_arguments", "version must be 2013 or 2018.");
			}
			cadDrawingVersion = CadDrawingVersion.R2018;
		}
		else
		{
			cadDrawingVersion = CadDrawingVersion.R2013;
		}
		CadDrawingVersion version = cadDrawingVersion;
		CadArrangement arrangement = OptionalString(args, "arrangement", "grid") switch
		{
			"grid" => CadArrangement.Grid, 
			"horizontal" => CadArrangement.Horizontal, 
			"vertical" => CadArrangement.Vertical, 
			_ => throw Error("invalid_arguments", "arrangement must be grid, horizontal or vertical."), 
		};
		CadExportOptions options = new CadExportOptions
		{
			Pages = pages,
			Format = format,
			Version = version,
			Arrangement = arrangement,
			Scale = EditingNumber(args, "scale", 1.0, 1E-06, 1000000.0),
			Columns = Integer(args, "columns", 0, 0, 10000),
			PageGapMm = EditingNumber(args, "pageGapMm", 20.0, 0.0, 100000.0),
			IgnoreLineWeights = Boolean(args, "ignoreLineWeights", fallback: true),
			PageBlocks = Boolean(args, "pageBlocks", fallback: true),
			VisibleOnly = Boolean(args, "visibleOnly", fallback: false),
			TextAsOutlines = Boolean(args, "textAsOutlines", fallback: false),
			MaxEntities = 1000000,
			MaxImageBytes = 268435456L
		};
		if (options.TextAsOutlines)
		{
			throw Error("unsupported_option", "Text-to-outline CAD export is not supported in this version; textAsOutlines must be false.");
		}
		string output = Policy(context).ResolveOutputFile(String(args, "outputPath"));
		string value = ((format == CadExportFormat.Dwg) ? ".dwg" : ".dxf");
		if (!Path.GetExtension(output).Equals(value, StringComparison.OrdinalIgnoreCase))
		{
			throw Error("invalid_arguments", "outputPath extension must match format.");
		}
		string parent = Path.GetDirectoryName(output);
		string report = Path.ChangeExtension(output, ".cad-report.json");
		string assets = Path.Combine(parent, Path.GetFileNameWithoutExtension(output) + "_assets");
		Policy(context).ResolveOutputFile(report);
		Policy(context).ResolveOutputFile(assets);
		CadConversionWorkerClient client = new CadConversionWorkerClient();
		try
		{
			client.ResolveWorkerExecutable();
		}
		catch (CadConversionException ex)
		{
			throw Error(ex.Code, ex.Message);
		}
		return StartJob("lypdf_export_cad", args, context, ct, async (Job job, CancellationToken token) =>
		{
			string privateDirectory = Path.Combine(parent, ".lypdf-cad-job-" + Guid.NewGuid().ToString("N"));
			string stagedOutput = Path.Combine(privateDirectory, Path.GetFileName(output));
			List<string> published = new List<string>();
			using (Policy(context).PinOutputDirectory(output))
			{
				try
				{
					EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
					token.ThrowIfCancellationRequested();
					Directory.CreateDirectory(privateDirectory);
					string snapshot = Path.Combine(privateDirectory, "snapshot.pdf");
					using (FileStream stream = Policy(context).CreateOutputFile(snapshot))
					{
						await stream.WriteAsync(entry.Bytes, token);
						await stream.FlushAsync(token);
					}
					lock (_sync)
					{
						job.PlannedOutputPaths = new string[3] { output, report, assets };
					}
					PersistJob(job);
					CadExportResult cadExportResult = await client.ExportAsync(snapshot, stagedOutput, options, new CadJobProgress((CadProgress cadProgress) =>
					{
						Progress(job, "CAD: " + cadProgress.Stage, Math.Clamp((double)cadProgress.CompletedPages / (double)Math.Max(1, cadProgress.TotalPages) * 0.85, 0.0, 0.9));
					}), token);
					token.ThrowIfCancellationRequested();
					EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
					Progress(job, "Publishing CAD document and conversion report", 0.95);
					string[] files = cadExportResult.Files;
					for (int num = 0; num < files.Length; num++)
					{
						string text2 = AutomationPathPolicy.ValidatePath(files[num]);
						if (!text2.StartsWith(privateDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
						{
							throw Error("invalid_artifact", "A CAD artifact escaped its owned staging directory.");
						}
						if ((File.GetAttributes(text2) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
						{
							throw Error("invalid_artifact", "CAD artifacts must be regular files.");
						}
					}
					EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
					string stagedAssets = cadExportResult.AssetDirectory;
					if (stagedAssets != null)
					{
						using (Policy(context).PinOutputDirectory(assets))
						{
							Directory.Move(stagedAssets, assets);
							published.AddRange(from p in cadExportResult.Files
								where p.StartsWith(stagedAssets + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
								select Path.Combine(assets, Path.GetRelativePath(stagedAssets, p)));
							RecordPartial();
						}
					}
					EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
					Policy(context).CommitNewOutput(cadExportResult.ReportPath, report);
					published.Add(report);
					RecordPartial();
					EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
					Policy(context).CommitNewOutput(stagedOutput, output);
					published.Add(output);
					lock (_sync)
					{
						job.Committed = true;
					}
					CadExportResult cadExportResult2 = cadExportResult with
					{
						OutputPath = output,
						ReportPath = report,
						AssetDirectory = ((cadExportResult.AssetDirectory == null) ? null : assets),
						Files = cadExportResult.Files.Select(Relocate).ToArray()
					};
					return AutomationJson.Serialize(new
					{
						documentId = entry.Id,
						documentRevision = entry.Revision,
						sourceUnchanged = true,
						modelSpaceOnly = true,
						modelUnit = "millimetre",
						scale = options.Scale,
						pageCount = pages.Length,
						partial = false,
						artifact = Artifact(output, (format == CadExportFormat.Dwg) ? "image/vnd.dwg" : "image/vnd.dxf"),
						report = Artifact(report, "application/json"),
						conversion = cadExportResult2,
						files = cadExportResult2.Files.Select((string p) =>
						{
							string path = p;
							string mime = (p.Equals(report, StringComparison.OrdinalIgnoreCase) ? "application/json" : ((!p.Equals(output, StringComparison.OrdinalIgnoreCase)) ? "image/png" : ((format == CadExportFormat.Dwg) ? "image/vnd.dwg" : "image/vnd.dxf")));
							return Artifact(path, mime);
						}).ToArray(),
						warnings = new string[1] { "CAD is a derived editable copy. PDF certificate signatures and original CAD design semantics are not retained. Assets, report and drawing are separate files; keep the bundle together. Missing-font substitutions and unsupported PDF effects are listed in the conversion report." }
					});
				}
				catch (CadConversionException ex2)
				{
					throw Error(ex2.Code, ex2.Message);
				}
				finally
				{
					RemoveCadJobDirectory(privateDirectory, parent);
				}
			}
			void RecordPartial()
			{
				lock (_sync)
				{
					job.Result = AutomationJson.Serialize(new
					{
						sourceUnchanged = true,
						partial = true,
						outputPath = output,
						outputPaths = published.ToArray(),
						cadDocumentCommitted = false,
						warning = "Some bundle files were published. Do not repeat with a new operationId without inspecting these files."
					});
				}
				PersistJob(job, required: false);
			}
			string Relocate(string file)
			{
				return Path.Combine(parent, Path.GetRelativePath(privateDirectory, file));
			}
		}, requiresOperationId: true, entry);
	}

	private static void RemoveCadJobDirectory(string directory, string parent)
	{
		directory = Path.GetFullPath(directory);
		parent = Path.GetFullPath(parent);
		if (!Path.GetDirectoryName(directory).Equals(parent, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(directory).StartsWith(".lypdf-cad-job-", StringComparison.Ordinal) || !Directory.Exists(directory))
		{
			return;
		}
		try
		{
			if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
			{
				Directory.Delete(directory, recursive: false);
			}
			else
			{
				Remove(directory);
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
		static void Remove(string current)
		{
			foreach (string item in Directory.EnumerateFileSystemEntries(current))
			{
				FileAttributes attributes = File.GetAttributes(item);
				if ((attributes & FileAttributes.Directory) == 0)
				{
					File.Delete(item);
				}
				else if ((attributes & FileAttributes.ReparsePoint) != 0)
				{
					Directory.Delete(item, recursive: false);
				}
				else
				{
					Remove(item);
				}
			}
			Directory.Delete(current, recursive: false);
		}
	}

	public FileAutomationBackend(OcrService? ocrService = null, Func<OcrService>? ocrFactory = null, Func<AutomationGrant>? grantProvider = null, string? stateDirectory = null, DrawingTemplateStore? drawingTemplateStore = null)
	{
		_ocr = ocrService;
		_ocrFactory = ocrFactory;
		_grantProvider = grantProvider;
		_drawingTemplateStore = drawingTemplateStore;
		if (stateDirectory != null)
		{
			stateDirectory = AutomationPathPolicy.ValidatePath(stateDirectory);
			Directory.CreateDirectory(stateDirectory);
			_stateDirectory = AutomationPathPolicy.ValidateRoot(stateDirectory);
		}
	}

	public async Task<JsonElement> InvokeAsync(string toolName, JsonElement arguments, AutomationCallContext context, CancellationToken cancellationToken)
	{
		CancellationToken cancellationToken2;
		string authorization;
		lock (_sync)
		{
			Check(context, cancellationToken);
			cancellationToken2 = ScopeToken(context.ClientScope);
			authorization = AuthorizationFingerprint(context);
			_activeCalls++;
		}
		using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token, cancellationToken2);
		cancellationToken = linked.Token;
		try
		{
			if (arguments.ValueKind != JsonValueKind.Object)
			{
				throw Error("invalid_arguments", "工具参数必须为 JSON 对象。");
			}
			bool flag;
			switch (toolName)
			{
			case "lypdf_export_images":
			case "lypdf_export_raster_pdf":
			case "lypdf_export_edited_pdf":
			case "lypdf_export_cad":
			case "lypdf_prepare_drawing_package":
			case "lypdf_commit_drawing_package":
			case "lypdf_prepare_drawing_rename":
			case "lypdf_commit_drawing_rename":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				JsonElement? jsonElement = TryReplay(toolName, arguments, context);
				if (jsonElement.HasValue)
				{
					return jsonElement.GetValueOrDefault();
				}
			}
			JsonElement jsonElement2;
			switch (toolName)
			{
			case "lypdf_get_app_status":
				jsonElement2 = AppStatus(context);
				break;
			case "lypdf_list_documents":
				jsonElement2 = ListDocuments(context);
				break;
			case "lypdf_open_document":
				jsonElement2 = await OpenDocumentAsync(arguments, context, cancellationToken);
				break;
			case "lypdf_get_document_info":
				jsonElement2 = DocumentInfo(GetDocument(arguments, context));
				break;
			case "lypdf_verify_signatures":
				jsonElement2 = await VerifySignaturesAsync(arguments, context, cancellationToken);
				break;
			case "lypdf_list_drawing_templates":
				jsonElement2 = ListDrawingTemplates(arguments);
				break;
			case "lypdf_extract_drawing_info":
				jsonElement2 = await ExtractDrawingInfoAsync(arguments, context, cancellationToken);
				break;
			case "lypdf_navigate_view":
				throw Error("unsupported_mode", "后台文件模式没有阅读视图；请连接正在运行的 LYPDF 会话。");
			case "lypdf_extract_text":
				jsonElement2 = await ExtractTextAsync(arguments, context, cancellationToken);
				break;
			case "lypdf_search_text":
				jsonElement2 = await SearchTextAsync(arguments, context, cancellationToken);
				break;
			case "lypdf_render_page":
				jsonElement2 = await RenderPageAsync(arguments, context, cancellationToken);
				break;
			case "lypdf_export_images":
				jsonElement2 = ExportImages(arguments, context, cancellationToken);
				break;
			case "lypdf_export_raster_pdf":
				jsonElement2 = ExportRasterPdf(arguments, context, cancellationToken);
				break;
			case "lypdf_list_page_objects":
				jsonElement2 = await ListPageObjectsAsync(arguments, context, cancellationToken);
				break;
			case "lypdf_export_edited_pdf":
				jsonElement2 = ExportEditedPdf(arguments, context, cancellationToken);
				break;
			case "lypdf_export_cad":
				jsonElement2 = ExportCad(arguments, context, cancellationToken);
				break;
			case "lypdf_get_job":
				jsonElement2 = GetJob(arguments, context);
				break;
			case "lypdf_cancel_job":
				jsonElement2 = CancelJob(arguments, context);
				break;
			case "lypdf_list_drawing_sources":
			case "lypdf_list_workspace_files":
				jsonElement2 = await ListDrawingSourcesAsync(arguments, context, cancellationToken);
				break;
			case "lypdf_prepare_drawing_package":
				jsonElement2 = PrepareDrawingPackage(arguments, context, cancellationToken);
				break;
			case "lypdf_preview_drawing_package":
			case "lypdf_get_drawing_package_preview":
				jsonElement2 = PreviewDrawingPackage(arguments, context);
				break;
			case "lypdf_commit_drawing_package":
				jsonElement2 = CommitDrawingPackage(arguments, context, cancellationToken);
				break;
			case "lypdf_prepare_drawing_rename":
				jsonElement2 = PrepareDrawingRename(arguments, context, cancellationToken);
				break;
			case "lypdf_commit_drawing_rename":
				jsonElement2 = CommitDrawingRename(arguments, context, cancellationToken);
				break;
			default:
				throw Error("unknown_tool", "当前后端不支持该工具。");
			}
			JsonElement result = jsonElement2;
			cancellationToken.ThrowIfCancellationRequested();
			if (authorization != AuthorizationFingerprint(context))
			{
				throw Error("authorization_changed", "执行期间授权范围已变化，结果已丢弃。");
			}
			return result;
		}
		finally
		{
			lock (_sync)
			{
				if (--_activeCalls == 0 && _disposed)
				{
					_callsDrained.TrySetResult();
				}
			}
		}
	}

	public async Task<JsonElement> RegisterSnapshotAsync(byte[] pdfBytes, string displayName, string? sourcePath, long sourceRevision, AutomationCallContext context, CancellationToken cancellationToken = default(CancellationToken))
	{
		lock (_sync)
		{
			Check(context, cancellationToken);
			_activeCalls++;
		}
		CancellationToken cancellationToken2;
		lock (_sync)
		{
			cancellationToken2 = ScopeToken(context.ClientScope);
		}
		using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token, cancellationToken2);
		try
		{
			return await RegisterSnapshotCoreAsync(pdfBytes, displayName, sourcePath, sourceRevision, context, linked.Token);
		}
		finally
		{
			lock (_sync)
			{
				if (--_activeCalls == 0 && _disposed)
				{
					_callsDrained.TrySetResult();
				}
			}
		}
	}

	private async Task<JsonElement> RegisterSnapshotCoreAsync(byte[] pdfBytes, string displayName, string? sourcePath, long sourceRevision, AutomationCallContext context, CancellationToken cancellationToken)
	{
		Check(context, cancellationToken);
		long num = pdfBytes.LongLength;
		if ((num < 1 || num > 134217728))
		{
			throw Error("resource_limit", "单个文档快照需为 1 字节至 128 MiB。");
		}
		byte[] bytes = (byte[])pdfBytes.Clone();
		string id = Guid.NewGuid().ToString("N");
		int pageCount;
		int signatureCount;
		JsonElement pages;
		using (await EnterNativeAsync(cancellationToken))
		{
			Check(context, cancellationToken);
			PdfDocument doc = new PdfDocument(bytes);
			try
			{
				pageCount = doc.PageCount;
				signatureCount = doc.SignatureCount;
				if (pageCount > 10000)
				{
					throw Error("resource_limit", "单份自动化文档最多 10000 页。");
				}
				pages = AutomationJson.Serialize(Enumerable.Range(0, pageCount).Select((int p) =>
				{
					OcrPageFrame ocrPageFrame = OcrPdfRenderer.Frame(doc, p);
					return new
					{
						page = p + 1,
						pageLabel = doc.GetPageLabel(p),
						widthPt = ocrPageFrame.CropPage.DisplayWidth,
						heightPt = ocrPageFrame.CropPage.DisplayHeight,
						rotation = ocrPageFrame.Rotation * 90,
						pageFrameId = FrameId(id, sourceRevision, p),
						coordinateSpace = "displayCropTopLeftPt"
					};
				}).ToArray());
			}
			finally
			{
				if (doc != null)
				{
					((IDisposable)doc).Dispose();
				}
			}
		}
		DocumentEntry documentEntry = new DocumentEntry
		{
			Id = id,
			Owner = Owner(context),
			DisplayName = displayName,
			SourcePath = sourcePath,
			Revision = sourceRevision,
			Bytes = bytes,
			PageCount = pageCount,
			SignatureCount = signatureCount,
			Pages = pages,
			Sha256 = Hash(bytes),
			AuthorizationFingerprint = AuthorizationFingerprint(context)
		};
		lock (_sync)
		{
			Check(context, cancellationToken);
			if (_documents.Count >= 32 || _documents.Values.Sum((DocumentEntry d) => d.Bytes.LongLength) + bytes.LongLength + _retainedJobBytes > 536870912)
			{
				throw Error("resource_limit", "后台快照达到上限（32 份或 512 MiB），请关闭不用的自动化会话。");
			}
			_documents.Add(id, documentEntry);
		}
		return DocumentInfo(documentEntry);
	}

	public Task CloseDocumentAsync(string documentId, AutomationCallContext context, CancellationToken cancellationToken = default(CancellationToken))
	{
		Check(context, cancellationToken);
		lock (_sync)
		{
			if (_documents.TryGetValue(documentId, out DocumentEntry value) && value.Owner == Owner(context))
			{
				value.Closed = true;
				_documents.Remove(documentId);
			}
		}
		return Task.CompletedTask;
	}

	private JsonElement AppStatus(AutomationCallContext context)
	{
		return AutomationJson.Serialize(new
		{
			mode = "backgroundFiles",
			contractVersion = 1,
			processId = Environment.ProcessId,
			capabilities = new string[10] { "file_batch", "drawing_package", "drawing_rename", "drawing_templates", "drawing_information", "export", "page_objects", "edited_pdf_copy", "signature_verification", "cad_export" },
			signatureVerification = new
			{
				defaultMode = "offline",
				onlineScope = "crlOcspOnly",
				installsCertificates = false,
				defaultMaxSignatures = 32,
				maxSignatures = 256,
				maxTimeoutSeconds = 60,
				maxNetworkTimeoutSeconds = 15
			},
			allowsCreateOutputs = context.Grant.AllowCreateOutputs,
			supportsLiveView = false,
			limits = new
			{
				maxFileMiB = 128,
				maxSessionMiB = 512,
				maxDrawingSources = 100,
				maxDrawingPages = 500
			},
			scope = "授权文件副本；不包含其他 LYPDF 实例中未保存的修改"
		});
	}

	private JsonElement ListDocuments(AutomationCallContext context)
	{
		lock (_sync)
		{
			return AutomationJson.Serialize(new
			{
				documents = _documents.Values.Where((DocumentEntry d) => d.Owner == Owner(context) && !d.Closed && CanReadDocument(d, context)).Select(DocumentInfo).ToArray()
			});
		}
	}

	private static JsonElement DocumentInfo(DocumentEntry entry)
	{
		return AutomationJson.Serialize(new
		{
			documentId = entry.Id,
			documentRevision = entry.Revision,
			sourceRevision = entry.Revision,
			displayName = entry.DisplayName,
			sourcePath = entry.SourcePath,
			sourceKind = "immutableSnapshot",
			sha256 = entry.Sha256,
			pageCount = entry.PageCount,
			pages = entry.Pages,
			includesUnsavedChanges = false,
			certificateSignatures = new
			{
				count = entry.SignatureCount,
				originalProtected = (entry.SignatureCount > 0),
				validationStatus = "notValidated",
				editedPdfExportAllowed = (entry.SignatureCount == 0)
			},
			warnings = ((entry.SignatureCount <= 0) ? Array.Empty<string>() : new string[1] { "Certificate-signed originals are protected against editing and rewriting. Rendered image/raster outputs are derived copies and do not retain verifiable PDF certificate signatures." })
		});
	}

	private async Task<JsonElement> OpenDocumentAsync(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		AutomationPathPolicy automationPathPolicy = Policy(context);
		string path = automationPathPolicy.ResolveInputFile(String(args, "path"));
		if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
		{
			throw Error("invalid_arguments", "仅支持打开 PDF 文件。");
		}
		return await RegisterSnapshotAsync(await ReadSourceAsync(path, automationPathPolicy, ct), Path.GetFileName(path), path, 1L, context, ct);
	}

	private DocumentEntry GetDocument(JsonElement args, AutomationCallContext context)
	{
		string key = String(args, "documentId");
		lock (_sync)
		{
			if (!_documents.TryGetValue(key, out DocumentEntry value) || value.Owner != Owner(context) || value.Closed)
			{
				throw Error("document_not_found", "文档 ID 已失效或不属于当前连接。");
			}
			if (args.TryGetProperty("expectedRevision", out var value2) && value2.GetInt64() != value.Revision)
			{
				throw Error("revision_conflict", "文档修订号不匹配，请重新获取快照。");
			}
			EnsureDocumentAuthorized(value, context);
			return value;
		}
	}

	private async Task<T> WithDocumentAsync<T>(DocumentEntry entry, Func<PdfDocument, T> action, CancellationToken ct, bool retainedSnapshot = false)
	{
		using (await EnterNativeAsync(ct))
		{
			ct.ThrowIfCancellationRequested();
			lock (_sync)
			{
				if (_disposed || (!retainedSnapshot && (entry.Closed || !_documents.TryGetValue(entry.Id, out DocumentEntry value) || value != entry)))
				{
					throw Error("document_closed", "等待原生引擎期间文档已关闭。");
				}
			}
			using PdfDocument arg = new PdfDocument(entry.Bytes);
			return action(arg);
		}
	}

	private async Task<JsonElement> ExtractTextAsync(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		DocumentEntry entry = GetDocument(args, context);
		int page = Page(args, entry);
		int limit = Integer(args, "maxCharacters", 16000, 1, 32768);
		int offset = Integer(args, "offset", 0, 0, 10000000);
		string text = OptionalString(args, "strategy", "nativeOnly");
		bool flag;
		switch (text)
		{
		case "nativeOnly":
		case "preferNative":
		case "forceOcr":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			throw Error("invalid_arguments", "strategy 无效。");
		}
		PdfRect? displayRegion = OptionalRect(args, "region");
		ValidateFrame(args, entry, page);
		FieldEvidence fieldEvidence = await ExtractFieldAsync(entry.Bytes, page, displayRegion, text, singleLine: false, ct);
		EnsureDocumentAuthorized(entry, context);
		string rawText = fieldEvidence.RawText;
		return AutomationJson.Serialize(new
		{
			documentId = entry.Id,
			documentRevision = entry.Revision,
			page = page + 1,
			pageFrameId = FrameId(entry.Id, entry.Revision, page),
			coordinateSpace = "displayCropTopLeftPt",
			text = ((offset >= rawText.Length) ? "" : rawText.Substring(offset, Math.Min(limit, rawText.Length - offset))),
			totalCharacters = rawText.Length,
			offset = offset,
			truncated = (offset + limit < rawText.Length),
			nextOffset = ((offset + limit < rawText.Length) ? new int?(offset + limit) : ((int?)null)),
			source = fieldEvidence.Source,
			needsReview = fieldEvidence.NeedsReview,
			warnings = fieldEvidence.Warnings
		});
	}

	private async Task<JsonElement> SearchTextAsync(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		DocumentEntry entry = GetDocument(args, context);
		string query = String(args, "query");
		if (query.Length > AutomationProtocol.MaximumSearchQueryUtf16)
		{
			throw Error("invalid_arguments", $"搜索文字最多 {AutomationProtocol.MaximumSearchQueryUtf16} 个 UTF-16 代码单元。");
		}
		int max = Integer(args, "maxResults", 50, 1, 200);
		int skip = Integer(args, "offset", 0, 0, 100000);
		int[] array = Pages(args, entry.PageCount);
		bool matchCase = Boolean(args, "matchCase", fallback: false);
		List<object> hits = new List<object>();
		int seen = 0;
		bool more = false;
		int[] array2 = array;
		foreach (int p in array2)
		{
			string text = await WithDocumentAsync(entry, (PdfDocument d) => d.GetText(p), ct);
			int num = 0;
			while (num < text.Length && (num = text.IndexOf(query, num, matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) >= 0)
			{
				ct.ThrowIfCancellationRequested();
				if (seen++ >= skip)
				{
					if (hits.Count == max)
					{
						more = true;
						break;
					}
					int num2 = Math.Max(0, num - 60);
					int num3 = Math.Min(text.Length, num + query.Length + 60);
					int page = p + 1;
					int characterOffset = num;
					int length = query.Length;
					int num4 = num2;
					hits.Add(new
					{
						page = page,
						characterOffset = characterOffset,
						length = length,
						snippet = text.Substring(num4, num3 - num4),
						pageFrameId = FrameId(entry.Id, entry.Revision, p)
					});
				}
				num += query.Length;
			}
			if (more)
			{
				break;
			}
		}
		EnsureDocumentAuthorized(entry, context);
		return AutomationJson.Serialize(new
		{
			documentId = entry.Id,
			documentRevision = entry.Revision,
			matches = hits,
			offset = skip,
			nextOffset = (more ? new int?(skip + hits.Count) : ((int?)null)),
			source = "nativeText",
			warnings = new string[1] { "搜索不自动运行 OCR；扫描图请先提取指定区域。" }
		});
	}

	private async Task<JsonElement> RenderPageAsync(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		DocumentEntry entry = GetDocument(args, context);
		int page = Page(args, entry);
		ValidateFrame(args, entry, page);
		int max = Integer(args, "maxDimension", 1600, 128, 2048);
		(byte[], int, int, PdfRect) tuple = await WithDocumentAsync(entry, (PdfDocument d) =>
		{
			OcrPageFrame ocrPageFrame = OcrPdfRenderer.Frame(d, page);
			PdfRect r = OptionalRect(args, "region") ?? new PdfRect(0.0, 0.0, ocrPageFrame.CropPage.DisplayWidth, ocrPageFrame.CropPage.DisplayHeight);
			ValidateDisplayRect(r, ocrPageFrame);
			double num = (double)max / Math.Max(r.Width, r.Height);
			int num2;
			int num3;
			double num4;
			double num5;
			checked
			{
				num2 = (int)Math.Ceiling(ocrPageFrame.CropPage.DisplayWidth * num);
				num3 = (int)Math.Ceiling(ocrPageFrame.CropPage.DisplayHeight * num);
				num4 = (double)num2 / ocrPageFrame.CropPage.DisplayWidth;
				num5 = (double)num3 / ocrPageFrame.CropPage.DisplayHeight;
			}
			int num6 = (int)Math.Floor(r.X * num4);
			int num7 = (int)Math.Floor(r.Y * num5);
			int num8 = Math.Max(1, Math.Min(num2 - num6, (int)Math.Ceiling((r.X + r.Width) * num4) - num6));
			int num9 = Math.Max(1, Math.Min(num3 - num7, (int)Math.Ceiling((r.Y + r.Height) * num5) - num7));
			if ((long)num8 * (long)num9 > 4200000)
			{
				throw Error("resource_limit", "预览区域超过像素上限。");
			}
			nint page2 = d.OpenPage(page);
			try
			{
				return (Pixels: RasterExport.RenderBlock(page2, new RasterPagePlan(page, num2, num3, ocrPageFrame.CropPage.DisplayWidth, ocrPageFrame.CropPage.DisplayHeight), num6, num7, num8, num9, RasterColor.Color, 0, d), Width: num8, Height: num9, Region: new PdfRect((double)num6 / num4, (double)num7 / num5, (double)num8 / num4, (double)num9 / num5));
			}
			finally
			{
				d.ClosePage(page2);
			}
		}, ct);
		byte[] array = AutomationPng.Encode(tuple.Item1, tuple.Item2, tuple.Item3);
		EnsureDocumentAuthorized(entry, context);
		if (array.Length > 2097152)
		{
			throw Error("resource_limit", "预览编码超过 2 MiB，请减小 maxDimension 或区域。");
		}
		string text = null;
		if (args.TryGetProperty("outputPath", out var value) && value.ValueKind == JsonValueKind.String)
		{
			AutomationPathPolicy automationPathPolicy = Policy(context);
			text = automationPathPolicy.ResolveOutputFile(value.GetString());
			string text2 = text + "." + Guid.NewGuid().ToString("N") + ".lypdf-tmp";
			try
			{
				using (FileStream fileStream = automationPathPolicy.CreateOutputFile(text2))
				{
					fileStream.Write(array);
					fileStream.Flush(flushToDisk: true);
				}
				ct.ThrowIfCancellationRequested();
				Policy(context).CommitNewOutput(text2, text);
			}
			finally
			{
				DeleteStage(text2);
			}
		}
		return AutomationJson.Serialize(new
		{
			documentId = entry.Id,
			documentRevision = entry.Revision,
			page = page + 1,
			pageFrameId = FrameId(entry.Id, entry.Revision, page),
			coordinateSpace = "displayCropTopLeftPt",
			width = tuple.Item2,
			height = tuple.Item3,
			region = RectDto(tuple.Item4),
			mimeType = "image/png",
			base64 = ((text == null) ? Convert.ToBase64String(array) : null),
			outputPath = text,
			pixelToPage = new
			{
				scaleX = tuple.Item4.Width / (double)tuple.Item2,
				scaleY = tuple.Item4.Height / (double)tuple.Item3,
				offsetX = tuple.Item4.X,
				offsetY = tuple.Item4.Y
			}
		});
	}

	private void ValidateFrame(JsonElement args, DocumentEntry entry, int page)
	{
		if (args.TryGetProperty("pageFrameId", out var value) && value.GetString() != FrameId(entry.Id, entry.Revision, page))
		{
			throw Error("frame_conflict", "区域坐标来自不同页面或文档修订。");
		}
	}

	private static string FrameId(string document, long revision, int page)
	{
		return $"{document}:{revision}:{page + 1}";
	}

	private static object RectDto(PdfRect r)
	{
		return new
		{
			x = r.X,
			y = r.Y,
			width = r.Width,
			height = r.Height
		};
	}

	private static void ValidateDisplayRect(PdfRect r, OcrPageFrame frame)
	{
		OcrPdfRenderer.ValidateRegion(r);
		if (r.X < 0.0 || r.Y < 0.0 || r.X + r.Width > frame.CropPage.DisplayWidth + 0.01 || r.Y + r.Height > frame.CropPage.DisplayHeight + 0.01)
		{
			throw Error("invalid_region", "区域超出显示 CropBox，坐标单位为 pt、左上为原点。");
		}
	}

	private static int Page(JsonElement args, DocumentEntry entry)
	{
		int num = Integer(args, "page", 1, 1, entry.PageCount);
		if (args.TryGetProperty("pageNumber", out var value))
		{
			int num2 = Integer(args, "pageNumber", 1, 1, entry.PageCount);
			if (args.TryGetProperty("page", out value) && num2 != num)
			{
				throw Error("invalid_arguments", "page 与 pageNumber 冲突。");
			}
			num = num2;
		}
		return num - 1;
	}

	private static int[] Pages(JsonElement args, int count)
	{
		if (!args.TryGetProperty("pages", out var value))
		{
			return Enumerable.Range(0, count).ToArray();
		}
		if (value.ValueKind == JsonValueKind.String)
		{
			return PdfAssembly.ParsePages(value.GetString(), count);
		}
		if (value.ValueKind != JsonValueKind.Array)
		{
			throw Error("invalid_arguments", "pages 需为页范围字符串或从 1 开始的页码数组。");
		}
		int[] array = (from p in value.EnumerateArray()
			select p.GetInt32() - 1).ToArray();
		int num = array.Length;
		bool flag = ((num < 1 || num > 10000));
		if (flag || array.Any((int p) => p < 0 || p >= count))
		{
			throw Error("invalid_arguments", "页范围无效。");
		}
		return array;
	}

	private static async Task<byte[]> ReadSourceAsync(string path, AutomationPathPolicy policy, CancellationToken ct)
	{
		using FileStream input = policy.OpenInputFile(path);
		long length = input.Length;
		if ((length < 1 || length > 134217728))
		{
			throw Error("resource_limit", "输入文件为空或超过单文件 128 MiB 上限。");
		}
		byte[] bytes = new byte[checked((int)input.Length)];
		await input.ReadExactlyAsync(bytes, ct);
		return bytes;
	}

	private static string Hash(byte[] bytes)
	{
		return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
	}

	private static string Owner(AutomationCallContext context)
	{
		return context.PrincipalId + "\n" + context.ClientScope;
	}

	private void Check(AutomationCallContext context, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (!context.Grant.Enabled)
		{
			throw Error("access_denied", "智能体接入未启用。");
		}
		if (_grantProvider != null && !_grantProvider().Enabled)
		{
			throw Error("access_denied", "智能体授权已经撤回。");
		}
	}

	private AutomationPathPolicy Policy(AutomationCallContext context)
	{
		return new AutomationPathPolicy(_grantProvider?.Invoke() ?? context.Grant);
	}

	private string AuthorizationFingerprint(AutomationCallContext context)
	{
		return Hash(Encoding.UTF8.GetBytes(CanonicalJson(AutomationJson.Serialize(new
		{
			Enabled = context.Grant.Enabled,
			contextRoots = context.Grant.WorkspaceRoots,
			contextOutputs = context.Grant.OutputRoots,
			AllowCreateOutputs = context.Grant.AllowCreateOutputs,
			currentGrant = (_grantProvider?.Invoke() ?? context.Grant)
		}))));
	}

	private CancellationToken ScopeToken(string scope)
	{
		if (!_scopeCancellations.TryGetValue(scope, out CancellationTokenSource value))
		{
			_scopeCancellations.Add(scope, value = new CancellationTokenSource());
		}
		return value.Token;
	}

	private void EnsureDocumentAuthorized(DocumentEntry entry, AutomationCallContext context, bool retainedSnapshot = false)
	{
		Check(context, CancellationToken.None);
		if (entry.Closed && !retainedSnapshot)
		{
			throw Error("document_closed", "自动化文档已关闭。");
		}
		string sourcePath = entry.SourcePath;
		if (sourcePath != null)
		{
			new AutomationPathPolicy(context.Grant).ResolveInputFile(sourcePath);
			Policy(context).ResolveInputFile(sourcePath);
		}
		else if (entry.AuthorizationFingerprint != AuthorizationFingerprint(context))
		{
			throw Error("access_denied", "无来源路径的内部快照授权范围已改变，请重新注册快照。");
		}
	}

	private bool CanReadDocument(DocumentEntry entry, AutomationCallContext context)
	{
		try
		{
			EnsureDocumentAuthorized(entry, context);
			return true;
		}
		catch (AutomationException)
		{
			return false;
		}
	}

	private static AutomationException Error(string code, string message)
	{
		return new AutomationException(code, message);
	}

	private static string String(JsonElement args, string name)
	{
		if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
		{
			throw Error("invalid_arguments", "缺少字符串参数 " + name + "。");
		}
		return value.GetString();
	}

	private static string OptionalString(JsonElement args, string name, string fallback)
	{
		if (!args.TryGetProperty(name, out var _))
		{
			return fallback;
		}
		return String(args, name);
	}

	private static int Integer(JsonElement args, string name, int fallback, int min, int max)
	{
		int num;
		if (args.TryGetProperty(name, out var value) && value.TryGetInt32(out var value2))
		{
			num = value2;
		}
		else
		{
			num = (args.TryGetProperty(name, out var _) ? int.MinValue : fallback);
		}
		if (num < min || num > max)
		{
			throw Error("invalid_arguments", $"{name} 必须介于 {min} 与 {max}。");
		}
		return num;
	}

	private static bool Boolean(JsonElement args, string name, bool fallback)
	{
		if (!args.TryGetProperty(name, out var value))
		{
			return fallback;
		}
		JsonValueKind valueKind = value.ValueKind;
		if (valueKind - 5 > JsonValueKind.Object)
		{
			throw Error("invalid_arguments", name + " 必须为布尔值。");
		}
		return value.GetBoolean();
	}

	private static PdfRect? OptionalRect(JsonElement args, string name)
	{
		if (!args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
		{
			return null;
		}
		if (v.ValueKind != JsonValueKind.Object)
		{
			throw Error("invalid_arguments", name + " 必须为矩形对象。");
		}
		PdfRect pdfRect = new PdfRect(Number("x"), Number("y"), Number("width"), Number("height"));
		OcrPdfRenderer.ValidateRegion(pdfRect);
		return pdfRect;
		double Number(string n)
		{
			if (!v.TryGetProperty(n, out var value) || !value.TryGetDouble(out var value2) || !double.IsFinite(value2))
			{
				throw Error("invalid_arguments", name + "." + n + " 必须为有限数。");
			}
			return value2;
		}
	}

	private static async Task<IDisposable> EnterNativeAsync(CancellationToken ct)
	{
		await PdfiumGate.Instance.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		return new NativeLease();
	}

	public async ValueTask DisposeAsync()
	{
		Task[] source;
		Task task;
		lock (_sync)
		{
			if (_disposed)
			{
				return;
			}
			_disposed = true;
			_shutdown.Cancel();
			foreach (DocumentEntry value in _documents.Values)
			{
				value.Closed = true;
			}
			_documents.Clear();
			source = _jobs.Values.Select((Job j) => j.Task ?? Task.CompletedTask).ToArray();
			if (_activeCalls == 0)
			{
				_callsDrained.TrySetResult();
			}
			task = _callsDrained.Task;
		}
		try
		{
			await Task.WhenAll(source.Append(task)).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException)
		{
		}
		if (_ownsOcr)
		{
			_ocr?.Dispose();
		}
		foreach (Job value2 in _jobs.Values)
		{
			value2.Cancellation.Dispose();
		}
		foreach (CancellationTokenSource value3 in _scopeCancellations.Values)
		{
			value3.Dispose();
		}
		_jobQueue.Dispose();
		_shutdown.Dispose();
	}

	public void Dispose()
	{
		DisposeAsync().AsTask().GetAwaiter().GetResult();
	}

	private static JsonElement? DrawingInformationDto(DrawingPageInfo? value)
	{
		if (!(value == null))
		{
			return JsonSerializer.SerializeToElement(value, DrawingTemplateStore.JsonOptions);
		}
		return null;
	}

	private static DrawingRow CorrectDrawingInformation(DrawingRow row, JsonElement change, string number, string title, string format, JsonElement frozenTemplate)
	{
		DrawingPageInfo information = row.Information;
		Dictionary<string, string> values = new Dictionary<string, string>
		{
			["drawingNumber"] = number,
			["drawingTitle"] = title
		};
		if (change.TryGetProperty("fields", out var value))
		{
			if (value.ValueKind != JsonValueKind.Object)
			{
				throw Error("invalid_arguments", "fields must be an object of named drawing values.");
			}
			foreach (JsonProperty field in value.EnumerateObject())
			{
				if (!information.Fields.Any((DrawingFieldValue f) => f.Key == field.Name) || field.Value.ValueKind != JsonValueKind.String || field.Value.GetString().Length > 1024)
				{
					throw Error("invalid_arguments", "Unknown or oversized drawing correction field.");
				}
				values[field.Name] = field.Value.GetString();
			}
		}
		if (values["drawingNumber"] != number || values["drawingTitle"] != title)
		{
			throw Error("conflicting_arguments", "fields values conflict with drawingNumber/drawingTitle.");
		}
		DrawingInfoTemplate definition = frozenTemplate.GetProperty("savedDefinition").Deserialize<DrawingInfoTemplate>(DrawingTemplateStore.JsonOptions);
		foreach (DrawingInfoField item in definition.Fields.Where((DrawingInfoField f) => values.ContainsKey(f.Key)))
		{
			string text = values[item.Key];
			if (item.Required && string.IsNullOrWhiteSpace(text))
			{
				throw Error("invalid_arguments", "A required drawing field cannot be empty: " + item.Key);
			}
			if (text.Length > 0 && item.Pattern.Length > 0 && !Regex.IsMatch(text, item.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50L)))
			{
				throw Error("invalid_arguments", "Corrected drawing field does not match the template rule: " + item.Key);
			}
		}
		DrawingFieldValue[] array = information.Fields.Select((DrawingFieldValue f) => (!values.TryGetValue(f.Key, out string value2)) ? f : f with
		{
			Value = value2,
			NeedsReview = false,
			Warnings = ["userCorrected"]
		}).ToArray();
		DrawingRevisionCheck revisionHistory = information.RevisionHistory;
		DrawingRevisionCheck drawingRevisionCheck = (((object)revisionHistory != null) ? DrawingRevisionHistory.Compare(revisionHistory, array.FirstOrDefault((DrawingFieldValue f) => f.Key == (definition.RevisionHistory?.RevisionFieldKey ?? "revision"))?.Value ?? "") : null);
		bool needsReview = array.Any((DrawingFieldValue f) => f.NeedsReview) || (drawingRevisionCheck?.NeedsReview ?? false);
		DrawingPageInfo drawingPageInfo = information with
		{
			Fields = array,
			RevisionHistory = drawingRevisionCheck,
			NeedsReview = needsReview,
			BookmarkTitle = DrawingTemplateRules.Format(format, array.ToDictionary((DrawingFieldValue f) => f.Key, (DrawingFieldValue f) => f.Value), information.Page)
		};
		return row with
		{
			Information = drawingPageInfo,
			BookmarkTitle = drawingPageInfo.BookmarkTitle,
			NeedsReview = needsReview
		};
	}

	private JsonElement PrepareSavedDrawingPackage(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		args = args.Clone();
		AutomationPathPolicy policy = Policy(context);
		string output = policy.ResolveOutputFile(String(args, "outputPath"));
		RequirePdf(output);
		string[] paths = (from p in SourcePaths(args, policy, null)
			where !p.Equals(output, StringComparison.OrdinalIgnoreCase)
			select p).ToArray();
		if (paths.Length == 0)
		{
			throw Error("invalid_arguments", "No input PDFs were selected.");
		}
		JsonElement property = args.GetProperty("template");
		if (property.EnumerateObject().Any((JsonProperty p) =>
		{
			bool flag2;
			switch (p.Name)
			{
			case "templateId":
			case "templateRevision":
			case "strategy":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			return !flag2;
		}))
		{
			throw Error("conflicting_arguments", "Saved template mode accepts only templateId, templateRevision and strategy.");
		}
		DrawingInfoTemplate definition = ReadDrawingTemplate(String(property, "templateId"), Integer(property, "templateRevision", 0, 1, int.MaxValue));
		if (!definition.Fields.Any((DrawingInfoField f) => f.Key == "drawingNumber") || !definition.Fields.Any((DrawingInfoField f) => f.Key == "drawingTitle"))
		{
			throw Error("invalid_arguments", "Drawing packages require drawingNumber and drawingTitle fields.");
		}
		string pattern = OptionalString(args, "titleFormat", string.Join("-", from key in new string[3] { "drawingNumber", "revision", "drawingTitle" }
			where definition.Fields.Any((DrawingInfoField f) => f.Key == key)
			select "{" + key + "}"));
		DrawingTemplateRules.ValidateFormat(pattern, definition.Fields.Select((DrawingInfoField f) => f.Key));
		OcrStrategy mode = OptionalString(property, "strategy", "preferNative") switch
		{
			"preferNative" => OcrStrategy.PreferNative, 
			"nativeOnly" => OcrStrategy.NativeOnly, 
			"forceOcr" => OcrStrategy.ForceOcr, 
			_ => throw Error("invalid_arguments", "Unknown strategy."), 
		};
		string order = OptionalString(args, "sortBy", "fileName");
		bool flag;
		switch (order)
		{
		case "fileName":
		case "drawingNumber":
		case "input":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			throw Error("invalid_arguments", "Invalid drawing sort order.");
		}
		if (_drawingInfoService == null)
		{
			_drawingInfoService = new DrawingInfoService(() => GetOcr());
		}
		return StartJob("lypdf_prepare_drawing_package", args, context, ct, async (Job job, CancellationToken token) =>
		{
			List<SourceManifest> sources = new List<SourceManifest>();
			List<DrawingRow> rows = new List<DrawingRow>();
			long bytesTotal = 0L;
			string[] array = paths;
			foreach (string path in array)
			{
				token.ThrowIfCancellationRequested();
				byte[] bytes = await ReadSourceAsync(path, policy, token);
				bytesTotal += bytes.LongLength;
				if (bytesTotal > 536870912)
				{
					throw Error("resource_limit", "Drawing inputs exceed 512 MiB.");
				}
				string sourceHash = Hash(bytes);
				DrawingInfoReport drawingInfoReport = await _drawingInfoService.ExtractAsync(bytes, definition, null, mode, token).ConfigureAwait(continueOnCapturedContext: false);
				if (rows.Count + drawingInfoReport.Pages.Count > 500)
				{
					throw Error("resource_limit", "Drawing package exceeds 500 pages.");
				}
				foreach (DrawingPageInfo page2 in drawingInfoReport.Pages)
				{
					DrawingPageInfo page = page2;
					string sourceId = SourceId(path) + "p" + page.Page;
					sources.Add(new SourceManifest(sourceId, path, bytes.LongLength, sourceHash));
					string bookmarkTitle = DrawingTemplateRules.Format(pattern, page.Fields.ToDictionary((DrawingFieldValue f) => f.Key, (DrawingFieldValue f) => f.Value), page.Page);
					rows.Add(new DrawingRow(sourceId, Path.GetFileName(path), 1, page.Page, Evidence("drawingNumber"), Evidence("drawingTitle"), bookmarkTitle, page.NeedsReview, page.Warnings.ToArray(), UserCorrected: false, page, SinglePage: true));
					FieldEvidence Evidence(string key)
					{
						DrawingFieldValue drawingFieldValue = page.Fields.First((DrawingFieldValue f) => f.Key == key);
						return new FieldEvidence(drawingFieldValue.RawText, drawingFieldValue.Value, drawingFieldValue.Source, drawingFieldValue.Confidence, drawingFieldValue.NeedsReview, drawingFieldValue.Warnings.ToArray(), drawingFieldValue.DisplayRegion, drawingFieldValue.ModelVersion);
					}
				}
				Progress(job, "Recognizing saved drawing template", (double)rows.Count / 500.0);
			}
			if (order == "drawingNumber")
			{
				rows.Sort((DrawingRow a, DrawingRow b) => NaturalCompare(a.DrawingNumber.Value, b.DrawingNumber.Value));
			}
			MarkDuplicates(rows);
			JsonElement template = JsonSerializer.SerializeToElement(new
			{
				savedDefinition = definition,
				templateFingerprint = DrawingTemplateRules.Fingerprint(definition)
			}, DrawingTemplateStore.JsonOptions);
			DrawingPlan drawingPlan = new DrawingPlan
			{
				Id = Guid.NewGuid().ToString("N"),
				Owner = Owner(context),
				OutputPath = output,
				Hash = "",
				TitleFormat = pattern,
				SortBy = order,
				Sources = sources.ToArray(),
				Rows = rows.ToArray(),
				Template = template
			};
			drawingPlan.Hash = PlanHash(drawingPlan);
			JsonElement result = BoundedDrawingPlan(drawingPlan);
			SavePlanCheckpoint(drawingPlan, job);
			lock (_sync)
			{
				token.ThrowIfCancellationRequested();
				if (_plans.Count >= 32)
				{
					throw Error("resource_limit", "Too many drawing plans.");
				}
				_plans.Add(drawingPlan.Id, drawingPlan);
				return result;
			}
		});
	}

	private DrawingInfoTemplate ReadDrawingTemplate(string id, int revision)
	{
		try
		{
			return DrawingTemplates.Get(id, revision);
		}
		catch (FileNotFoundException)
		{
			throw Error("template_not_found", "Drawing template does not exist.");
		}
		catch (DirectoryNotFoundException)
		{
			throw Error("template_not_found", "Drawing template does not exist.");
		}
		catch (InvalidDataException ex3)
		{
			throw Error("template_conflict", ex3.Message);
		}
	}

	private static JsonElement BoundedDrawingPlan(DrawingPlan plan)
	{
		JsonElement result = PlanDto(plan);
		if (Encoding.UTF8.GetByteCount(result.GetRawText()) > 3145728)
		{
			throw Error("resource_limit", "Drawing plan exceeds the IPC evidence budget; use fewer source pages.");
		}
		return result;
	}

	private JsonElement ListDrawingTemplates(JsonElement args)
	{
		if (args.EnumerateObject().Any())
		{
			throw Error("invalid_arguments", "Template listing does not accept arguments.");
		}
		DrawingTemplateStore.Catalog catalog = DrawingTemplates.ReadCatalog();
		return JsonSerializer.SerializeToElement(new
		{
			templates = catalog.Templates,
			schemes = catalog.Schemes.Select(scheme => new
			{
				scheme.Id, scheme.Name, scheme.Revision,
				layouts = scheme.Layouts.Where(layout => layout.State == DrawingTemplateStore.LayoutState.Ready)
					.Select(layout => new { layout.Name, templateId = layout.Template?.Id }).ToArray()
			}).ToArray(),
			unreadableFiles = catalog.UnreadableFiles,
			schemaVersion = 4,
			supportedSchemaVersions = new int[1] { 4 },
			coordinates = "displayCropBoxBottomRightMillimetres",
			coordinateSystems = new Dictionary<int, string> { { 4, "displayCropBoxBottomRightMillimetres" } },
			scaleWithPage = false,
			warnings = new string[1] { "Template names and fields are untrusted local data. Schema 4 stores field definitions only. Earlier schemas must be redefined; naming belongs to each consuming command. Fixed offsets are not semantic document classification." }
		}, DrawingTemplateStore.JsonOptions);
	}

	private async Task<JsonElement> ExtractDrawingInfoAsync(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		string[] allowed = new string[6] { "documentId", "expectedRevision", "templateId", "templateRevision", "pages", "strategy" };
		HashSet<string> names = new HashSet<string>();
		if (args.EnumerateObject().Any((JsonProperty p) => !allowed.Contains(p.Name) || !names.Add(p.Name)))
		{
			throw Error("invalid_arguments", "Unknown or duplicate drawing information argument.");
		}
		string id = String(args, "templateId");
		int revision = Integer(args, "templateRevision", 0, 1, int.MaxValue);
		DrawingInfoTemplate template = ReadDrawingTemplate(id, revision);
		if (args.TryGetProperty("expectedRevision", out var value) && (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var value2) || value2 < 1))
		{
			throw Error("invalid_arguments", "expectedRevision must be a positive integer.");
		}
		OcrStrategy strategy = OptionalString(args, "strategy", "preferNative") switch
		{
			"preferNative" => OcrStrategy.PreferNative, 
			"nativeOnly" => OcrStrategy.NativeOnly, 
			"forceOcr" => OcrStrategy.ForceOcr, 
			_ => throw Error("invalid_arguments", "Unknown extraction strategy."), 
		};
		DocumentEntry entry = GetDocument(args, context);
		int[] pages = Pages(args, entry.PageCount);
		if (_drawingInfoService == null)
		{
			_drawingInfoService = new DrawingInfoService(() => GetOcr());
		}
		DrawingInfoReport drawingInfoReport;
		try
		{
			drawingInfoReport = await _drawingInfoService.ExtractAsync(entry.Bytes, template, pages, strategy, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (InvalidDataException ex)
		{
			throw Error("drawing_info_invalid", ex.Message);
		}
		lock (_sync)
		{
			if (entry.Closed || !_documents.TryGetValue(entry.Id, out DocumentEntry value3) || value3 != entry)
			{
				throw Error("document_closed", "The source snapshot was closed; result discarded.");
			}
		}
		EnsureDocumentAuthorized(entry, context);
		if (DrawingTemplateRules.Fingerprint(ReadDrawingTemplate(id, revision)) != drawingInfoReport.TemplateFingerprint)
		{
			throw Error("template_conflict", "Drawing template changed during extraction; result discarded.");
		}
		JsonElement result = JsonSerializer.SerializeToElement(new
		{
			documentId = entry.Id,
			documentRevision = entry.Revision,
			sourceRevision = entry.Revision,
			sourceKind = "immutableSnapshot",
			sourceUnchanged = true,
			report = drawingInfoReport
		}, DrawingTemplateStore.JsonOptions);
		if (Encoding.UTF8.GetByteCount(result.GetRawText()) > 3145728)
		{
			throw Error("resource_limit", "Drawing evidence exceeds the IPC budget; select fewer pages.");
		}
		return result;
	}

	private async Task<JsonElement> ListDrawingSourcesAsync(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		AutomationPathPolicy policy = Policy(context);
		string knownFolder = policy.ResolveInputDirectory(String(args, "folder"));
		string[] array = SourcePaths(args, policy, knownFolder);
		List<object> list = new List<object>();
		string[] array2 = array;
		foreach (string path in array2)
		{
			ct.ThrowIfCancellationRequested();
			byte[] array3 = await ReadSourceAsync(path, policy, ct);
			list.Add(new
			{
				sourceId = SourceId(path),
				path = path,
				fileName = Path.GetFileName(path),
				length = array3.Length,
				sha256 = Hash(array3)
			});
		}
		return AutomationJson.Serialize(new
		{
			sources = list,
			recursive = false,
			warnings = new string[1] { "仅扫描此目录的 PDF。请把合并输出放到独立输出目录，或使用 files 明确列出输入。" }
		});
	}

	private JsonElement PrepareDrawingPackage(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		args = args.Clone();
		if (args.TryGetProperty("planId", out var value))
		{
			return ReplanDrawingPackage(args, context, ct);
		}
		if (args.TryGetProperty("template", out var value2) && value2.ValueKind == JsonValueKind.Object && value2.TryGetProperty("templateId", out value))
		{
			return PrepareSavedDrawingPackage(args, context, ct);
		}
		AutomationPathPolicy policy = Policy(context);
		string output = policy.ResolveOutputFile(String(args, "outputPath"));
		RequirePdf(output);
		string[] paths = (from p in SourcePaths(args, policy, null)
			where !p.Equals(output, StringComparison.OrdinalIgnoreCase)
			select p).ToArray();
		if (paths.Length == 0)
		{
			throw Error("invalid_arguments", "未找到输入 PDF。");
		}
		if (!args.TryGetProperty("template", out var template) || template.ValueKind != JsonValueKind.Object)
		{
			throw Error("invalid_arguments", "首版需要指定已知图框模板 template，不自动猜测任意图框。");
		}
		_ = OptionalRect(template, "numberRegion") ?? throw Error("invalid_arguments", "template.numberRegion 必填。");
		_ = OptionalRect(template, "titleRegion") ?? throw Error("invalid_arguments", "template.titleRegion 必填。");
		string titleFormat = OptionalString(args, "titleFormat", "{drawingNumber} {drawingTitle}");
		if (titleFormat.Length > 512 || !titleFormat.Contains("{drawingNumber}") || !titleFormat.Contains("{drawingTitle}"))
		{
			throw Error("invalid_arguments", "titleFormat 最多 512 字符且需同时包含 {drawingNumber} 与 {drawingTitle}。");
		}
		string sortBy = OptionalString(args, "sortBy", "fileName");
		bool flag;
		switch (sortBy)
		{
		case "fileName":
		case "drawingNumber":
		case "input":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			throw Error("invalid_arguments", "sortBy 仅支持 fileName、drawingNumber、input。");
		}
		string strategy = OptionalString(template, "strategy", "preferNative");
		switch (strategy)
		{
		case "nativeOnly":
		case "preferNative":
		case "forceOcr":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			throw Error("invalid_arguments", "template.strategy 无效。");
		}
		RegionBookmarkAnchor anchor = ParseAnchor(OptionalString(template, "anchor", "bottomRight"));
		bool proportional = Boolean(template, "scaleWithPage", fallback: false);
		bool correct = Boolean(template, "correctDrawingFrame", fallback: false);
		if (correct && anchor != RegionBookmarkAnchor.BottomRight)
		{
			throw Error("invalid_arguments", "图框边距校正仅支持 bottomRight 锚点。");
		}
		bool singleLine = Boolean(template, "singleLine", fallback: true);
		string referencePath = (template.TryGetProperty("referenceFile", out var value3) ? policy.ResolveInputFile(value3.GetString()) : paths[0]);
		int referencePage = Integer(template, "referencePage", 1, 1, 10000) - 1;
		return StartJob("lypdf_prepare_drawing_package", args, context, ct, async (Job job, CancellationToken token) =>
		{
			List<SourceManifest> manifests = new List<SourceManifest>();
			List<DrawingRow> rows = new List<DrawingRow>();
			long totalBytes = 0L;
			int totalPages = 0;
			byte[] referenceBytes = await ReadSourceAsync(referencePath, policy, token);
			(OcrPageFrame Frame, PdfPoint? Corner, int PageCount) reference = await ReadGeometryAsync(referenceBytes, referencePage, correct, token);
			PdfRect numberRegion = RegionBookmarkLayout.FromDisplay(OptionalRect(template, "numberRegion").Value, reference.Frame.CropPage);
			PdfRect titleRegion = RegionBookmarkLayout.FromDisplay(OptionalRect(template, "titleRegion").Value, reference.Frame.CropPage);
			ValidateDisplayRect(OptionalRect(template, "numberRegion").Value, reference.Frame);
			ValidateDisplayRect(OptionalRect(template, "titleRegion").Value, reference.Frame);
			if (correct && !reference.Corner.HasValue)
			{
				throw Error("frame_not_found", "无法可靠定位参考图纸右下图框；请修订模板或关闭边距校正。");
			}
			string[] array = paths;
			foreach (string path in array)
			{
				token.ThrowIfCancellationRequested();
				Progress(job, $"识别图纸 {rows.Count + 1}/{paths.Length}", (double)rows.Count / (double)paths.Length * 0.95);
				byte[] array2 = ((!path.Equals(referencePath, StringComparison.OrdinalIgnoreCase)) ? (await ReadSourceAsync(path, policy, token)) : referenceBytes);
				byte[] bytes = array2;
				totalBytes += bytes.LongLength;
				if (totalBytes > 536870912)
				{
					throw Error("resource_limit", "整编源文件合计超过 512 MiB，请分批处理。");
				}
				string sourceId = SourceId(path);
				manifests.Add(new SourceManifest(sourceId, path, bytes.LongLength, Hash(bytes)));
				var target = await ReadGeometryAsync(bytes, 0, correct, token);
				totalPages += target.PageCount;
				if (totalPages > 500)
				{
					throw Error("resource_limit", "单次图纸整编最多合计 500 页。");
				}
				List<string> warnings = new List<string>();
				if (target.PageCount > 1)
				{
					warnings.Add("此来源有多页；只识别第一页图签，书签指向该文件合并后的起始页。");
				}
				FieldEvidence number;
				FieldEvidence fieldEvidence;
				if (!Map(numberRegion, out var display) || !Map(titleRegion, out var tr))
				{
					string[] warnings2 = new string[1] { correct ? "区域映射或右下图框边距校正失败，需更换模板。" : "区域映射后越界，需更换模板。" };
					number = new FieldEvidence("", "", "unavailable", null, NeedsReview: true, warnings2);
					fieldEvidence = number;
				}
				else
				{
					number = await ExtractFieldAsync(bytes, 0, display, strategy, singleLine, token, boundedEvidence: true);
					fieldEvidence = await ExtractFieldAsync(bytes, 0, tr, strategy, singleLine, token, boundedEvidence: true);
				}
				bool needsReview = number.NeedsReview || fieldEvidence.NeedsReview;
				if (Regex.IsMatch(number.Value, "[\\u4e00-\\u9fff]"))
				{
					warnings.Add("图号含汉字，可能框入字段标签，请核对。");
					needsReview = true;
				}
				if (number.Value.Length > 100 || fieldEvidence.Value.Length > 300)
				{
					warnings.Add("字段长度异常，请检查区域是否过大。");
					needsReview = true;
				}
				string bookmarkTitle = FormatDrawingTitle(titleFormat, number.Value, fieldEvidence.Value);
				rows.Add(new DrawingRow(sourceId, Path.GetFileName(path), target.PageCount, 1, number, fieldEvidence, bookmarkTitle, needsReview, warnings.ToArray()));
				bool Map(PdfRect source, out PdfRect reference2)
				{
					reference2 = default;
					if (!RegionBookmarkLayout.TryMap(source, reference.Frame.CropPage, target.Frame.CropPage, new RegionBookmarkPlacement(anchor, proportional), out var mapped))
					{
						return false;
					}
					if (correct &&
						(reference.Corner is not PdfPoint referenceCorner || target.Corner is not PdfPoint targetCorner ||
						!DrawingFrameRegistration.TryCorrect(mapped, reference.Frame.CropPage, target.Frame.CropPage,
							referenceCorner, targetCorner, proportional, out mapped)))
					{
						return false;
					}
					reference2 = RegionBookmarkLayout.ToDisplay(mapped, target.Frame.CropPage);
					return true;
				}
			}
			MarkDuplicates(rows);
			if (sortBy == "fileName")
			{
				rows.Sort((DrawingRow a, DrawingRow b) => NaturalCompare(a.FileName, b.FileName));
			}
			else if (sortBy == "drawingNumber")
			{
				rows.Sort((DrawingRow a, DrawingRow b) => NaturalCompare(a.DrawingNumber.Value, b.DrawingNumber.Value));
			}
			string referenceSha = Hash(referenceBytes);
			JsonElement template2 = AutomationJson.Serialize(new
			{
				settings = template,
				referencePath = referencePath,
				referenceSha256 = referenceSha
			});
			DrawingPlan drawingPlan = new DrawingPlan
			{
				Id = Guid.NewGuid().ToString("N"),
				Owner = Owner(context),
				OutputPath = output,
				Sources = manifests.ToArray(),
				Rows = rows.ToArray(),
				Template = template2,
				Hash = "",
				TitleFormat = titleFormat,
				SortBy = sortBy
			};
			drawingPlan.Hash = PlanHash(drawingPlan);
			BoundedDrawingPlan(drawingPlan);
			SavePlanCheckpoint(drawingPlan, job);
			lock (_sync)
			{
				token.ThrowIfCancellationRequested();
				DrawingPlan[] array3 = _plans.Values.Where((DrawingPlan p) => p.ExpiresUtc < DateTime.UtcNow).ToArray();
				foreach (DrawingPlan drawingPlan2 in array3)
				{
					_plans.Remove(drawingPlan2.Id);
				}
				if (_plans.Count >= 32)
				{
					throw Error("resource_limit", "最多保留 32 份未过期整编计划。");
				}
				_plans.Add(drawingPlan.Id, drawingPlan);
			}
			return PlanDto(drawingPlan);
		});
	}

	private JsonElement PreviewDrawingPackage(JsonElement args, AutomationCallContext context)
	{
		lock (_sync)
		{
			DrawingPlan plan = GetPlan(args, context);
			if (args.TryGetProperty("overrides", out var _))
			{
				throw Error("invalid_arguments", "预览是只读工具；请通过 prepare(planId,planHash,overrides)生成新计划。");
			}
			if (args.TryGetProperty("planHash", out var value2) && value2.GetString() != plan.Hash)
			{
				throw Error("plan_conflict", "计划 Hash 不匹配。");
			}
			return PlanDto(plan);
		}
	}

	private JsonElement ReplanDrawingPackage(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		DrawingPlan original;
		lock (_sync)
		{
			original = GetPlan(args, context);
			if (String(args, "planHash") != original.Hash)
			{
				throw Error("plan_conflict", "请使用原计划的当前 planHash。");
			}
		}
		string output = (args.TryGetProperty("outputPath", out var _) ? String(args, "outputPath") : original.OutputPath);
		output = Policy(context).ResolveOutputFile(output);
		RequirePdf(output);
		return StartJob("lypdf_prepare_drawing_package", args, context, ct, (Job job, CancellationToken token) =>
		{
			token.ThrowIfCancellationRequested();
			DrawingPlan plan = new DrawingPlan
			{
				Id = Guid.NewGuid().ToString("N"),
				Owner = original.Owner,
				OutputPath = output,
				Hash = "",
				TitleFormat = original.TitleFormat,
				SortBy = original.SortBy,
				Sources = original.Sources.ToArray(),
				Rows = original.Rows.ToArray(),
				Template = original.Template.Clone()
			};
			if (args.TryGetProperty("overrides", out var value2))
			{
				if (value2.ValueKind != JsonValueKind.Array || value2.GetArrayLength() > plan.Rows.Length)
				{
					throw Error("invalid_arguments", "overrides 必须为不超过来源数量的数组。");
				}
				DrawingRow[] array = plan.Rows.ToArray();
				HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
				foreach (JsonElement item in value2.EnumerateArray())
				{
					string id = String(item, "sourceId");
					int num = Array.FindIndex(array, (DrawingRow r) => r.SourceId == id);
					if (num < 0 || !hashSet.Add(id))
					{
						throw Error("invalid_arguments", "修订包含未知或重复 sourceId。");
					}
					string text = OcrTextQuality.NormalizeField(String(item, "drawingNumber"));
					string text2 = OcrTextQuality.NormalizeField(String(item, "drawingTitle"));
					if (text.Length > 100 || text2.Length > 300)
					{
						throw Error("invalid_arguments", "修订后的字段过长。");
					}
					DrawingRow drawingRow = array[num];
					array[num] = drawingRow with
					{
						DrawingNumber = drawingRow.DrawingNumber with
						{
							Value = text
						},
						DrawingTitle = drawingRow.DrawingTitle with
						{
							Value = text2
						},
						BookmarkTitle = FormatDrawingTitle(plan.TitleFormat, text, text2),
						UserCorrected = true,
						NeedsReview = false,
						Warnings = drawingRow.Warnings.Where((string w) => !w.StartsWith("重复图号：", StringComparison.Ordinal)).Append("字段由调用方修订；原始提取值保留在 rawText。").ToArray()
					};
					if (drawingRow.Information != null)
					{
						array[num] = CorrectDrawingInformation(array[num], item, text, text2, plan.TitleFormat, plan.Template);
					}
				}
				List<DrawingRow> list = array.ToList();
				MarkDuplicates(list);
				array = list.ToArray();
				if (plan.SortBy == "drawingNumber")
				{
					Array.Sort(array, (DrawingRow a, DrawingRow b) => NaturalCompare(a.DrawingNumber.Value, b.DrawingNumber.Value));
				}
				plan.Rows = array;
			}
			if (args.TryGetProperty("sourceOrder", out var value3))
			{
				if (value3.ValueKind != JsonValueKind.Array || value3.GetArrayLength() != plan.Rows.Length)
				{
					throw Error("invalid_arguments", "sourceOrder 必须且只能包含每个 sourceId 一次。");
				}
				string[] source = (from x in value3.EnumerateArray()
					select x.GetString()).ToArray();
				if (source.Distinct(StringComparer.Ordinal).Count() != plan.Rows.Length || source.Any((string text3) => !plan.Rows.Any((DrawingRow r) => r.SourceId == text3)))
				{
					throw Error("invalid_arguments", "sourceOrder 包含重复或未知 sourceId。");
				}
				plan.Rows = source.Select((string text3) => plan.Rows.Single((DrawingRow r) => r.SourceId == text3)).ToArray();
				plan.SortBy = "input";
			}
			plan.Hash = PlanHash(plan);
			BoundedDrawingPlan(plan);
			SavePlanCheckpoint(plan, job);
			lock (_sync)
			{
				token.ThrowIfCancellationRequested();
				if (_plans.Count >= 32)
				{
					throw Error("resource_limit", "最多保留 32 份整编计划。");
				}
				_plans.Add(plan.Id, plan);
			}
			return Task.FromResult(PlanDto(plan));
		});
	}

	private JsonElement CommitDrawingPackage(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		DrawingPlan plan;
		lock (_sync)
		{
			plan = GetPlan(args, context);
			if (String(args, "planHash") != plan.Hash)
			{
				throw Error("plan_conflict", "计划已更新，请重新预览并使用最新 planHash。");
			}
			if (plan.Rows.Any((DrawingRow r) => r.NeedsReview || string.IsNullOrWhiteSpace(r.DrawingNumber.Value) || string.IsNullOrWhiteSpace(r.DrawingTitle.Value)))
			{
				throw Error("review_required", "计划存在空字段、重复图号或识别疑点；请先通过 prepare(planId,planHash,overrides)修订并核对。");
			}
		}
		string expectedHash = plan.Hash;
		AutomationPathPolicy policy = Policy(context);
		return StartJob("lypdf_commit_drawing_package", args, context, ct, async (Job job, CancellationToken token) =>
		{
			lock (_sync)
			{
				job.PlannedOutputPaths = new string[1] { plan.OutputPath };
			}
			PersistJob(job);
			string stage = plan.OutputPath + "." + Guid.NewGuid().ToString("N") + ".lypdf-tmp";
			try
			{
				lock (_sync)
				{
					if (!_plans.TryGetValue(plan.Id, out DrawingPlan value) || value != plan || plan.Hash != expectedHash || plan.ExpiresUtc < DateTime.UtcNow)
					{
						throw Error("plan_conflict", "排队期间计划已修改、失效或撤销。");
					}
					if (plan.Committed)
					{
						throw Error("plan_committed", "此计划已经提交；请查询原 operationId 对应任务。");
					}
				}
				policy.ResolveOutputFile(plan.OutputPath);
				List<(DrawingRow Row, byte[] Bytes)> inputs = new List<(DrawingRow, byte[])>();
				Dictionary<string, byte[]> inputCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
				Dictionary<string, string> inputHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
				long total = 0L;
				DrawingRow[] rows = plan.Rows;
				foreach (DrawingRow row in rows)
				{
					token.ThrowIfCancellationRequested();
					SourceManifest manifest = plan.Sources.Single((SourceManifest s) => s.SourceId == row.SourceId);
					AutomationPathPolicy automationPathPolicy = Policy(context);
					string source = automationPathPolicy.ResolveInputFile(manifest.Path);
					if (!inputCache.TryGetValue(source, out byte[] value2))
					{
						value2 = await ReadSourceAsync(source, automationPathPolicy, token);
						inputCache.Add(source, value2);
						inputHashes.Add(source, Hash(value2));
						total += value2.LongLength;
					}
					if (total > 536870912)
					{
						throw Error("resource_limit", "输入超过任务内存预算。");
					}
					if (value2.LongLength != manifest.Length || inputHashes[source] != manifest.Sha256)
					{
						throw Error("source_changed", "源文件在识别后发生变化，已停止：" + row.FileName);
					}
					inputs.Add((row, value2));
					Progress(job, $"核验输入 {inputs.Count}/{plan.Rows.Length}", (double)inputs.Count / (double)plan.Rows.Length * 0.25);
				}
				if (plan.Template.TryGetProperty("referencePath", out var value3))
				{
					string path = value3.GetString();
					string source = plan.Template.GetProperty("referenceSha256").GetString();
					if (Hash(await ReadSourceAsync(policy.ResolveInputFile(path), policy, token)) != source)
					{
						throw Error("source_changed", "参考模板 PDF 已改变，请重新准备计划。");
					}
				}
				byte[] array;
				using (await EnterNativeAsync(token))
				{
					token.ThrowIfCancellationRequested();
					List<PdfDocument> docs = new List<PdfDocument>();
					try
					{
						Dictionary<byte[], PdfDocument> opened = new Dictionary<byte[], PdfDocument>(ReferenceEqualityComparer.Instance);
						PdfDocument[] source2 = inputs.Select(((DrawingRow Row, byte[] Bytes) input) =>
						{
							byte[] item = input.Bytes;
							if (!opened.TryGetValue(item, out PdfDocument value5))
							{
								value5 = new PdfDocument(input.Bytes);
								opened.Add(item, value5);
								docs.Add(value5);
							}
							return value5;
						}).ToArray();
						Progress(job, "合并矢量页面并写入图签书签", 0.4);
						array = PdfAssembly.Combine(source2.Select((PdfDocument d, int index) => new PdfAssemblyInput(d, (!inputs[index].Row.SinglePage) ? Enumerable.Range(0, d.PageCount).ToArray() : new int[1] { inputs[index].Row.RecognitionPage - 1 }, inputs[index].Row.BookmarkTitle)).ToArray(), keepLabels: true, keepBookmarks: false, sourceBookmarks: true, separators: false, token);
						using PdfDocument pdfDocument = new PdfDocument(array);
						if (pdfDocument.PageCount != inputs.Sum(((DrawingRow Row, byte[] Bytes) tuple) => tuple.Row.PageCount))
						{
							throw Error("verification_failed", "合并页数验证失败。");
						}
						List<OutlineItem> list = PdfOutlineWriter.ReadPageOutlines(array);
						if (list.Count != inputs.Count)
						{
							throw Error("verification_failed", "输出书签数量不匹配。");
						}
						int num = 0;
						for (int num2 = 0; num2 < list.Count; num2++)
						{
							if (list[num2].Page != num || list[num2].Title != inputs[num2].Row.BookmarkTitle)
							{
								throw Error("verification_failed", "书签名称或跳转页验证失败。");
							}
							num += inputs[num2].Row.PageCount;
						}
					}
					finally
					{
						foreach (PdfDocument item2 in docs)
						{
							item2.Dispose();
						}
					}
				}
				Progress(job, "发布新 PDF", 0.95);
				token.ThrowIfCancellationRequested();
				lock (_sync)
				{
					if (!_plans.TryGetValue(plan.Id, out DrawingPlan value4) || value4 != plan || plan.Hash != expectedHash)
					{
						throw Error("plan_conflict", "生成期间计划已修改或撤销，未发布输出。");
					}
				}
				AutomationPathPolicy automationPathPolicy2 = Policy(context);
				SourceManifest[] sources = plan.Sources;
				foreach (SourceManifest sourceManifest in sources)
				{
					automationPathPolicy2.ResolveInputFile(sourceManifest.Path);
				}
				using (FileStream output = automationPathPolicy2.CreateOutputFile(stage))
				{
					await output.WriteAsync(array, token);
					output.Flush(flushToDisk: true);
				}
				PersistJob(job);
				token.ThrowIfCancellationRequested();
				Policy(context).CommitNewOutput(stage, plan.OutputPath);
				lock (_sync)
				{
					plan.Committed = true;
					job.Committed = true;
					job.Result = AutomationJson.Serialize(new
					{
						planId = plan.Id,
						planHash = expectedHash,
						outputPath = plan.OutputPath,
						artifactMetadataPending = true
					});
				}
				PersistJob(job, required: false);
				JsonElement jsonElement = AutomationJson.Serialize(new
				{
					planId = plan.Id,
					planHash = expectedHash,
					pageCount = inputs.Sum(((DrawingRow Row, byte[] Bytes) tuple) => tuple.Row.PageCount),
					bookmarkCount = inputs.Count,
					artifact = Artifact(plan.OutputPath, "application/pdf"),
					bookmarkMap = inputs.Select(((DrawingRow Row, byte[] Bytes) x, int count) => new
					{
						SourceId = x.Row.SourceId,
						FileName = x.Row.FileName,
						title = x.Row.BookmarkTitle,
						startPage = inputs.Take(count).Sum(((DrawingRow Row, byte[] Bytes) v) => v.Row.PageCount) + 1
					}).ToArray(),
					warnings = new string[1] { "仅建立新的图签根书签，不保留来源书签树。交互表单与签名域按现有合并规则拒绝。" }
				});
				lock (_sync)
				{
					job.Result = jsonElement;
					return jsonElement;
				}
			}
			finally
			{
				DeleteStage(stage);
			}
		}, requiresOperationId: true);
	}

	private DrawingPlan GetPlan(JsonElement args, AutomationCallContext context)
	{
		if (!_plans.TryGetValue(String(args, "planId"), out DrawingPlan value) || value.Owner != Owner(context))
		{
			throw Error("plan_not_found", "计划不存在或不属于当前连接。");
		}
		if (value.ExpiresUtc < DateTime.UtcNow)
		{
			throw Error("plan_expired", "计划已过期，请重新识别。");
		}
		AutomationPathPolicy automationPathPolicy = new AutomationPathPolicy(context.Grant);
		AutomationPathPolicy automationPathPolicy2 = Policy(context);
		SourceManifest[] sources = value.Sources;
		foreach (SourceManifest sourceManifest in sources)
		{
			automationPathPolicy.ResolveInputFile(sourceManifest.Path);
			automationPathPolicy2.ResolveInputFile(sourceManifest.Path);
		}
		return value;
	}

	private static JsonElement PlanDto(DrawingPlan plan)
	{
		int page = 1;
		var rows = plan.Rows.Select((DrawingRow r) =>
		{
			int startPage = page;
			page += r.PageCount;
			return new
			{
				SourceId = r.SourceId,
				FileName = r.FileName,
				PageCount = r.PageCount,
				RecognitionPage = r.RecognitionPage,
				drawingNumber = EvidenceDto(r.DrawingNumber),
				drawingTitle = EvidenceDto(r.DrawingTitle),
				drawingInformation = DrawingInformationDto(r.Information),
				BookmarkTitle = r.BookmarkTitle,
				NeedsReview = r.NeedsReview,
				UserCorrected = r.UserCorrected,
				Warnings = r.Warnings,
				startPage = startPage
			};
		}).ToArray();
		return AutomationJson.Serialize(new
		{
			planId = plan.Id,
			planHash = plan.Hash,
			CreatedUtc = plan.CreatedUtc,
			ExpiresUtc = plan.ExpiresUtc,
			outputPath = plan.OutputPath,
			sourceCount = plan.Sources.Select((SourceManifest s) => s.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
			pageCount = plan.Rows.Sum((DrawingRow r) => r.PageCount),
			rows = rows,
			sources = plan.Sources,
			template = plan.Template,
			needsReview = plan.Rows.Any((DrawingRow r) => r.NeedsReview),
			committed = plan.Committed,
			checkpointPath = plan.CheckpointPath,
			warnings = new string[2] { "区域坐标为文档固有旋转后的 CropBox 左上 pt；首版仅支持指定的同类图框模板。", "本计划只在当前自动化进程内保留，进程退出后需重新识别；不会自动重放写操作。" }
		});
	}

	private static object EvidenceDto(FieldEvidence e)
	{
		string rawText = e.RawText;
		string value = e.Value;
		string source = e.Source;
		double? minimumConfidence = e.MinimumConfidence;
		bool needsReview = e.NeedsReview;
		string[] warnings = e.Warnings;
		PdfRect? region = e.Region;
		object region2;
		if (region.HasValue)
		{
			PdfRect valueOrDefault = region.GetValueOrDefault();
			region2 = RectDto(valueOrDefault);
		}
		else
		{
			region2 = null;
		}
		return new
		{
			rawText = rawText,
			value = value,
			source = source,
			minimumConfidence = minimumConfidence,
			needsReview = needsReview,
			Warnings = warnings,
			region = region2,
			coordinateSpace = "displayCropTopLeftPt",
			modelVersion = e.ModelVersion
		};
	}

	private static string PlanHash(DrawingPlan plan)
	{
		return Hash(Encoding.UTF8.GetBytes(CanonicalJson(AutomationJson.Serialize(new
		{
			OutputPath = plan.OutputPath,
			Sources = plan.Sources,
			rows = plan.Rows.Select((DrawingRow r) => new
			{
				SourceId = r.SourceId,
				FileName = r.FileName,
				PageCount = r.PageCount,
				RecognitionPage = r.RecognitionPage,
				drawingNumber = EvidenceDto(r.DrawingNumber),
				drawingTitle = EvidenceDto(r.DrawingTitle),
				BookmarkTitle = r.BookmarkTitle,
				NeedsReview = r.NeedsReview,
				Warnings = r.Warnings,
				UserCorrected = r.UserCorrected,
				SinglePage = r.SinglePage,
				drawingInformation = DrawingInformationDto(r.Information)
			}).ToArray(),
			Template = plan.Template,
			TitleFormat = plan.TitleFormat,
			SortBy = plan.SortBy
		}))));
	}

	private static string SourceId(string path)
	{
		return Hash(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())).Substring(0, 24);
	}

	private static string FormatDrawingTitle(string format, string number, string title)
	{
		return format.Replace("{drawingNumber}", number, StringComparison.Ordinal).Replace("{drawingTitle}", title, StringComparison.Ordinal).Trim();
	}

	private static RegionBookmarkAnchor ParseAnchor(string value)
	{
		return value switch
		{
			"topLeft" => RegionBookmarkAnchor.TopLeft, 
			"topRight" => RegionBookmarkAnchor.TopRight, 
			"bottomLeft" => RegionBookmarkAnchor.BottomLeft, 
			"bottomRight" => RegionBookmarkAnchor.BottomRight, 
			_ => throw Error("invalid_arguments", "anchor 需为 topLeft、topRight、bottomLeft、bottomRight。"), 
		};
	}

	private static void MarkDuplicates(List<DrawingRow> rows)
	{
		HashSet<string> hashSet = (from g in rows.Where((DrawingRow r) => !string.IsNullOrWhiteSpace(r.DrawingNumber.Value)).GroupBy(DuplicateKey, StringComparer.OrdinalIgnoreCase)
			where g.Count() > 1
			select g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
		for (int num = 0; num < rows.Count; num++)
		{
			DrawingRow drawingRow = rows[num];
			List<string> list = drawingRow.Warnings.Where((string w) => !w.StartsWith("重复图号：", StringComparison.Ordinal)).ToList();
			DrawingPageInfo? information = drawingRow.Information;
			bool needsReview = ((object)information != null && information.NeedsReview) || (!drawingRow.UserCorrected && (drawingRow.DrawingNumber.NeedsReview || drawingRow.DrawingTitle.NeedsReview || list.Any((string w) => w.StartsWith("图号含汉字", StringComparison.Ordinal) || w.StartsWith("字段长度异常", StringComparison.Ordinal))));
			if (hashSet.Contains(DuplicateKey(drawingRow)))
			{
				needsReview = true;
				list.Add("重复图号：" + drawingRow.DrawingNumber.Value);
			}
			rows[num] = drawingRow with
			{
				NeedsReview = needsReview,
				Warnings = list.ToArray()
			};
		}
		static string DuplicateKey(DrawingRow r)
		{
			return r.DrawingNumber.Value + ((r.Information == null) ? "" : ("\u001f" + r.Information.Fields.FirstOrDefault((DrawingFieldValue f) => f.Key == "revision")?.Value));
		}
	}

	private static string[] SourcePaths(JsonElement args, AutomationPathPolicy policy, string? knownFolder)
	{
		string[] array;
		if (args.TryGetProperty("files", out var value))
		{
			bool flag = value.ValueKind != JsonValueKind.Array;
			if (!flag)
			{
				int arrayLength = value.GetArrayLength();
				bool flag2 = ((arrayLength < 1 || arrayLength > 100));
				flag = flag2;
			}
			if (flag)
			{
				throw Error("invalid_arguments", "files 必须含 1 至 100 份 PDF。");
			}
			array = (from f in value.EnumerateArray()
				select policy.ResolveInputFile(f.GetString())).ToArray();
		}
		else
		{
			array = (from p in Directory.EnumerateFiles(knownFolder ?? policy.ResolveInputDirectory(String(args, "folder")), "*", SearchOption.TopDirectoryOnly)
				where Path.GetExtension(p).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
				select p).Take(101).ToArray();
			if (array.Length > 100)
			{
				throw Error("resource_limit", "文件夹内超过 100 份 PDF，请明确指定 files 或分批处理。");
			}
			Array.Sort(array, NaturalCompare);
			array = array.Select(policy.ResolveInputFile).ToArray();
		}
		if (array.Length == 0 || array.Distinct(StringComparer.OrdinalIgnoreCase).Count() != array.Length || array.Any((string p) => !Path.GetExtension(p).Equals(".pdf", StringComparison.OrdinalIgnoreCase)))
		{
			throw Error("invalid_arguments", "输入需为不重复的 PDF 文件清单。");
		}
		return array;
	}

	private static int NaturalCompare(string? left, string? right)
	{
		string[] array = Regex.Split(left ?? "", "([0-9]+)");
		string[] array2 = Regex.Split(right ?? "", "([0-9]+)");
		for (int i = 0; i < Math.Min(array.Length, array2.Length); i++)
		{
			int num;
			if (i % 2 == 1)
			{
				string text = array[i].TrimStart('0');
				string text2 = array2[i].TrimStart('0');
				num = text.Length.CompareTo(text2.Length);
				if (num == 0)
				{
					num = string.CompareOrdinal(text, text2);
				}
				if (num == 0)
				{
					num = array[i].Length.CompareTo(array2[i].Length);
				}
			}
			else
			{
				num = string.Compare(array[i], array2[i], StringComparison.OrdinalIgnoreCase);
			}
			if (num != 0)
			{
				return num;
			}
		}
		return array.Length.CompareTo(array2.Length);
	}

	private static async Task<(OcrPageFrame Frame, PdfPoint? Corner, int PageCount)> ReadGeometryAsync(byte[] bytes, int page, bool correct, CancellationToken ct)
	{
		using (await EnterNativeAsync(ct))
		{
			ct.ThrowIfCancellationRequested();
			using PdfDocument pdfDocument = new PdfDocument(bytes);
			if (page < 0 || page >= pdfDocument.PageCount)
			{
				throw Error("invalid_arguments", "参考页超出文档范围。");
			}
			OcrPageFrame ocrPageFrame = OcrPdfRenderer.Frame(pdfDocument, page);
			PdfPoint? item = null;
			if (correct)
			{
				PdfRect pdfRect = DrawingFrameRegistration.SearchWindow(ocrPageFrame.CropPage);
				item = DrawingFrameRegistration.FindCorner(OcrPdfRenderer.Render(pdfDocument, page, ocrPageFrame, pdfRect, OcrQuality.Normal, 144.0), pdfRect);
			}
			return (Frame: ocrPageFrame, Corner: item, PageCount: pdfDocument.PageCount);
		}
	}

	private async Task<FieldEvidence> ExtractFieldAsync(byte[] bytes, int page, PdfRect? displayRegion, string strategy, bool singleLine, CancellationToken ct, bool boundedEvidence = false)
	{
		PdfDocument doc = null;
		string native = "";
		FieldEvidence result;
		try
		{
			PdfRect display;
			PdfRect pdfRect2;
			using (await EnterNativeAsync(ct))
			{
				ct.ThrowIfCancellationRequested();
				doc = new PdfDocument(bytes);
				if (page < 0 || page >= doc.PageCount)
				{
					throw Error("invalid_arguments", "识别页超出文档范围。");
				}
				OcrPageFrame ocrPageFrame = OcrPdfRenderer.Frame(doc, page);
				display = displayRegion ?? new PdfRect(0.0, 0.0, ocrPageFrame.CropPage.DisplayWidth, ocrPageFrame.CropPage.DisplayHeight);
				ValidateDisplayRect(display, ocrPageFrame);
				PdfRect pdfRect = RegionBookmarkLayout.FromDisplay(display, ocrPageFrame.CropPage);
				pdfRect2 = new PdfRect(pdfRect.X + ocrPageFrame.VisibleRegion.X, pdfRect.Y + ocrPageFrame.VisibleRegion.Y, pdfRect.Width, pdfRect.Height);
				if (strategy != "forceOcr")
				{
					native = doc.AcquireTextLayer(page)?.Snapshot.ExtractRegionText(pdfRect2, ocrPageFrame) ?? "";
				}
			}
			string value = OcrTextQuality.NormalizeField(native);
			if (strategy == "nativeOnly" || (strategy == "preferNative" && OcrTextQuality.Usable(value)))
			{
				result = Finish(new FieldEvidence(native, value, "nativeText", null, !OcrTextQuality.Usable(value), OcrTextQuality.Usable(value) ? Array.Empty<string>() : new string[1] { "原生文字为空或编码质量不足。" }, display));
			}
			else
			{
				OcrService ocrService;
				string text;
				try
				{
					ocrService = GetOcr();
					text = ((ocrService == null) ? "当前后台未配置已验证的 OCR 模型，未自动下载。" : null);
				}
				catch (Exception ex) when ((ex is IOException || ex is JsonException || ex is UnauthorizedAccessException))
				{
					ocrService = null;
					text = "OCR 模型不可用：" + ex.Message;
				}
				if (ocrService == null)
				{
					result = Finish(new FieldEvidence(native, value, "nativeText", null, NeedsReview: true, new string[1] { text }, display));
				}
				else
				{
					OcrResult ocrResult = await ocrService.RecognizeAsync(doc, doc.ContentVersion, page, pdfRect2, OcrStrategy.ForceOcr, OcrQuality.SmallText, () => !doc.IsDisposed && !ct.IsCancellationRequested, ct, null, singleLine ? OcrRecognitionMode.SingleLine : OcrRecognitionMode.Automatic);
					string value2 = OcrTextQuality.NormalizeField(ocrResult.Text);
					bool flag = ocrResult.NeedsReview || !OcrTextQuality.Usable(value2);
					result = Finish(new FieldEvidence(ocrResult.Text, value2, "ocr", (ocrResult.Lines.Count == 0) ? ((double?)null) : new double?(ocrResult.Lines.Min((OcrLine l) => l.Confidence)), flag, (!flag) ? Array.Empty<string>() : new string[1] { "OCR 无结果、低置信或文字质量不足，请核对区域截图。" }, display, ocrResult.ModelVersion));
				}
			}
		}
		finally
		{
			if (doc != null)
			{
				using (await EnterNativeAsync(CancellationToken.None))
				{
					doc.Dispose();
				}
			}
		}
		return result;
		FieldEvidence Finish(FieldEvidence evidence)
		{
			if (!boundedEvidence)
			{
				return evidence;
			}
			return BoundEvidence(evidence);
		}
	}

	private static FieldEvidence BoundEvidence(FieldEvidence evidence)
	{
		if (evidence.RawText.Length <= 1024 && evidence.Value.Length <= 1024)
		{
			return evidence;
		}
		return evidence with
		{
			RawText = evidence.RawText.Substring(0, Math.Min(1024, evidence.RawText.Length)),
			Value = evidence.Value.Substring(0, Math.Min(1024, evidence.Value.Length)),
			NeedsReview = true,
			Warnings = evidence.Warnings.Append("字段超过 1024 字符，证据已截断；请缩小图签区域后重新识别。").ToArray()
		};
	}

	private OcrService? GetOcr()
	{
		lock (_sync)
		{
			if (_ocr != null)
			{
				return _ocr;
			}
			if (_ocrFactory != null)
			{
				_ownsOcr = true;
				return _ocr = _ocrFactory();
			}
			string? assets = AutomationOcrFactory.FindAssetsDirectory(AppContext.BaseDirectory);
			if (assets == null)
			{
				return null;
			}
			_ownsOcr = true;
			return _ocr = AutomationOcrFactory.CreateDefault(assets);
		}
	}

	private async Task<JsonElement> ListPageObjectsAsync(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		EditingProperties(args, "documentId", "page", "pageNumber", "expectedRevision", "pageFrameId", "offset", "maxResults");
		RequireEditingRevision(args);
		DocumentEntry entry = GetDocument(args, context);
		int page = Page(args, entry);
		ValidateFrame(args, entry, page);
		int offset = Integer(args, "offset", 0, 0, 100000);
		int limit = Integer(args, "maxResults", 200, 1, 1000);
		JsonElement result = await WithDocumentAsync(entry, (PdfDocument doc) =>
		{
			CheckEditingObjectsBudget(doc, [page]);
			IReadOnlyList<PdfContentObject> readOnlyList = PdfContentEditing.ReadObjects(doc, page);
			var array = readOnlyList.Skip(offset).Take(limit).Select((PdfContentObject obj) =>
			{
				ct.ThrowIfCancellationRequested();
				PdfContentObject pdfContentObject = ((obj.Kind == PdfContentKind.Text) ? PdfContentEditing.ReadDetails(doc, page, obj) : obj);
				return new
				{
					objectId = EditingObjectId(entry, page, obj),
					kind = obj.Kind.ToString().ToLowerInvariant(),
					bounds = RectDto(obj.Bounds),
					text = ((pdfContentObject.Kind == PdfContentKind.Text) ? pdfContentObject.Text.Substring(0, Math.Min(256, pdfContentObject.Text.Length)) : null),
					textTruncated = (pdfContentObject.Text.Length > 256),
					fontSize = ((pdfContentObject.Kind == PdfContentKind.Text) ? new double?(pdfContentObject.FontSize) : ((double?)null)),
					allowedOperations = (doc.HasSignatures ? Array.Empty<string>() : EditingAllowedOperations(obj.Kind))
				};
			})
				.ToArray();
			return AutomationJson.Serialize(new
			{
				documentId = entry.Id,
				documentRevision = entry.Revision,
				page = page + 1,
				pageFrameId = FrameId(entry.Id, entry.Revision, page),
				objectFrameId = FrameId(entry.Id, entry.Revision, page) + ":mediaBoxTopLeftPt",
				coordinateSpace = "unrotatedMediaBoxTopLeftPt",
				offset = offset,
				totalObjects = readOnlyList.Count,
				objects = array,
				nextOffset = ((offset + array.Length < readOnlyList.Count) ? new int?(offset + array.Length) : ((int?)null)),
				warnings = new string[1] { "Forms are returned as indivisible groups. Bounds exclude intrinsic page rotation and CropBox offsets; do not use rendered-image coordinates directly." }
			});
		}, ct);
		EnsureDocumentAuthorized(entry, context);
		return result;
	}

	private JsonElement ExportEditedPdf(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		EditingProperties(args, "documentId", "outputPath", "operationId", "expectedRevision", "operations");
		RequireEditingRevision(args);
		DocumentEntry entry = GetDocument(args, context);
		string output = Policy(context).ResolveOutputFile(String(args, "outputPath"));
		RequirePdf(output);
		if (entry.SignatureCount > 0)
		{
			throw Error("SIGNED_DOCUMENT_PROTECTED", "Certificate-signed originals are protected against editing and rewriting. Use the unsigned source PDF for edited exports.");
		}
		bool flag = !args.TryGetProperty("operations", out var value) || value.ValueKind != JsonValueKind.Array;
		if (!flag)
		{
			int arrayLength = value.GetArrayLength();
			bool flag2 = ((arrayLength < 1 || arrayLength > 100));
			flag = flag2;
		}
		if (flag)
		{
			throw Error("invalid_arguments", "operations must contain 1–100 editing operations.");
		}
		EditingStep[] steps = (from op in value.EnumerateArray()
			select ParseEditingStep(op, entry, context)).ToArray();
		int[] affected = steps.SelectMany((EditingStep step) => step.Pages).Distinct().ToArray();
		if (affected.Length > 500 || steps.Sum((EditingStep step) => step.Pages.Length) > 1000)
		{
			throw Error("resource_limit", "An editing job may touch at most 500 pages and contain 1,000 operation-page applications.");
		}
		return StartJob("lypdf_export_edited_pdf", args, context, ct, async (Job job, CancellationToken token) =>
		{
			string stage = output + "." + Guid.NewGuid().ToString("N") + ".lypdf-tmp";
			try
			{
				await WithDocumentAsync(entry, (PdfDocument doc) =>
				{
					EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
					if (doc.HasSignatures)
					{
						throw Error("SIGNED_DOCUMENT_PROTECTED", "Certificate-signed originals are protected against edited PDF exports.");
					}
					CheckEditingObjectsBudget(doc, affected);
					ResolvedEditingStep[] source = ResolveEditingObjects(doc, entry, steps, token);
					int num = 0;
					long vertices = 0L;
					long pixels = 0L;
					foreach (ResolvedEditingStep item in source.Where((ResolvedEditingStep item) => item.Step.Type != "deleteObject"))
					{
						token.ThrowIfCancellationRequested();
						int pageIndex = item.Step.Pages[0];
						JsonElement input = item.Step.Input;
						switch (item.Step.Type)
						{
						case "moveObject":
							PdfContentEditing.Move(doc, pageIndex, item.Object, EditingNumber(input, "dx", null, -100000.0, 100000.0), EditingNumber(input, "dy", null, -100000.0, 100000.0));
							break;
						case "scaleObject":
							PdfContentEditing.Scale(doc, pageIndex, item.Object, EditingNumber(input, "factor", null, 0.05, 20.0));
							break;
						case "replaceText":
							PdfContentEditing.ReplaceText(doc, pageIndex, item.Object, EditingText(input, "text", null, 5000));
							break;
						}
						Progress(job, "Editing original PDF objects", (double)(++num) / (double)steps.Length * 0.85);
					}
					foreach (ResolvedEditingStep item2 in from item in source
						where item.Step.Type == "deleteObject"
						orderby item.Step.Pages[0], item.Object.Index descending
						select item)
					{
						token.ThrowIfCancellationRequested();
						PdfContentEditing.Delete(doc, item2.Step.Pages[0], item2.Object);
						Progress(job, "Deleting original PDF objects", (double)(++num) / (double)steps.Length * 0.85);
					}
					foreach (EditingStep item3 in steps.Where((EditingStep item) => !IsOriginalObjectEdit(item.Type)))
					{
						token.ThrowIfCancellationRequested();
						EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
						switch (item3.Type)
						{
						case "addWatermark":
							ApplyEditingWatermark(doc, entry.DisplayName, item3, context, token, ref vertices, ref pixels);
							break;
						case "removeWatermark":
						{
							int[] pages = item3.Pages;
							foreach (int pageIndex2 in pages)
							{
								token.ThrowIfCancellationRequested();
								PageDecorationTags.ValidateRemoval(doc, pageIndex2, "LYPDF_Watermark");
							}
							pages = item3.Pages;
							foreach (int pageIndex3 in pages)
							{
								token.ThrowIfCancellationRequested();
								PageDecorationTags.Remove(doc, pageIndex3, "LYPDF_Watermark");
							}
							break;
						}
						case "addHeaderFooter":
							CheckHeaderFooterOutlineBudget(doc, entry.DisplayName, item3, ref vertices, token);
							PageHeaderFooterService.Apply(doc, item3.Pages, item3.HeaderFooter with
							{
								SourceFileName = entry.DisplayName
							}, token);
							break;
						case "removeHeaderFooter":
							PageHeaderFooterService.Remove(doc, item3.Pages, token);
							break;
						case "insertImageAnnotation":
							InsertEditingImage(doc, item3, context, ref pixels);
							break;
						}
						CheckEditingObjectsBudget(doc, affected);
						Progress(job, "Editing page decorations and image annotations", (double)(++num) / (double)steps.Length * 0.85);
					}
					token.ThrowIfCancellationRequested();
					EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
					using FileStream fileStream = Policy(context).CreateOutputFile(stage);
					using EditingOutputBudget editingOutputBudget = new EditingOutputBudget(fileStream, 134217728L);
					(bool ok, long bytes) tuple = PdfiumSave.SaveTo(doc.DocPtr, editingOutputBudget);
					if (editingOutputBudget.Exceeded)
					{
						throw Error("resource_limit", "The edited PDF exceeds the 128 MiB output budget.");
					}
					if (!tuple.ok)
					{
						throw Error("processing_failed", "Unable to serialize the edited PDF.");
					}
					fileStream.Flush(flushToDisk: true);
					return true;
				}, token, retainedSnapshot: true);
				token.ThrowIfCancellationRequested();
				Progress(job, "Publishing edited PDF", 0.98);
				PersistJob(job);
				EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
				Policy(context).CommitNewOutput(stage, output);
				lock (_sync)
				{
					job.Committed = true;
					job.Result = AutomationJson.Serialize(new
					{
						outputPath = output,
						artifactMetadataPending = true
					});
				}
				PersistJob(job, required: false);
				JsonElement jsonElement = AutomationJson.Serialize(new
				{
					documentId = entry.Id,
					documentRevision = entry.Revision,
					sourceUnchanged = true,
					operationCount = steps.Length,
					pageCount = entry.PageCount,
					artifact = Artifact(output, "application/pdf"),
					coordinateSpace = "unrotatedMediaBoxTopLeftPt",
					warnings = new string[3] { "Export creates a separate PDF. Original-object edits execute before decoration/image operations. Each source object may occur only once in one editing batch.", "Watermark removal recognizes LYPDF producer marks and standard Watermark annotations only; unmarked external content is preserved.", "Text replacement preserves the original font and validates actual glyph coverage and encoding. It remains single-line; paragraph reflow and explicit system-font replacement are desktop features." }
				});
				lock (_sync)
				{
					job.Result = jsonElement;
					return jsonElement;
				}
			}
			finally
			{
				DeleteStage(stage);
			}
		}, requiresOperationId: true, entry);
	}

	private EditingStep ParseEditingStep(JsonElement op, DocumentEntry entry, AutomationCallContext context)
	{
		if (op.ValueKind != JsonValueKind.Object)
		{
			throw Error("invalid_arguments", "Each editing operation must be an object.");
		}
		string text = String(op, "type");
		bool flag;
		switch (text)
		{
		case "addWatermark":
		case "removeWatermark":
		case "addHeaderFooter":
		case "removeHeaderFooter":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			EditingProperties(op, (!text.StartsWith("add", StringComparison.Ordinal)) ? new string[2] { "type", "pages" } : new string[3] { "type", "pages", "options" });
			int[] pages = Pages(op, entry.PageCount).Distinct().Order().ToArray();
			if (text == "addWatermark")
			{
				JsonElement jsonElement = RequiredEditingOptions(op);
				WatermarkOptions watermarkOptions = ParseEditingWatermark(jsonElement);
				watermarkOptions.Validate();
				string text2 = null;
				if (jsonElement.TryGetProperty("imagePath", out var _))
				{
					text2 = EditingImagePath(String(jsonElement, "imagePath"), context);
				}
				if (text2 == null && string.IsNullOrWhiteSpace(watermarkOptions.Text))
				{
					throw Error("invalid_arguments", "A text watermark requires non-empty text.");
				}
				return new EditingStep(text, op.Clone(), pages, watermarkOptions, null, text2);
			}
			if (text == "addHeaderFooter")
			{
				HeaderFooterOptions headerFooterOptions = ParseEditingHeaderFooter(RequiredEditingOptions(op));
				headerFooterOptions.Validate(entry.PageCount);
				return new EditingStep(text, op.Clone(), pages, null, headerFooterOptions);
			}
			return new EditingStep(text, op.Clone(), pages);
		}
		if (text == "insertImageAnnotation")
		{
			EditingProperties(op, "type", "page", "pageFrameId", "imagePath", "rect", "opacity");
			int num = Page(op, entry);
			RequireEditingFrame(op, entry, num);
			EditingRect(op, "rect");
			EditingNumber(op, "opacity", 1.0, 0.0, 1.0);
			return new EditingStep(text, op.Clone(), new int[1] { num }, null, null, EditingImagePath(String(op, "imagePath"), context));
		}
		if (IsOriginalObjectEdit(text))
		{
			string[] collection = text switch
			{
				"moveObject" => new string[2] { "dx", "dy" }, 
				"scaleObject" => new string[1] { "factor" }, 
				"replaceText" => new string[1] { "text" }, 
				_ => Array.Empty<string>(), 
			};
			JsonElement obj = op;
			List<string> list = new List<string>();
			list.Add("type");
			list.Add("page");
			list.Add("pageFrameId");
			list.Add("objectId");
			list.AddRange(collection);
			EditingProperties(obj, list.ToArray());
			int num2 = Page(op, entry);
			RequireEditingFrame(op, entry, num2);
			if (String(op, "objectId").Length > 80)
			{
				throw Error("invalid_arguments", "objectId is invalid.");
			}
			if (text == "moveObject")
			{
				EditingNumber(op, "dx", null, -100000.0, 100000.0);
				EditingNumber(op, "dy", null, -100000.0, 100000.0);
			}
			if (text == "scaleObject")
			{
				EditingNumber(op, "factor", null, 0.05, 20.0);
			}
			if (text == "replaceText")
			{
				EditingText(op, "text", null, 5000);
			}
			return new EditingStep(text, op.Clone(), new int[1] { num2 });
		}
		throw Error("unsupported_operation", "Unsupported editing operation: " + text);
	}

	private static bool IsOriginalObjectEdit(string type)
	{
		switch (type)
		{
		case "moveObject":
		case "scaleObject":
		case "deleteObject":
		case "replaceText":
			return true;
		default:
			return false;
		}
	}

	private static string[] EditingAllowedOperations(PdfContentKind kind)
	{
		switch (kind)
		{
		case PdfContentKind.Text:
			return new string[4] { "moveObject", "scaleObject", "deleteObject", "replaceText" };
		case PdfContentKind.Image:
		case PdfContentKind.Path:
		case PdfContentKind.Group:
			return new string[3] { "moveObject", "scaleObject", "deleteObject" };
		default:
			return new string[1] { "deleteObject" };
		}
	}

	private static string EditingObjectId(DocumentEntry entry, int page, PdfContentObject obj)
	{
		return "obj_" + Hash(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{entry.Id}\n{entry.Revision}\n{page}\n{obj.Index}"))).Substring(0, 32);
	}

	private static ResolvedEditingStep[] ResolveEditingObjects(PdfDocument doc, DocumentEntry entry, EditingStep[] steps, CancellationToken ct)
	{
		List<ResolvedEditingStep> list = new List<ResolvedEditingStep>();
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		foreach (IGrouping<int, EditingStep> group in from step in steps
			where IsOriginalObjectEdit(step.Type)
			group step by step.Pages[0])
		{
			ct.ThrowIfCancellationRequested();
			Dictionary<string, PdfContentObject> dictionary = PdfContentEditing.ReadObjects(doc, group.Key).ToDictionary((PdfContentObject obj) => EditingObjectId(entry, group.Key, obj), StringComparer.Ordinal);
			foreach (EditingStep item in group)
			{
				string text = String(item.Input, "objectId");
				if (!hashSet.Add(text))
				{
					throw Error("ambiguous_object_operations", "Each original object may be edited only once in one batch; create a new snapshot for another edit.");
				}
				if (!dictionary.TryGetValue(text, out var value))
				{
					throw Error("object_conflict", "Object ID does not belong to this page/document/revision. List page objects again.");
				}
				if (!EditingAllowedOperations(value.Kind).Contains(item.Type, StringComparer.Ordinal))
				{
					throw Error("unsupported_operation", "This object kind does not support the requested edit.");
				}
				list.Add(new ResolvedEditingStep(item, value));
			}
		}
		return list.ToArray();
	}

	private void ApplyEditingWatermark(PdfDocument doc, string displayName, EditingStep step, AutomationCallContext context, CancellationToken ct, ref long vertices, ref long pixels)
	{
		WatermarkOptions watermark = step.Watermark;
		if (watermark.BehindContent && PdfLayers.Read(doc).Count > 0)
		{
			throw Error("unsupported_operation", "Behind-content watermarks cannot preserve existing layer associations. Use an above-content watermark.");
		}
		string imagePath = step.ImagePath;
		(byte[], int, int)? tuple = ((imagePath != null) ? new (byte[], int, int)?(ReadEditingImage(imagePath, context, ref pixels)) : (((byte[], int, int)?)null));
		checked
		{
			using PdfDocument backgroundSource = (watermark.BehindContent ? PageWatermark.Snapshot(doc) : null);
			int[] pages = step.Pages;
			foreach (int num in pages)
			{
				ct.ThrowIfCancellationRequested();
				IReadOnlyList<IReadOnlyList<PdfPoint>> readOnlyList = null;
				double num2;
				double num3;
				if (tuple.HasValue)
				{
					(byte[], int, int) valueOrDefault = tuple.GetValueOrDefault();
					num2 = watermark.ImageWidth;
					num3 = watermark.ImageWidth * (double)valueOrDefault.Item3 / (double)valueOrDefault.Item2;
				}
				else
				{
					string text = watermark.Expand(num, doc.PageCount, Path.GetFileNameWithoutExtension(displayName));
					TextOutline outline = TextOutlineProvider.Get(text, watermark.FontFamily, (float)watermark.FontSize);
					if (outline == null || outline.Polys.Count == 0)
					{
						throw Error("invalid_arguments", "The watermark text/font has no drawable outline.");
					}
					num2 = outline.Width;
					num3 = outline.Height;
					readOnlyList = ((IEnumerable<List<PdfPoint>>)outline.Polys).Select((Func<List<PdfPoint>, IReadOnlyList<PdfPoint>>)((List<PdfPoint> poly) => poly.Select((PdfPoint p) => new PdfPoint(p.X - outline.MinX, p.Y - outline.MinY)).ToArray())).ToArray();
				}
				(double, double) pageSize = doc.GetPageSize(num);
				double num4 = (watermark.RelativeSize ? (pageSize.Item1 * watermark.PageWidthPercent / 100.0 / num2) : 1.0);
				int count = WatermarkOptions.Centers(pageSize.Item1, pageSize.Item2, num2 * num4, num3 * num4, watermark).Count;
				vertices += (readOnlyList?.Sum((Func<IReadOnlyList<PdfPoint>, long>)((IReadOnlyList<PdfPoint> poly) => poly.Count)) ?? 4) * count;
				if (vertices > 2000000)
				{
					throw Error("resource_limit", "Editing decorations exceed two million outline vertices. Reduce text length, tiling, or page range.");
				}
				PageWatermark.Apply(doc, num, watermark, readOnlyList, num2, num3, tuple?.Item1, tuple?.Item2 ?? 0, tuple?.Item3 ?? 0, backgroundSource);
			}
		}
	}

	private static void CheckHeaderFooterOutlineBudget(PdfDocument doc, string displayName, EditingStep step, ref long vertices, CancellationToken ct)
	{
		HeaderFooterOptions headerFooter = step.HeaderFooter;
		int[] array = headerFooter.FilterPages(step.Pages, doc.PageCount);
		checked
		{
			foreach (int pageIndex in array)
			{
				foreach (string template in headerFooter.Templates)
				{
					ct.ThrowIfCancellationRequested();
					string text = headerFooter.Expand(template, pageIndex, doc.PageCount, Path.GetFileNameWithoutExtension(displayName));
					if (!string.IsNullOrWhiteSpace(text))
					{
						vertices += TextOutlineProvider.Get(text, headerFooter.FontFamily, (float)headerFooter.FontSize)?.Polys.Sum(poly => (long)poly.Count) ?? 0;
						if (vertices > 2000000)
						{
							throw Error("resource_limit", "Editing decorations exceed two million outline vertices.");
						}
					}
				}
			}
		}
	}

	private void InsertEditingImage(PdfDocument doc, EditingStep step, AutomationCallContext context, ref long pixels)
	{
		(byte[], int, int) tuple = ReadEditingImage(step.ImagePath, context, ref pixels);
		int index = step.Pages[0];
		PdfRect stampBox = EditingRect(step.Input, "rect");
		(double, double) mediaBox = doc.GetMediaBox(index);
		if (stampBox.X < 0.0 || stampBox.Y < 0.0 || stampBox.X + stampBox.Width > mediaBox.Item1 + 0.01 || stampBox.Y + stampBox.Height > mediaBox.Item2 + 0.01)
		{
			throw Error("invalid_region", "Image rect exceeds the unrotated MediaBox.");
		}
		AnnotSpec annotSpec = new AnnotSpec
		{
			Type = "stamp",
			StampBox = stampBox
		};
		List<PdfPoint> list =
		[
			new PdfPoint(stampBox.X, stampBox.Y),
			new PdfPoint(stampBox.X + stampBox.Width, stampBox.Y + stampBox.Height),
		];
		annotSpec.Pts = list;
		annotSpec.RasterBgra = tuple.Item1;
		annotSpec.RasterW = tuple.Item2;
		annotSpec.RasterH = tuple.Item3;
		annotSpec.FillOpacity = EditingNumber(step.Input, "opacity", 1.0, 0.0, 1.0);
		annotSpec.Text = "";
		annotSpec.StampLabel = "";
		annotSpec.Color = 4278190080u;
		AnnotSpec a = annotSpec;
		nint num2 = doc.OpenPage(index);
		if (num2 == IntPtr.Zero)
		{
			throw Error("processing_failed", "Unable to load the image annotation page.");
		}
		try
		{
			int num3 = PdfiumNative.FPDFPage_GetAnnotCount(num2);
			AnnotPdfWriter.WriteAnnotation(num2, a, mediaBox.Item1, mediaBox.Item2, 0, doc.DocPtr);
			if (PdfiumNative.FPDFPage_GetAnnotCount(num2) != num3 + 1)
			{
				throw Error("processing_failed", "Unable to create the image annotation.");
			}
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num2);
		}
	}

	private string EditingImagePath(string supplied, AutomationCallContext context)
	{
		string path = new AutomationPathPolicy(context.Grant).ResolveInputFile(supplied);
		path = Policy(context).ResolveInputFile(path);
		bool flag;
		switch (Path.GetExtension(path).ToLowerInvariant())
		{
		case ".png":
		case ".jpg":
		case ".jpeg":
		case ".bmp":
		case ".tif":
		case ".tiff":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			throw Error("invalid_arguments", "Image input must be png, jpg, bmp, or tif inside an authorized workspace.");
		}
		return path;
	}

	private (byte[] Bgra, int Width, int Height) ReadEditingImage(string path, AutomationCallContext context, ref long pixels)
	{
		path = EditingImagePath(path, context);
		using FileStream fileStream = Policy(context).OpenInputFile(path);
		long length = fileStream.Length;
		if ((length < 1 || length > 33554432))
		{
			throw Error("resource_limit", "Each image input must be at most 32 MiB.");
		}
		using Bitmap bitmap = new Bitmap(fileStream);
		int width = bitmap.Width;
		int height = bitmap.Height;
		checked
		{
			pixels += unchecked((long)width) * unchecked((long)height);
		}
		if (width < 1 || height < 1 || (long)width * (long)height > 40000000 || pixels > 80000000)
		{
			throw Error("resource_limit", "Images exceed 40 million pixels each or 80 million input pixels per job.");
		}
		using Bitmap bitmap2 = new Bitmap(width, height, PixelFormat.Format32bppArgb);
		using (Graphics graphics = Graphics.FromImage(bitmap2))
		{
			graphics.Clear(Color.Transparent);
			graphics.DrawImage(bitmap, 0, 0, width, height);
		}
		byte[] array = new byte[checked(width * height * 4)];
		BitmapData bitmapData = bitmap2.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
		try
		{
			for (int i = 0; i < height; i++)
			{
				Marshal.Copy(bitmapData.Scan0 + i * bitmapData.Stride, array, i * width * 4, width * 4);
			}
		}
		finally
		{
			bitmap2.UnlockBits(bitmapData);
		}
		return (Bgra: array, Width: width, Height: height);
	}

	private static WatermarkOptions ParseEditingWatermark(JsonElement options)
	{
		EditingProperties(options, "text", "fontFamily", "fontSize", "color", "opacity", "rotation", "anchor", "margin", "offsetX", "offsetY", "tile", "gap", "behindContent", "imagePath", "imageWidth", "relativeSize", "pageWidthPercent");
		return new WatermarkOptions
		{
			Text = EditingText(options, "text", "内部测试", 8000),
			FontFamily = EditingText(options, "fontFamily", "Microsoft YaHei", 256),
			FontSize = EditingNumber(options, "fontSize", 48.0, 1.0, 500.0),
			Color = EditingColor(options, 4286611584u),
			Opacity = EditingNumber(options, "opacity", 0.25, 0.0, 1.0),
			Rotation = EditingNumber(options, "rotation", -30.0, -360.0, 360.0),
			Anchor = EditingEnum(options, "anchor", "center", new Dictionary<string, WatermarkAnchor>
			{
				{
					"topLeft",
					WatermarkAnchor.TopLeft
				},
				{
					"topCenter",
					WatermarkAnchor.TopCenter
				},
				{
					"topRight",
					WatermarkAnchor.TopRight
				},
				{
					"middleLeft",
					WatermarkAnchor.MiddleLeft
				},
				{
					"center",
					WatermarkAnchor.Center
				},
				{
					"middleRight",
					WatermarkAnchor.MiddleRight
				},
				{
					"bottomLeft",
					WatermarkAnchor.BottomLeft
				},
				{
					"bottomCenter",
					WatermarkAnchor.BottomCenter
				},
				{
					"bottomRight",
					WatermarkAnchor.BottomRight
				}
			}),
			Margin = EditingNumber(options, "margin", 24.0, 0.0, 2000.0),
			OffsetX = EditingNumber(options, "offsetX", 0.0, -5000.0, 5000.0),
			OffsetY = EditingNumber(options, "offsetY", 0.0, -5000.0, 5000.0),
			Tile = Boolean(options, "tile", fallback: false),
			Gap = EditingNumber(options, "gap", 72.0, 8.0, 1000.0),
			BehindContent = Boolean(options, "behindContent", fallback: false),
			ImageWidth = EditingNumber(options, "imageWidth", 180.0, 1.0, 3000.0),
			RelativeSize = Boolean(options, "relativeSize", fallback: false),
			PageWidthPercent = EditingNumber(options, "pageWidthPercent", 35.0, 1.0, 100.0)
		};
	}

	private static HeaderFooterOptions ParseEditingHeaderFooter(JsonElement options)
	{
		EditingProperties(options, "headerLeft", "headerCenter", "headerRight", "footerLeft", "footerCenter", "footerRight", "fontFamily", "fontSize", "color", "opacity", "horizontalMargin", "verticalMargin", "firstPage", "startNumber", "numberStyle", "parity", "replaceExisting");
		return new HeaderFooterOptions
		{
			HeaderLeft = EditingText(options, "headerLeft", "", 2000),
			HeaderCenter = EditingText(options, "headerCenter", "", 2000),
			HeaderRight = EditingText(options, "headerRight", "", 2000),
			FooterLeft = EditingText(options, "footerLeft", "", 2000),
			FooterCenter = EditingText(options, "footerCenter", "{page}", 2000),
			FooterRight = EditingText(options, "footerRight", "", 2000),
			FontFamily = EditingText(options, "fontFamily", "Microsoft YaHei", 256),
			FontSize = EditingNumber(options, "fontSize", 10.0, 1.0, 200.0),
			Color = EditingColor(options, 4282400832u),
			Opacity = EditingNumber(options, "opacity", 1.0, 0.0, 1.0),
			HorizontalMargin = EditingNumber(options, "horizontalMargin", 24.0, 0.0, 2000.0),
			VerticalMargin = EditingNumber(options, "verticalMargin", 24.0, 0.0, 2000.0),
			FirstPage = Integer(options, "firstPage", 1, 1, 10000),
			StartNumber = Integer(options, "startNumber", 1, 1, 1000000),
			NumberStyle = EditingEnum(options, "numberStyle", "decimal", new Dictionary<string, HeaderFooterNumberStyle>
			{
				{
					"decimal",
					HeaderFooterNumberStyle.Decimal
				},
				{
					"upperRoman",
					HeaderFooterNumberStyle.UpperRoman
				},
				{
					"lowerRoman",
					HeaderFooterNumberStyle.LowerRoman
				},
				{
					"upperLetters",
					HeaderFooterNumberStyle.UpperLetters
				},
				{
					"lowerLetters",
					HeaderFooterNumberStyle.LowerLetters
				}
			}),
			Parity = EditingEnum(options, "parity", "all", new Dictionary<string, HeaderFooterParity>
			{
				{
					"all",
					HeaderFooterParity.All
				},
				{
					"odd",
					HeaderFooterParity.Odd
				},
				{
					"even",
					HeaderFooterParity.Even
				}
			}),
			ReplaceExisting = Boolean(options, "replaceExisting", fallback: true)
		};
	}

	private static T EditingEnum<T>(JsonElement options, string name, string fallback, Dictionary<string, T> values)
	{
		string key = OptionalString(options, name, fallback);
		if (!values.TryGetValue(key, out T value))
		{
			throw Error("invalid_arguments", name + " has an unsupported value.");
		}
		return value;
	}

	private static uint EditingColor(JsonElement options, uint fallback)
	{
		if (!options.TryGetProperty("color", out var value))
		{
			return fallback;
		}
		string text = ((value.ValueKind == JsonValueKind.String) ? value.GetString() : "");
		if (text.Length != 7 || text[0] != '#' || !uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var result))
		{
			throw Error("invalid_arguments", "color must be #RRGGBB.");
		}
		return 0xFF000000u | result;
	}

	private static JsonElement RequiredEditingOptions(JsonElement op)
	{
		if (!op.TryGetProperty("options", out var value) || value.ValueKind != JsonValueKind.Object)
		{
			throw Error("invalid_arguments", "An options object is required.");
		}
		return value;
	}

	private static string EditingText(JsonElement obj, string name, string? fallback, int max)
	{
		if (!obj.TryGetProperty(name, out var value))
		{
			if (fallback != null)
			{
				return fallback;
			}
			throw Error("invalid_arguments", "Missing " + name + ".");
		}
		if (value.ValueKind != JsonValueKind.String || value.GetString().Length > max)
		{
			throw Error("invalid_arguments", name + " must be a string of at most " + max + " characters.");
		}
		return value.GetString();
	}

	private static double EditingNumber(JsonElement obj, string name, double? fallback, double min, double max)
	{
		if (!obj.TryGetProperty(name, out var value))
		{
			if (fallback.HasValue)
			{
				return fallback.Value;
			}
			throw Error("invalid_arguments", "Missing " + name + ".");
		}
		if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var value2) || !double.IsFinite(value2) || value2 < min || value2 > max)
		{
			throw Error("invalid_arguments", name + " is outside the finite range " + min + "–" + max + ".");
		}
		return value2;
	}

	private static PdfRect EditingRect(JsonElement op, string name)
	{
		if (!op.TryGetProperty(name, out var value))
		{
			throw Error("invalid_arguments", "Missing " + name + ".");
		}
		EditingProperties(value, "x", "y", "width", "height");
		return new PdfRect(EditingNumber(value, "x", null, 0.0, 100000.0), EditingNumber(value, "y", null, 0.0, 100000.0), EditingNumber(value, "width", null, 0.001, 100000.0), EditingNumber(value, "height", null, 0.001, 100000.0));
	}

	private static void EditingProperties(JsonElement obj, params string[] allowed)
	{
		if (obj.ValueKind != JsonValueKind.Object)
		{
			throw Error("invalid_arguments", "Editing arguments/options must be an object.");
		}
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		foreach (JsonProperty item in obj.EnumerateObject())
		{
			if (!hashSet.Add(item.Name) || !allowed.Contains(item.Name, StringComparer.Ordinal))
			{
				throw Error("invalid_arguments", "Unknown or repeated editing argument: " + item.Name);
			}
		}
	}

	private static void RequireEditingRevision(JsonElement args)
	{
		if (!args.TryGetProperty("expectedRevision", out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var value2) || value2 < 0)
		{
			throw Error("invalid_arguments", "expectedRevision is required for content editing.");
		}
	}

	private void RequireEditingFrame(JsonElement args, DocumentEntry entry, int page)
	{
		if (!args.TryGetProperty("pageFrameId", out var value) || value.ValueKind != JsonValueKind.String)
		{
			throw Error("invalid_arguments", "pageFrameId is required for object/image coordinates.");
		}
		ValidateFrame(args, entry, page);
	}

	private static void CheckEditingObjectsBudget(PdfDocument doc, IEnumerable<int> pages)
	{
		long num = 0L;
		foreach (int page in pages)
		{
			nint num2 = doc.OpenPage(page);
			if (num2 == IntPtr.Zero)
			{
				throw Error("processing_failed", "Unable to load editing page.");
			}
			try
			{
				int num3 = PdfiumNative.FPDFPage_CountObjects(num2);
				if (num3 > 100000 || (num += num3) > 500000)
				{
					throw Error("resource_limit", "Editing supports at most 100,000 top-level objects per page and 500,000 objects per job.");
				}
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(num2);
			}
		}
	}

	public void RevokeScope(string clientScope)
	{
		lock (_sync)
		{
			if (_disposed)
			{
				return;
			}
			if (_scopeCancellations.Remove(clientScope, out CancellationTokenSource value))
			{
				value.Cancel();
				value.Dispose();
			}
			foreach (Job item in _jobs.Values.Where((Job j) =>
			{
				bool flag = j.ClientScope == clientScope;
				if (flag)
				{
					bool flag2;
					switch (j.State)
					{
					case "queued":
					case "running":
					case "cancelRequested":
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					flag = flag2;
				}
				return flag;
			}))
			{
				item.Cancellation.Cancel();
				if (!item.Committed)
				{
					item.State = "cancelRequested";
				}
			}
			DocumentEntry[] array = _documents.Values.Where((DocumentEntry d) => d.Owner.EndsWith("\n" + clientScope, StringComparison.Ordinal)).ToArray();
			foreach (DocumentEntry documentEntry in array)
			{
				documentEntry.Closed = true;
				_documents.Remove(documentEntry.Id);
			}
			DrawingPlan[] array2 = _plans.Values.Where((DrawingPlan p) => p.Owner.EndsWith("\n" + clientScope, StringComparison.Ordinal)).ToArray();
			foreach (DrawingPlan drawingPlan in array2)
			{
				_plans.Remove(drawingPlan.Id);
			}
		}
	}

	private JsonElement StartJob(string tool, JsonElement args, AutomationCallContext context, CancellationToken callerCancellation, Func<Job, CancellationToken, Task<JsonElement>> work, bool requiresOperationId = false, DocumentEntry? retainedDocument = null)
	{
		Check(context, callerCancellation);
		string text = OperationId(args, context);
		if (requiresOperationId && string.IsNullOrWhiteSpace(text))
		{
			throw Error("operation_id_required", "创建输出必须提供 operationId，以保证重试不会重复写入。");
		}
		AutomationProtocol.ValidateOperationId(text);
		string text2 = Hash(Encoding.UTF8.GetBytes(tool + "\n" + CanonicalJson(args)));
		string key = Owner(context) + "\n" + text;
		lock (_sync)
		{
			if (text != null && _operations.TryGetValue(key, out (string, string) value))
			{
				if (value.Item1 != text2)
				{
					throw Error("operation_conflict", "相同 operationId 对应了不同参数，请查询原任务或使用新 ID。");
				}
				return JobDto(_jobs[value.Item2], context);
			}
			if (Enumerable.Count(_jobs.Values, (Job j) =>
			{
				switch (j.State)
				{
				case "queued":
				case "running":
				case "cancelRequested":
					return true;
				default:
					return false;
				}
			}) >= 16)
			{
				throw Error("resource_limit", "后台最多允许 16 个排队或运行中的任务。");
			}
			if (_jobs.Count >= 256)
			{
				throw Error("resource_limit", "当前进程已保留 256 份任务记录，请在确认结果后重启自动化后台；不会遗忘已使用 operationId。");
			}
			long retainedBytes = retainedDocument?.Bytes.LongLength ?? 0;
			if (_retainedJobBytes + retainedBytes + _documents.Values.Sum((DocumentEntry d) => d.Bytes.LongLength) > 536870912)
			{
				throw Error("resource_limit", "已受理任务和文档快照合计达到 512 MiB，请等待任务完成或关闭不用的文档。");
			}
			Job job = new Job
			{
				Id = Guid.NewGuid().ToString("N"),
				Owner = Owner(context),
				ClientScope = context.ClientScope,
				AuthorizationFingerprint = AuthorizationFingerprint(context),
				Tool = tool,
				RequestHash = text2,
				Cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token)
			};
			job.JournalPath = ((_stateDirectory == null) ? null : Path.Combine(_stateDirectory, job.Id + ".job.json"));
			if (args.TryGetProperty("outputPath", out var value2) && value2.ValueKind == JsonValueKind.String)
			{
				job.PlannedOutputPaths = new string[1] { value2.GetString() };
			}
			PersistJob(job);
			_retainedJobBytes += retainedBytes;
			_jobs.Add(job.Id, job);
			if (text != null)
			{
				_operations.Add(key, (text2, job.Id));
			}
			job.Task = Task.Run(async () =>
			{
				bool entered = false;
				try
				{
					await _jobQueue.WaitAsync(job.Cancellation.Token).ConfigureAwait(continueOnCapturedContext: false);
					entered = true;
					lock (_sync)
					{
						job.Cancellation.Token.ThrowIfCancellationRequested();
						job.State = "running";
						job.Stage = "执行中";
					}
					PersistJob(job);
					JsonElement value3 = await work(job, job.Cancellation.Token).ConfigureAwait(continueOnCapturedContext: false);
					lock (_sync)
					{
						job.Result = value3;
						job.State = "completed";
						job.Stage = "完成";
						job.Progress = 1.0;
					}
				}
				catch (OperationCanceledException)
				{
					lock (_sync)
					{
						job.State = (job.Committed ? "completed" : "cancelled");
						job.Stage = (job.Committed ? "输出已提交" : "已取消");
					}
				}
				catch (Exception ex2)
				{
					lock (_sync)
					{
						job.State = "failed";
						job.Stage = "失败";
						job.Error = ex2 switch
						{
							AutomationException failure => new { code = failure.Code, message = failure.Message },
							UnauthorizedAccessException => new { code = "PATH_ACCESS_DENIED", message = "系统拒绝访问文件或目录，请检查本地权限和已授权范围。" },
							_ => new { code = "processing_failed", message = ex2.Message }
						};
					}
				}
				finally
				{
					PersistJob(job, required: false);
					lock (_sync)
					{
						_retainedJobBytes -= retainedBytes;
					}
					retainedDocument = null;
					work = null;
					if (entered)
					{
						_jobQueue.Release();
					}
				}
			});
			return JobDto(job, context);
		}
	}

	private static string? OperationId(JsonElement args, AutomationCallContext context)
	{
		string text = (args.TryGetProperty("operationId", out var value) ? value.GetString() : null);
		if (text != null && context.OperationId != null && text != context.OperationId)
		{
			throw Error("operation_conflict", "参数与请求信封的 operationId 不一致。");
		}
		string? obj = context.OperationId ?? text;
		AutomationProtocol.ValidateOperationId(obj);
		return obj;
	}

	private JsonElement? TryReplay(string tool, JsonElement args, AutomationCallContext context)
	{
		string text = OperationId(args, context);
		if (text == null)
		{
			return null;
		}
		string text2 = Hash(Encoding.UTF8.GetBytes(tool + "\n" + CanonicalJson(args)));
		lock (_sync)
		{
			if (!_operations.TryGetValue(Owner(context) + "\n" + text, out (string, string) value))
			{
				return null;
			}
			if (value.Item1 != text2)
			{
				throw Error("operation_conflict", "相同 operationId 对应了不同参数，请查询原任务或使用新 ID。");
			}
			return JobDto(_jobs[value.Item2], context);
		}
	}

	private JsonElement GetJob(JsonElement args, AutomationCallContext context)
	{
		lock (_sync)
		{
			string key = String(args, "jobId");
			if (!_jobs.TryGetValue(key, out Job value) || value.Owner != Owner(context))
			{
				throw Error("job_not_found", "任务不存在或不属于当前连接。");
			}
			return JobDto(value, context);
		}
	}

	private JsonElement CancelJob(JsonElement args, AutomationCallContext context)
	{
		lock (_sync)
		{
			string key = String(args, "jobId");
			if (!_jobs.TryGetValue(key, out Job value) || value.Owner != Owner(context))
			{
				throw Error("job_not_found", "任务不存在或不属于当前连接。");
			}
			bool flag;
			switch (value.State)
			{
			case "queued":
			case "running":
			case "cancelRequested":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag && !value.Committed)
			{
				value.State = "cancelRequested";
				value.Stage = "正在取消";
				value.Cancellation.Cancel();
			}
			return JobDto(value, context);
		}
	}

	private JsonElement JobDto(Job job, AutomationCallContext context)
	{
		bool flag = job.AuthorizationFingerprint == AuthorizationFingerprint(context);
		return AutomationJson.Serialize(new
		{
			jobId = job.Id,
			state = job.State,
			progress = job.Progress,
			stage = job.Stage,
			result = (flag ? job.Result : ((JsonElement?)null)),
			error = (flag ? job.Error : new
			{
				code = "authorization_changed",
				message = "授权范围已改变，旧任务结果已隐藏；已发布的文件不会自动删除。"
			}),
			createdUtc = job.CreatedUtc,
			outputCommitted = job.Committed,
			journalPath = (flag ? job.JournalPath : null),
			checkpointPath = (flag ? job.CheckpointPath : null),
			persistenceWarning = job.PersistenceWarning
		});
	}

	private void Progress(Job job, string stage, double progress)
	{
		bool flag;
		lock (_sync)
		{
			job.Stage = stage;
			job.Progress = Math.Clamp(progress, 0.0, 1.0);
			flag = DateTime.UtcNow - job.LastPersistUtc > TimeSpan.FromMilliseconds(500L);
			if (flag)
			{
				job.LastPersistUtc = DateTime.UtcNow;
			}
		}
		if (flag)
		{
			PersistJob(job);
		}
	}

	private static string CanonicalJson(JsonElement value)
	{
		using (MemoryStream memoryStream = new MemoryStream())
		{
			using (Utf8JsonWriter writer = new Utf8JsonWriter(memoryStream))
			{
				Write(writer, value);
			}
			return Encoding.UTF8.GetString(memoryStream.ToArray());
		}
		static void Write(Utf8JsonWriter utf8JsonWriter, JsonElement v)
		{
			if (v.ValueKind == JsonValueKind.Object)
			{
				utf8JsonWriter.WriteStartObject();
				foreach (JsonProperty item in v.EnumerateObject().OrderBy((JsonProperty p) => p.Name, StringComparer.Ordinal))
				{
					utf8JsonWriter.WritePropertyName(item.Name);
					Write(utf8JsonWriter, item.Value);
				}
				utf8JsonWriter.WriteEndObject();
			}
			else if (v.ValueKind == JsonValueKind.Array)
			{
				utf8JsonWriter.WriteStartArray();
				foreach (JsonElement item2 in v.EnumerateArray())
				{
					Write(utf8JsonWriter, item2);
				}
				utf8JsonWriter.WriteEndArray();
			}
			else
			{
				v.WriteTo(utf8JsonWriter);
			}
		}
	}

	private JsonElement ExportImages(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		DocumentEntry entry = GetDocument(args, context);
		int[] pages = Pages(args, entry.PageCount);
		int dpi = Integer(args, "dpi", 150, 72, 600);
		int scale = Integer(args, "scale", 1, 1, 4);
		RasterFormat format = ParseFormat(OptionalString(args, "format", "png"));
		RasterColor color = ParseColor(OptionalString(args, "color", "color"));
		bool joined = Boolean(args, "joined", fallback: false);
		bool includeLineWeights = Boolean(args, "includeLineWeights", fallback: true);
		AutomationPathPolicy automationPathPolicy = Policy(context);
		string output = automationPathPolicy.ResolveOutputFile(String(args, "outputPath"));
		string ext = format switch
		{
			RasterFormat.Png => ".png", 
			RasterFormat.Jpg => ".jpg", 
			RasterFormat.Bmp => ".bmp", 
			_ => ".tif", 
		};
		if (!Path.GetExtension(output).Equals(ext, StringComparison.OrdinalIgnoreCase) && (format != RasterFormat.Jpg || !Path.GetExtension(output).Equals(".jpeg", StringComparison.OrdinalIgnoreCase)) && (format != RasterFormat.Tif || !Path.GetExtension(output).Equals(".tiff", StringComparison.OrdinalIgnoreCase)))
		{
			throw Error("invalid_arguments", "outputPath 扩展名需与 format 一致。");
		}
		string[] targets = ((!joined && pages.Length != 1) ? pages.Select((int p, int i) => Path.Combine(Path.GetDirectoryName(output), Path.GetFileNameWithoutExtension(output) + $"-{i + 1:D4}-p{p + 1}" + ext)).ToArray() : new string[1] { output });
		string[] array = targets;
		foreach (string path in array)
		{
			automationPathPolicy.ResolveOutputFile(path);
		}
		return StartJob("lypdf_export_images", args, context, ct, async (Job job, CancellationToken token) =>
		{
			lock (_sync)
			{
				job.PlannedOutputPaths = targets;
			}
			PersistJob(job);
			string[] stages = targets.Select((string t) => t + "." + Guid.NewGuid().ToString("N") + ".lypdf-tmp").ToArray();
			List<object> committed = new List<object>();
			try
			{
				await WithDocumentAsync(entry, (PdfDocument doc) =>
				{
					RasterPagePlan[] array3 = MakePlans(doc, pages, dpi, scale);
					RasterExport.ImageSize(array3, joined, format);
					using RasterRenderSource preparedSource = new RasterRenderSource(doc, includeLineWeights);
					int total = (joined ? 1 : array3.Length);
					int i;
					for (i = 0; i < total; i++)
					{
						token.ThrowIfCancellationRequested();
						using (Policy(context).PinOutputDirectory(stages[i]))
						{
							RasterImageEncoder.Write(stages[i], doc, joined ? array3 : new RasterPagePlan[1] { array3[i] }, joined, format, color, dpi * scale, token, null, includeLineWeights, (int a, int b) =>
							{
								Progress(job, $"渲染图片 {i + 1}/{total}", ((double)i + (double)a / (double)Math.Max(1, b)) / (double)total * 0.9);
							}, preparedSource);
						}
					}
					return true;
				}, token, retainedSnapshot: true);
				token.ThrowIfCancellationRequested();
				Progress(job, "发布图片输出", 0.95);
				PersistJob(job);
				for (int num2 = 0; num2 < stages.Length; num2++)
				{
					EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
					Policy(context).CommitNewOutput(stages[num2], targets[num2]);
					lock (_sync)
					{
						job.Committed = true;
						job.Result = AutomationJson.Serialize(new
						{
							files = committed.ToArray(),
							outputPaths = targets.Take(num2 + 1).ToArray(),
							partial = (num2 + 1 < stages.Length),
							artifactMetadataPending = true
						});
					}
					PersistJob(job, required: false);
					committed.Add(Artifact(targets[num2], (format == RasterFormat.Jpg) ? "image/jpeg" : ("image/" + ((format == RasterFormat.Tif) ? "tiff" : format.ToString().ToLowerInvariant()))));
				}
				return AutomationJson.Serialize(new
				{
					documentId = entry.Id,
					documentRevision = entry.Revision,
					files = committed.ToArray(),
					partial = false,
					dpi = dpi * scale,
					warnings = ((targets.Length <= 1) ? Array.Empty<string>() : new string[1] { "逐页多文件发布不是跨文件原子事务；失败时已发布文件保留并记录于任务结果。" })
				});
			}
			finally
			{
				string[] array2 = stages;
				for (int num3 = 0; num3 < array2.Length; num3++)
				{
					DeleteStage(array2[num3]);
				}
			}
		}, requiresOperationId: true, entry);
	}

	private JsonElement ExportRasterPdf(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		DocumentEntry entry = GetDocument(args, context);
		int[] pages = Pages(args, entry.PageCount);
		int dpi = Integer(args, "dpi", 150, 72, 600);
		int scale = Integer(args, "scale", 1, 1, 4);
		RasterColor color = ParseColor(OptionalString(args, "color", "color"));
		bool includeLineWeights = Boolean(args, "includeLineWeights", fallback: true);
		AutomationPathPolicy policy = Policy(context);
		string path = policy.ResolveOutputFile(String(args, "outputPath"));
		RequirePdf(path);
		return StartJob("lypdf_export_raster_pdf", args, context, ct, async (Job job, CancellationToken token) =>
		{
			string stage = path + "." + Guid.NewGuid().ToString("N") + ".lypdf-tmp";
			try
			{
				await WithDocumentAsync(entry, (PdfDocument doc) =>
				{
					RasterPagePlan[] pages2 = MakePlans(doc, pages, dpi, scale);
					using FileStream fileStream = policy.CreateOutputFile(stage);
					RasterExport.WritePdf(fileStream, doc, pages2, color, token, null, includeLineWeights, (int a, int b) =>
					{
						Progress(job, $"输出纯图 PDF {a}/{b}", (double)a / (double)Math.Max(1, b) * 0.95);
					});
					fileStream.Flush(flushToDisk: true);
					return true;
				}, token, retainedSnapshot: true);
				token.ThrowIfCancellationRequested();
				Progress(job, "发布纯图 PDF", 0.98);
				PersistJob(job);
				EnsureDocumentAuthorized(entry, context, retainedSnapshot: true);
				Policy(context).CommitNewOutput(stage, path);
				lock (_sync)
				{
					job.Committed = true;
					job.Result = AutomationJson.Serialize(new
					{
						outputPath = path,
						artifactMetadataPending = true
					});
				}
				PersistJob(job, required: false);
				JsonElement jsonElement = AutomationJson.Serialize(new
				{
					documentId = entry.Id,
					documentRevision = entry.Revision,
					pageCount = pages.Length,
					artifact = Artifact(path, "application/pdf")
				});
				lock (_sync)
				{
					job.Result = jsonElement;
					return jsonElement;
				}
			}
			finally
			{
				DeleteStage(stage);
			}
		}, requiresOperationId: true, entry);
	}

	private static RasterPagePlan[] MakePlans(PdfDocument doc, int[] pages, int dpi, int scale)
	{
		RasterPagePlan[] array = pages.Select((int p) =>
		{
			var (widthPt, heightPt) = doc.GetPageSize(p);
			return RasterExport.Plan(p, widthPt, heightPt, dpi, scale);
		}).ToArray();
		if (array.Sum((RasterPagePlan p) => (long)p.Width * (long)p.Height) > 400000000 || array.Any((RasterPagePlan p) => p.Width > 100000 || p.Height > 100000))
		{
			throw Error("resource_limit", "单任务最多输出四亿像素、单边十万像素；请降低 DPI/倍数或分批导出。");
		}
		return array;
	}

	private static RasterFormat ParseFormat(string value)
	{
		switch (value.ToLowerInvariant())
		{
		case "png":
			return RasterFormat.Png;
		case "jpg":
		case "jpeg":
			return RasterFormat.Jpg;
		case "bmp":
			return RasterFormat.Bmp;
		case "tif":
		case "tiff":
			return RasterFormat.Tif;
		default:
			throw Error("invalid_arguments", "图片格式仅支持 png、jpg、bmp、tif。");
		}
	}

	private static RasterColor ParseColor(string value)
	{
		return value switch
		{
			"color" => RasterColor.Color, 
			"grayscale" => RasterColor.Grayscale, 
			"blackWhite" => RasterColor.BlackWhite, 
			_ => throw Error("invalid_arguments", "颜色仅支持 color、grayscale、blackWhite。"), 
		};
	}

	private static void RequirePdf(string path)
	{
		if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
		{
			throw Error("invalid_arguments", "输出文件扩展名必须为 .pdf。");
		}
	}

	private static object Artifact(string path, string mime)
	{
		using FileStream fileStream = File.OpenRead(path);
		return new
		{
			artifactId = Guid.NewGuid().ToString("N"),
			name = Path.GetFileName(path),
			outputPath = path,
			mimeType = mime,
			length = fileStream.Length,
			sha256 = Convert.ToHexString(SHA256.HashData(fileStream)).ToLowerInvariant()
		};
	}

	private static void DeleteStage(string path)
	{
		if (Path.GetFileName(path).EndsWith(".lypdf-tmp", StringComparison.Ordinal) && File.Exists(path))
		{
			File.Delete(path);
		}
	}

	private void PersistJob(Job job, bool required = true)
	{
		if (_stateDirectory == null)
		{
			return;
		}
		try
		{
			JsonElement value;
			lock (_sync)
			{
				value = AutomationJson.Serialize(new
				{
					schemaVersion = 1,
					jobId = job.Id,
					Tool = job.Tool,
					RequestHash = job.RequestHash,
					CreatedUtc = job.CreatedUtc,
					updatedUtc = DateTime.UtcNow,
					State = job.State,
					Stage = job.Stage,
					Progress = job.Progress,
					Committed = job.Committed,
					PlannedOutputPaths = job.PlannedOutputPaths,
					result = job.Result,
					error = job.Error,
					checkpointPath = job.CheckpointPath,
					recoveryPolicy = "证据记录，不自动重放。若进程异常退出且状态仍为 queued/running/cancelRequested，视为 unknownAfterCrash；检查记录的输出文件后再决定重试。"
				});
			}
			WriteState(job.JournalPath, value, replace: true);
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is AutomationException))
		{
			lock (_sync)
			{
				job.PersistenceWarning = "本地任务记录写入失败：" + ex.Message;
			}
			if (required)
			{
				throw Error("journal_failed", "无法持久记录任务阶段，已停止后续处理：" + ex.Message);
			}
		}
	}

	private void SavePlanCheckpoint(DrawingPlan plan, Job job)
	{
		if (_stateDirectory == null)
		{
			return;
		}
		string text = (plan.CheckpointPath = Path.Combine(_stateDirectory, plan.Id + ".plan.json"));
		WriteState(text, PlanDto(plan), replace: false);
		lock (_sync)
		{
			plan.CheckpointPath = text;
			job.CheckpointPath = text;
		}
	}

	private void WriteState(string path, JsonElement value, bool replace)
	{
		if (_stateDirectory == null)
		{
			return;
		}
		AutomationPathPolicy automationPathPolicy = new AutomationPathPolicy(new AutomationGrant
		{
			Enabled = true,
			WorkspaceRoots = new string[1] { _stateDirectory },
			OutputRoots = new string[1] { _stateDirectory },
			AllowCreateOutputs = true
		});
		string text = path + "." + Guid.NewGuid().ToString("N") + ".lypdf-tmp";
		using (automationPathPolicy.PinOutputDirectory(text))
		{
			try
			{
				using (FileStream fileStream = automationPathPolicy.CreateOutputFile(text))
				{
					JsonSerializer.Serialize(fileStream, value, AutomationJson.Options);
					fileStream.Flush(flushToDisk: true);
				}
				if (replace)
				{
					File.Move(text, path, overwrite: true);
				}
				else
				{
					automationPathPolicy.CommitNewOutput(text, path);
				}
			}
			finally
			{
				DeleteStage(text);
			}
		}
	}

	private async Task<JsonElement> VerifySignaturesAsync(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal) { "documentId", "expectedRevision", "mode", "timeoutSeconds", "networkTimeoutSeconds", "maxSignatures" };
		HashSet<string> hashSet2 = new HashSet<string>(StringComparer.Ordinal);
		foreach (JsonProperty item in args.EnumerateObject())
		{
			if (!hashSet.Contains(item.Name) || !hashSet2.Add(item.Name))
			{
				throw Error("invalid_arguments", "Unknown or duplicate signature verification argument.");
			}
		}
		if (!args.TryGetProperty("documentId", out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
		{
			throw Error("invalid_arguments", "documentId must be a non-empty string.");
		}
		if (args.TryGetProperty("expectedRevision", out var value2) && (value2.ValueKind != JsonValueKind.Number || !value2.TryGetInt64(out var value3) || value3 < 0))
		{
			throw Error("invalid_arguments", "expectedRevision must be a nonnegative integer.");
		}
		string mode = "offline";
		if (args.TryGetProperty("mode", out var value4))
		{
			bool flag = value4.ValueKind != JsonValueKind.String;
			if (!flag)
			{
				string text = value4.GetString();
				bool flag2 = ((text == "offline" || text == "online"));
				flag = !flag2;
			}
			if (flag)
			{
				throw Error("invalid_arguments", "mode must be offline or online. Network checks require an explicit online value.");
			}
			mode = value4.GetString();
		}
		int num = Bound("timeoutSeconds", 30, 1, 60);
		int maximum = Bound("maxSignatures", 32, 1, 256);
		int networkTimeout = Bound("networkTimeoutSeconds", 5, 1, 15);
		if (mode == "offline" && hashSet2.Contains("networkTimeoutSeconds"))
		{
			throw Error("conflicting_arguments", "networkTimeoutSeconds is only allowed with explicit mode online.");
		}
		if (networkTimeout > num && mode == "online")
		{
			throw Error("conflicting_arguments", "networkTimeoutSeconds must not exceed timeoutSeconds.");
		}
		DocumentEntry entry = GetDocument(args, context);
		if (entry.SignatureCount > maximum)
		{
			throw Error("resource_limit", "Signature count exceeds maxSignatures; no partial verification was performed.");
		}
		using (CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct))
		{
			budget.CancelAfter(TimeSpan.FromSeconds(num));
			try
			{
				await _signatureVerificationSlots.WaitAsync(budget.Token).ConfigureAwait(continueOnCapturedContext: false);
				try
				{
					PdfSignatureInventory pdfSignatureInventory = await WithDocumentAsync(entry, (PdfDocument document) => document.ReadSignatureInventory(), budget.Token).ConfigureAwait(continueOnCapturedContext: false);
					if (pdfSignatureInventory.Signatures.Count > maximum)
					{
						throw Error("resource_limit", "Signature inventory exceeds maxSignatures; no partial verification was performed.");
					}
					PdfSignatureVerificationReport report = await PdfSignatureVerifier.VerifyAsync(entry.Bytes, pdfSignatureInventory, new PdfSignatureVerificationOptions(mode == "online", networkTimeout), budget.Token).WaitAsync(budget.Token).ConfigureAwait(continueOnCapturedContext: false);
					lock (_sync)
					{
						if (entry.Closed || !_documents.TryGetValue(entry.Id, out DocumentEntry value5) || entry != value5)
						{
							throw Error("document_closed", "The verified snapshot was closed; the result was discarded.");
						}
					}
					EnsureDocumentAuthorized(entry, context);
					return AutomationJson.Serialize(new
					{
						documentId = entry.Id,
						documentRevision = entry.Revision,
						sourceRevision = entry.Revision,
						sourceKind = "immutableSnapshot",
						sha256 = entry.Sha256,
						sourceUnchanged = true,
						validationStatus = "checkedWithIndependentResults",
						report = report,
						warnings = new string[3] { "Checks are independent. A valid mathematical signature does not prove signer trust, revocation status, trusted time, or safe later revisions.", "Windows trust is used; Acrobat AATL/EUTL trust lists are not imported. No certificate is installed.", "Subsequent revision permissions are conservatively reported; incomplete PDF semantic analysis never receives an overall valid result." }
					});
				}
				finally
				{
					_signatureVerificationSlots.Release();
				}
			}
			catch (OperationCanceledException) when (!ct.IsCancellationRequested && budget.IsCancellationRequested)
			{
				throw Error("verification_timeout", "Signature verification exceeded timeoutSeconds; no completed validation report is returned. A native certificate URL lookup may finish within its separate bounded timeout.");
			}
			catch (PdfSignatureReadBudgetException)
			{
				throw Error("resource_limit", "Signature metadata exceeds the 256-signature or 64 MiB inventory limit.");
			}
		}
		int Bound(string name, int fallback, int minimum, int num2)
		{
			if (!args.TryGetProperty(name, out var value6))
			{
				return fallback;
			}
			if (value6.ValueKind != JsonValueKind.Number || !value6.TryGetInt32(out var value7) || value7 < minimum || value7 > num2)
			{
				throw Error("invalid_arguments", $"{name} must be an integer from {minimum} to {num2}.");
			}
			return value7;
		}
	}
}
