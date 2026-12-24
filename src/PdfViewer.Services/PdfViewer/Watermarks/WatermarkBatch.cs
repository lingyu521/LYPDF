// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Services.Watermarks;

public enum MarkStatus { NotStarted, Ready, Skipped, Failed, Written, WrittenWarning, Changed, Canceled, Restricted }
public sealed record MarkFile(string Path, string Output, MarkStatus Status = MarkStatus.NotStarted, string Error = "",
	int Pages = 0, string Identity = "", string Hash = "", long Modified = 0, MarkRule? Rule = null,
	IReadOnlyList<MarkItem>? Candidates = null)
{
	public IReadOnlyList<MarkItem> Items => Candidates ?? Array.Empty<MarkItem>();
	public bool Retryable => Status is MarkStatus.Failed or MarkStatus.Changed or MarkStatus.NotStarted or MarkStatus.Canceled;
	public string[] Selection(IEnumerable<string> chosen)
	{
		var ids=chosen.ToHashSet(StringComparer.Ordinal);
		return Items.Where(x=>x.CanRemove && ids.Contains(x.Id) && (x.Parent==null || ids.Contains(x.Parent)))
			.Select(x=>x.Id).ToArray();
	}
}

// Preflight retains metadata only. One PDF at a time owns the native gate.
// File identity is supplied by the Windows host, including hard-link resolution.
public sealed class WatermarkBatch(Func<string,string?> identity)
{
	public const string FolderName = "LYPDF-Clean";
	private static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
	private string Key(string path) => identity(path) ?? Path.GetFullPath(path);
	public static IEnumerable<string> Collect(string root,string? output,bool recurse,CancellationToken token)
	{
		var pending=new Stack<string>();
		pending.Push(Path.GetFullPath(root));
		string? exclude=output==null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
		var options=new EnumerationOptions { IgnoreInaccessible=true, AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System };
		while(pending.TryPop(out string? folder))
		{
			token.ThrowIfCancellationRequested();
			if(Paths.Equals(Path.TrimEndingDirectorySeparator(folder),exclude) || Paths.Equals(Path.GetFileName(folder),FolderName))continue;
			foreach(string file in Directory.EnumerateFiles(folder,"*.pdf",options))
			{
				token.ThrowIfCancellationRequested();
				yield return file;
			}
			if(recurse)foreach(var dir in Directory.EnumerateDirectories(folder,"*",options))pending.Push(dir);
		}
	}

	public IReadOnlyList<MarkFile> Queue(IEnumerable<string> files,string? output=null,IEnumerable<MarkFile>? prior=null)
	{
		var list=new List<MarkFile>();
		var seen=new HashSet<string>(Paths);
		var reserved=new HashSet<string>(Paths);
		foreach(var row in prior??[]){seen.Add(Key(row.Path));reserved.Add(row.Output);}
		foreach(var file in files)
		{
			if(string.IsNullOrWhiteSpace(file))continue;
			string path=Path.GetFullPath(file);
			if(!Paths.Equals(Path.GetExtension(path),".pdf") || !seen.Add(Key(path)))continue;
			string dest=output??Path.Combine(Path.GetDirectoryName(path)!,FolderName);
			string stem=Path.GetFileNameWithoutExtension(path)+"-clean";
			string target=Path.Combine(dest,stem+".pdf");
			for(int n=2;File.Exists(target) || Directory.Exists(target) || !reserved.Add(target);n++)
				target=Path.Combine(dest,stem+"-"+n+".pdf");
			list.Add(new(path,target));
		}
		return list.AsReadOnly();
	}

	private static bool Recoverable(Exception ex) => ex is not (OutOfMemoryException or AccessViolationException);
	private static MarkFile ReportError(MarkFile row,Exception ex) =>
		row with {Status=ex switch {OperationCanceledException=>MarkStatus.Canceled, StaleException=>MarkStatus.Changed,
			RestrictedException=>MarkStatus.Restricted, _=>MarkStatus.Failed}, Error=ex.Message};
	private sealed class StaleException() : IOException("Source changed. Run preflight again.");
	private sealed class RestrictedException() : IOException("Signed or restricted PDF.");

	private (WatermarkReview Review,MarkPlan Plan) Scan(string path,MarkRule? rule,CancellationToken token,IProgress<int>? progress)
	{
		using var doc=new PdfDocument(path);
		if(doc.HasSignatures || !doc.AllowsEditRecovery || !PdfTextUrlWatermark.CanModifyPageContent(doc))
			throw new RestrictedException();
		var review=WatermarkReview.Capture(doc,token);
		return (review,review.Scan(token,progress,rule:rule));
	}

	public async Task<MarkFile> InspectAsync(MarkFile row,MarkRule? rule,CancellationToken token,IProgress<int>? progress=null)
	{
		if(!row.Retryable && row.Status!=MarkStatus.Ready)return row;
		var pending=new MarkFile(row.Path,row.Output,Rule:rule);
		try
		{
			using var lease=await PdfiumGate.EnterAsync(token).ConfigureAwait(false);
			return await Task.Run(() =>
			{
				using var guard=File.OpenRead(row.Path);
				var key=Key(row.Path);
				var modified=File.GetLastWriteTimeUtc(row.Path).Ticks;
				var (review,plan)=Scan(row.Path,rule,token,progress);
				if(Key(row.Path)!=key || Convert.ToHexString(SHA256.HashData(guard))!=review.Hash)throw new StaleException();
				return pending with {Identity=key, Hash=review.Hash, Modified=modified, Pages=review.PageCount,
					Candidates=plan.Items,Status=plan.Items.Any(x=>x.CanRemove)? MarkStatus.Ready:MarkStatus.Skipped };
			},token).ConfigureAwait(false);
		}
		catch(Exception ex) when(Recoverable(ex)){return ReportError(pending,ex);}
	}

	private void Check(MarkFile row,FileStream input)
	{
		input.Position=0;
		if(Key(row.Path)!=row.Identity || File.GetLastWriteTimeUtc(row.Path).Ticks!=row.Modified ||
			Convert.ToHexString(SHA256.HashData(input))!=row.Hash)throw new StaleException();
	}

	public async Task<MarkFile> WriteAsync(MarkFile row,IEnumerable<string> chosen,CancellationToken token,
		Action? checkSession=null,IProgress<int>? progress=null)
	{
		if(row.Status!=MarkStatus.Ready)return row;
		string[] ids=row.Selection(chosen);
		if(ids.Length==0)return row with {Status=MarkStatus.Skipped};
		bool written=false;
		try
		{
			checkSession?.Invoke();
			using var guard=File.OpenRead(row.Path);
			byte[] bytes;
			using(await PdfiumGate.EnterAsync(token))
			{
				bytes=await Task.Run(() =>
				{
					Check(row,guard);
					var (review,plan)=Scan(row.Path,row.Rule,token,null);
					if(review.Hash!=row.Hash || row.Pages!=review.PageCount || !plan.Items.SequenceEqual(row.Items))
						throw new StaleException();
					return review.Apply(plan,ids,token,progress);
				},token);
			}
			checkSession?.Invoke();
			await Task.Run(() =>
			{
				Check(row,guard);
				token.ThrowIfCancellationRequested();
				Directory.CreateDirectory(Path.GetDirectoryName(row.Output)!);
				AtomicFile.WriteNew(row.Output,stream=>{stream.Write(bytes);token.ThrowIfCancellationRequested();});
				written=true;
				VerifyOutput(row.Output,bytes);
			},token);
			return row with {Status=MarkStatus.Written};
		}
		catch(Exception ex) when(Recoverable(ex))
		{
			return written?row with {Status=MarkStatus.WrittenWarning,Error=ex.Message}:ReportError(row,ex);
		}
	}

	public static void VerifyOutput(string path,byte[] expected)
	{
		using var saved=File.OpenRead(path);
		if(!SHA256.HashData(saved).AsSpan().SequenceEqual(SHA256.HashData(expected)))
			throw new IOException("The written copy could not be verified.");
	}
}
