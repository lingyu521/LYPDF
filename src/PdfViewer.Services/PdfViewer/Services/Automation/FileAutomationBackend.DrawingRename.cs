using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Automation;
using PdfViewer.Drawings;
using PdfViewer.Ocr;
using PdfViewer.Services.Drawings;

namespace PdfViewer.Services.Automation;

public sealed partial class FileAutomationBackend
{
	private sealed class DrawingRenameDraft(DrawingFolderOperationPlan plan, int reviewCount, int skippedCount)
	{
		public DrawingFolderOperationPlan Plan { get; } = plan;
		public int ReviewCount { get; } = reviewCount;
		public int SkippedCount { get; } = skippedCount;
		public bool Committed { get; set; }
	}

	private sealed class DrawingRenameProgress(Action<DrawingFolderProgress> report) : IProgress<DrawingFolderProgress>
	{
		public void Report(DrawingFolderProgress value) => report(value);
	}

	private JsonElement PrepareDrawingRename(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		ValidateRenameArguments(args, "folder", "outputDirectory", "recursive", "templateSchemeId", "strategy", "operationId");
		string schemeId = String(args, "templateSchemeId");
		string authorization = AuthorizationFingerprint(context);
		var initialPolicy = new AutomationPathPolicy(context.Grant);
		string folder = Path.TrimEndingDirectorySeparator(initialPolicy.ResolveInputDirectory(String(args, "folder")));
		Policy(context).ResolveInputDirectory(folder);
		string defaultOutput = Path.Combine(folder, "重命名");
		string output = initialPolicy.ResolveOutputDirectory(OptionalString(args, "outputDirectory", defaultOutput));
		Policy(context).ResolveOutputDirectory(output);
		if (folder.Equals(output, StringComparison.OrdinalIgnoreCase))
			throw Error("invalid_arguments", "复制目标目录必须与源目录不同。");

		bool recursive = Boolean(args, "recursive", false);
		OcrStrategy strategy = OptionalString(args, "strategy", "preferNative") switch
		{
			"nativeOnly" => OcrStrategy.NativeOnly,
			"preferNative" => OcrStrategy.PreferNative,
			"forceOcr" => OcrStrategy.ForceOcr,
			_ => throw Error("invalid_arguments", "未知的图框文字识别方式。")
		};
		var excluded = new List<string> { defaultOutput };
		if (output.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
			excluded.Add(output);
		var options = new DrawingFolderScanOptions(folder, recursive, excluded, MaximumFiles: 100);
		return StartJob("lypdf_prepare_drawing_rename", args, context, ct, async (job, token) =>
		{
			EnsureDrawingRenameAuthorization(job, context, token, authorization);
			var livePolicy = Policy(context);
			var scheme = DrawingTemplates.ReadCatalog().Schemes.SingleOrDefault(item => item.Id.Equals(schemeId, StringComparison.OrdinalIgnoreCase))
				?? throw Error("template_scheme_not_found", "本机找不到指定的图框方案，请用 lypdf_list_drawing_templates 获取用户的已保存方案。");
			var readableLayouts = scheme.Layouts.Where(layout => layout.State == DrawingTemplateStore.LayoutState.Ready)
				.Select(layout => layout.Template).OfType<DrawingInfoTemplate>()
				.ToDictionary(template => template.Id);
			if (!readableLayouts.Values.Any(template => template.Fields.Any(field => field.Key == "drawingNumber") &&
				template.Fields.Any(field => field.Key == "drawingTitle")))
				throw Error("template_scheme_unreadable", "指定方案需要至少一个已校准且定义了图号及图名的图幅。");
			var service = DrawingRenameService();
			var batch = await service.RecognizeForRenameAsync(options, scheme, strategy, Read, Pin,
				new DrawingRenameProgress(progress => Progress(job,
					progress.Stage == "scan" ? $"检查图幅 {progress.Done}/{progress.Total}" : $"读取图框 {progress.Done}/{progress.Total}",
					(progress.Stage == "scan" ? 0 : 0.20) + (progress.Stage == "scan" ? 0.20 : 0.65) * ProgressPart(progress))),
				token).ConfigureAwait(false);
			EnsureDrawingRenameAuthorization(job, context, token);
			Progress(job, "检查文件名和目标目录", 0.9);
			var outputOptions = new DrawingFolderOutputOptions(output, DrawingFolderOutputMode.Copy, AllowNeedsReview: true);
			using (livePolicy.PinOutputDirectoryTree(output))
				batch = await service.CheckNamesAsync(batch, outputOptions, token, Read).ConfigureAwait(false);

			var candidates = batch.Rows.Where(row => row.Included).ToArray();
			int needsReview = candidates.Count(row => row.Status == DrawingFolderRowStatus.NeedsReview);
			var plan = candidates.Length != 0 && candidates.All(row => row.NameIssues.Count == 0)
				? DrawingFolderService.BuildCheckedPlan(batch, outputOptions)
				: null;
			JsonElement preview = AutomationJson.Serialize(new
			{
				folder, outputDirectory = output, recursive, namingFormat = "专业_图号_版本_图名.pdf",
				templateScheme = new { scheme.Id, scheme.Name, scheme.Revision },
				planId = plan == null ? null : job.Id,
				planHash = plan?.PlanHash,
				canCommit = plan != null,
				sourceCount = batch.Rows.Count,
				copyCount = candidates.Length,
				skippedCount = batch.Rows.Count - candidates.Length,
				reviewCount = needsReview,
				warnings = batch.Warnings,
				rows = batch.Rows.Select(row => new
				{
					sourceFile = row.RelativePath,
					fileName = row.Included ? row.NewFileName : null,
					templateId = row.Template?.Id,
					templateRevision = row.Template?.Revision,
					templateName = row.Template is { } reference ? readableLayouts.GetValueOrDefault(reference.Id)?.Name : null,
					paper = row.PaperName,
					readingRotation = row.ReadRotationQuarterTurns * 90,
					included = row.Included,
					needsReview = row.Status == DrawingFolderRowStatus.NeedsReview,
					fields = row.Fields,
					warnings = row.Warnings,
					blockingIssues = row.NameIssues,
					error = row.Error
				}).ToArray()
			});
			if (Encoding.UTF8.GetByteCount(preview.GetRawText()) > 3145728)
				throw Error("resource_limit", "图框复核信息超过单次返回上限，请按目录分批处理。");
			EnsureDrawingRenameAuthorization(job, context, token);
			lock (_sync)
			{
				if (plan != null)
					job.RenameDraft = new DrawingRenameDraft(plan, needsReview, batch.Rows.Count - candidates.Length);
			}
			return preview;

			Task<byte[]> Read(string path, CancellationToken cancellation)
			{
				EnsureDrawingRenameAuthorization(job, context, cancellation);
				initialPolicy.ResolveInputFile(path);
				return ReadSourceAsync(path, livePolicy, cancellation);
			}

			IDisposable Pin(string path)
			{
				EnsureDrawingRenameAuthorization(job, context, token);
				initialPolicy.ResolveInputDirectory(path);
				return livePolicy.PinInputDirectory(path);
			}
		});
	}

	private JsonElement CommitDrawingRename(JsonElement args, AutomationCallContext context, CancellationToken ct)
	{
		ValidateRenameArguments(args, "planId", "planHash", "allowNeedsReview", "operationId");
		string id = String(args, "planId");
		string hash = String(args, "planHash");
		bool allowNeedsReview = Boolean(args, "allowNeedsReview", false);
		string authorization;
		DrawingRenameDraft draft;
		lock (_sync)
		{
			if (!_jobs.TryGetValue(id, out var prepared) || prepared.Owner != Owner(context) ||
				prepared.State != "completed" || prepared.RenameDraft is not { } review)
				throw Error("plan_not_found", "重命名计划不可用，请先完成图框读取和文件名预检。");
			if (prepared.AuthorizationFingerprint != AuthorizationFingerprint(context))
				throw Error("authorization_changed", "授权已改变，请重新预检重命名。");
			if (review.Plan.PlanHash != hash)
				throw Error("plan_conflict", "请使用预览返回的 planHash。");
			if (review.Committed)
				throw Error("plan_committed", "此重命名计划已完成，请查询原提交任务。");
			if (review.ReviewCount != 0 && !allowNeedsReview)
				throw Error("review_required", "有图名或字段需要复核。核对预览后可使用 allowNeedsReview 提交。");
			authorization = prepared.AuthorizationFingerprint;
			draft = review;
		}

		return StartJob("lypdf_commit_drawing_rename", args, context, ct, async (job, token) =>
		{
			EnsureDrawingRenameAuthorization(job, context, token, authorization);
			var plan = draft.Plan;
			lock (_sync)
			{
				if (draft.Committed)
					throw Error("plan_committed", "此重命名计划已完成。");
				job.PlannedOutputPaths = plan.Entries.Select(entry => entry.TargetPath).ToArray();
			}
			PersistJob(job);
			var initialPolicy = new AutomationPathPolicy(context.Grant);
			var livePolicy = Policy(context);
			initialPolicy.ResolveOutputDirectory(plan.OutputDirectory);
			using var outputPin = livePolicy.PinOutputDirectoryTree(plan.OutputDirectory);
			var inputs = new List<FileStream>(plan.Entries.Count);
			try
			{
				foreach (var file in plan.Entries)
				{
					EnsureDrawingRenameAuthorization(job, context, token);
					initialPolicy.ResolveInputFile(file.SourcePath);
					inputs.Add(livePolicy.OpenInputFile(file.SourcePath));
				}
				var result = await DrawingRenameService().ExecuteAsync(plan, progress: new DrawingRenameProgress(progress =>
				{
					(double start, double fraction, string title) = progress.Stage switch
					{
						"verifySources" => (0.0, 0.25, "核验源文件"),
						"stageFiles" => (0.25, 0.55, "复制图纸"),
						"publishFiles" => (0.8, 0.2, "发布重命名结果"),
						_ => (0.0, 0.0, "恢复文件")
					};
					// Cancel forward work on a grant change while letting rollback finish.
					if (fraction > 0 && job.AuthorizationFingerprint != AuthorizationFingerprint(context))
						throw new OperationCanceledException("Drawing rename authorization changed.", token);
					Progress(job, $"{title} {progress.Done}/{progress.Total}", start + fraction * ProgressPart(progress));
				}), ct: token).ConfigureAwait(false);
				JsonElement receipt = AutomationJson.Serialize(new
				{
					planId = id, planHash = plan.PlanHash, outputDirectory = plan.OutputDirectory,
					result.Succeeded, result.Failed, skipped = draft.SkippedCount + result.Skipped, result.Cancelled,
					result.Errors, drawingOperationJournal = result.JournalPath,
					files = result.Succeeded == plan.Entries.Count
						? plan.Entries.Select(entry => new
						{
							entry.SourcePath, outputPath = entry.TargetPath,
							sha256 = entry.SourceSha256, length = entry.SourceLength
						}).ToArray()
						: null
				});
				lock (_sync)
				{
					job.Result = receipt;
					if (result.Succeeded == plan.Entries.Count && result.Failed == 0)
					{
						draft.Committed = true;
						job.Committed = true;
					}
				}
				if (result.Cancelled)
					throw new OperationCanceledException(token);
				if (result.Succeeded != plan.Entries.Count || result.Failed != 0)
					throw Error("drawing_rename_failed", result.Errors.FirstOrDefault() ?? "未能提交重命名文件。");
				return receipt;
			}
			finally
			{
				foreach (var input in inputs)
					input.Dispose();
			}
		}, requiresOperationId: true);
	}

	private DrawingFolderService DrawingRenameService() => new(DrawingTemplates, new DrawingInfoService(() => GetOcr()),
		new DrawingFolderExecutor(_stateDirectory == null ? null : Path.Combine(_stateDirectory, "drawing-rename")));

	private void EnsureDrawingRenameAuthorization(Job job, AutomationCallContext context, CancellationToken token, string? expected = null)
	{
		Check(context, token);
		if ((expected != null && job.AuthorizationFingerprint != expected) ||
			job.AuthorizationFingerprint != AuthorizationFingerprint(context))
			throw Error("authorization_changed", "授权已改变，请重新预检重命名。");
	}

	private static double ProgressPart(DrawingFolderProgress progress) =>
		progress.Total == 0 ? 0 : (double)progress.Done / progress.Total;

	private static void ValidateRenameArguments(JsonElement args, params string[] expected)
	{
		var keys = new HashSet<string>(StringComparer.Ordinal);
		if (args.EnumerateObject().Any(property => !expected.Contains(property.Name) || !keys.Add(property.Name)))
			throw Error("invalid_arguments", "图纸重命名请求包含不支持或重复的参数。");
	}
}
