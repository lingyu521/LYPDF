// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using Reader = PdfViewer.PdfPageInheritance.SnapshotReader;
using Ref = PdfViewer.PdfPageInheritance.SnapshotReader.Ref;
using Dict = System.Collections.Generic.Dictionary<string,string>;
using Entry = PdfViewer.MarkPlan.Entry;

namespace PdfViewer;

public sealed partial class WatermarkReview
{
	private sealed record Change(string ContentHash, string[] Annotations, MarkBox[] Areas, string[] Dropped);

	private string AnnotationKey(string value)
	{
		string raw=reader.Resolve(value);
		if(!raw.StartsWith("<<",StringComparison.Ordinal))return Digest(raw);
		var item=Reader.ParseDictionary(raw);
		var action=Child(item,"A");
		return Digest(string.Join("\n",Value(item,"Subtype"),Value(item,"Rect"),Value(item,"F"),Value(item,"NM"),
			Value(item,"Contents"),Value(item,"CL"),Value(action,"S"),Value(action,"URI")));
	}
	public byte[] Apply(MarkPlan plan, IEnumerable<string> ids, CancellationToken token=default, IProgress<int>? progress=null)
	{
		if(plan.Owner!=this || plan.SampleOnly || plan.ReadOnlyResult)throw Invalid();
		var selected=plan.Select(ids);
		var trial=BuildTrial(plan,selected,token,out var proof);
		var hidden=selected.Where(id=>plan.Index[id].Item.Kind==MarkKind.HiddenUrl).ToArray();
		if(hidden.Length>0 && hidden.Length!=selected.Length)
		{
			// Visible changes must never mask a changed pixel from a hidden label.
			using var source=new PdfDocument(bytes);
			using var labelsOnly=new PdfDocument(BuildTrial(plan,hidden,token,out var labels));
			foreach(int page in labels.Keys)
			{
				token.ThrowIfCancellationRequested();
				if(!Render(source,page,1200).Pixels.AsSpan().SequenceEqual(Render(labelsOnly,page,1200).Pixels))
					throw Invalid();
			}
		}
		// Only a full save may leave the process. Superseded instructions and
		// unreachable objects in the temporary revision must not be published.
		byte[] final;
		using var candidate=new PdfDocument(trial);
		final=Save(candidate);
		Verify(candidate,final,proof,token,progress);
		plan.VerifiedOutput=(HashBytes(final),selected);
		return final;
	}

	private byte[] BuildTrial(MarkPlan plan,IEnumerable<string> ids,CancellationToken token,out Dictionary<int,Change> proof)
	{
		if (plan.Owner!=this) throw Invalid();
		var chosen=plan.Select(ids);
		if (chosen.Length==0)throw new InvalidOperationException("No watermarks selected.");
		var changes=new SortedDictionary<int,Dict>();
		var streams=new Dictionary<int,byte[]>();
		proof=new Dictionary<int,Change>();
		int next=reader.NextObjectNumber;
		foreach(var group in chosen.Select(k=>plan.Index[k]).GroupBy(x=>x.Item.Page))
		{
			token.ThrowIfCancellationRequested();
			int index=group.Key;
			var page=reader.Dictionary(pages[index]);
			var content=group.Where(x=>x.Start>=0).OrderBy(x=>x.Start).ToList();
			string original=content.Count==0?"":Contents(page);
			var result=new StringBuilder(original.Length);
			int position=0;
			foreach(var entry in content)
			{
				if (entry.Start<position || entry.End>original.Length || entry.End<=entry.Start)
					throw new InvalidOperationException("Overlapping selections. Choose a group or its members.");
				result.Append(original,position,entry.Start-position);
				result.Append('\n');
				position=entry.End;
			}
			result.Append(original,position,original.Length-position);
			if(content.Any(e=>e.CloseState))result.Append("\nQ\n");
			string body=result.ToString();
			var dropped=new List<string>();
			if(content.Count!=0)
			{
				using var output=new MemoryStream();
				using(var zip=new ZLibStream(output,CompressionLevel.Optimal,true))zip.Write(Encoding.Latin1.GetBytes(body));
				int stream=checked(next++);
				streams.Add(stream,output.ToArray());
				changes.Add(stream,new Dict {["Length"]=output.Length.ToString(CultureInfo.InvariantCulture),["Filter"]="/FlateDecode"});
				page["Contents"]=Reader.FormatReference(new Ref(stream,0));
				var names=content.SelectMany(x=>x.Names).ToHashSet(StringComparer.Ordinal);
				if(names.Count!=0)
				{
					// Isolate both dictionaries at the page. Preserve every other use, including
					// references from forms that inherit their caller's resource dictionary.
					var res=Resources(page);
					var xobj=Child(res,"XObject");
					var ops=new Operators(body);
					while(ops.Next()) if(ops.Op=="Do")names.Remove(Name(ops.Arg(0)));
					bool inherits=xobj.Any(kv=>!names.Contains(kv.Key) && reader.Dictionary(reader.Reference(kv.Value)) is var d &&
						Value(d,"Subtype")=="/Form" && !d.ContainsKey("Resources"));
					if(!inherits)
					{
						foreach(string key in names)
							if(xobj.Remove(key))dropped.Add(key);
						res["XObject"]=Reader.Serialize(xobj);
						page["Resources"]=Reader.Serialize(res);
					}
					// Removing the last transparency Form changes compositing in readers that
					// choose a different blending path for an otherwise opaque page.
					if (content.Any(c=>c.Transparency) && !page.ContainsKey("Group") &&
						!xobj.Values.Any(v=>Value(Child(reader.Dictionary(reader.Reference(v)),"Group"),"S")=="/Transparency"))
						page["Group"]="<< /Type /Group /S /Transparency >>";
				}
			}
			var removed=group.Where(e=>e.Annot>=0).Select(e=>e.Annot).ToHashSet();
			var annotations=page.TryGetValue("Annots",out var raw) && Value(page,"Annots")!="null"?
				reader.ArrayItems(raw).ToArray():Array.Empty<string>();
			if(removed.Any(i=>i>=annotations.Length))throw Invalid();
			if(removed.Count!=0)
				page["Annots"]="["+string.Join(" ",annotations.Where((_,i)=>!removed.Contains(i)))+"]";
			proof[index]=new(content.Count==0?"":Digest(body),annotations.Where((_,i)=>!removed.Contains(i)).Select(AnnotationKey).ToArray(),
				group.Where(x=>x.Item.Kind is not (MarkKind.HiddenUrl or MarkKind.Link)).Select(x=>x.Item.Bounds).ToArray(),dropped.ToArray());
			changes.Add(pages[index].Number,page);
		}
		token.ThrowIfCancellationRequested();
		return reader.Append(changes,streams);
	}

	private void Verify(PdfDocument trial,byte[] final, Dictionary<int,Change> changes, CancellationToken token, IProgress<int>? progress)
	{
		using var old=new PdfDocument(bytes);
		using var doc=new PdfDocument(final);
		if (doc.PageCount!=PageCount || doc.HasSignatures || !PdfLayers.Read(old).SequenceEqual(PdfLayers.Read(doc)) ||
			!JsonSerializer.SerializeToUtf8Bytes(old.GetBookmarksTree()).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(doc.GetBookmarksTree())))
			throw Invalid();
		var check=new WatermarkReview(final,doc,token);
		for(int i=0;i<PageCount;i++)
		{
			token.ThrowIfCancellationRequested();
			if(geometry[i]!=check.geometry[i] || old.GetMediaBox(i)!=doc.GetMediaBox(i))throw Invalid();
			if(!changes.TryGetValue(i,out var change))continue;
			var page=check.reader.Dictionary(check.pages[i]);
			if (change.ContentHash!="" && Digest(check.Contents(page))!=change.ContentHash)throw Invalid();
			var names=check.Child(check.Resources(page),"XObject");
			if(change.Dropped.Any(names.ContainsKey)) throw Invalid();
			var annotations=check.Value(page,"Annots");
			var retained=annotations.StartsWith('[')?check.reader.ArrayItems(annotations).Select(check.AnnotationKey):Enumerable.Empty<string>();
			if(!retained.SequenceEqual(change.Annotations))throw Invalid();
			var before=Render(old,i,900);
			var after=Render(doc,i,900);
			if (before.Width!=after.Width || before.Height!=after.Height ||
				!Render(trial,i,900).Pixels.AsSpan().SequenceEqual(after.Pixels))throw Invalid();
			var a=MemoryMarshal.Cast<byte,uint>(before.Pixels.AsSpan());
			var b=MemoryMarshal.Cast<byte,uint>(after.Pixels.AsSpan());
			for (int j=0; j<a.Length;j++)
			{
				if (a[j]==b[j])continue;
				int x=j%before.Width, y=j/before.Width;
				bool local=false;
				foreach(var region in change.Areas)
					if(x>=region.X*before.Width-3 && x<=region.Right*before.Width+3 &&
						y>=region.Y*before.Height-3 && y<=region.Bottom*before.Height+3){local=true;break;}
				if(!local)throw new IOException($"Unexpected rendering change on page {i+1} ({x},{y}).");
			}
			progress?.Report(i+1);
		}
		token.ThrowIfCancellationRequested();
	}

	// Same renderer and selections as commit. Only one page and two bitmaps are needed.
	public RenderedBitmap Preview(int page,int size,MarkPlan? plan=null,IEnumerable<string>? selected=null,CancellationToken token=default)
	{
		if ((uint)page>=(uint)PageCount)throw new ArgumentOutOfRangeException(nameof(page));
		token.ThrowIfCancellationRequested();
		string[] ids=plan?.Select(selected??[],[page])??[];
		using var doc=new PdfDocument(ids.Length==0?bytes:BuildTrial(plan!,ids,token,out _));
		return Render(doc,page,size);
	}

	public static RenderedBitmap Render(PdfDocument document,int pageIndex,int size)
	{
		var (pw,ph)=document.GetPageSize(pageIndex);
		if(!(pw>0 && ph>0 && double.IsFinite(pw+ph)))throw Invalid();
		double scale=Math.Clamp(size,48,4096)/Math.Max(pw,ph);
		int w=Math.Max(1,(int)Math.Round(pw*scale)),h=Math.Max(1,(int)Math.Round(ph*scale));
		nint page=document.OpenPage(pageIndex);
		if(page==0)throw Invalid();
		try
		{
			nint bitmap=PdfiumNative.FPDFBitmap_CreateEx(w,h,4,0,0);
			if(bitmap==0)throw Invalid();
			try
			{
				PdfiumNative.FPDFBitmap_FillRect(bitmap,0,0,w,h,uint.MaxValue);
				PdfiumNative.FPDF_RenderPageBitmap(bitmap,page,0,0,w,h,0,1);
				byte[] result=new byte[w*h*4];
				int stride=PdfiumNative.FPDFBitmap_GetStride(bitmap);
				nint ptr=PdfiumNative.FPDFBitmap_GetBuffer(bitmap);
				if(stride<w*4 || ptr==0)throw Invalid();
				for(int y=0;y<h;y++)Marshal.Copy(ptr+y*stride,result,y*w*4,w*4);
				return new(w,h,scale*72,scale*72,result);
			}
			finally{PdfiumNative.FPDFBitmap_Destroy(bitmap);}
		}
		finally{PdfiumNative.FPDF_ClosePage(page);}
	}
}
