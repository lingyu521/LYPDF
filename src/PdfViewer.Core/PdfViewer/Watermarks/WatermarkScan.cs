// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading;
using Reader = PdfViewer.PdfPageInheritance.SnapshotReader;
using Ref = PdfViewer.PdfPageInheritance.SnapshotReader.Ref;
using Dict = System.Collections.Generic.Dictionary<string, string>;
using Entry = PdfViewer.MarkPlan.Entry;

namespace PdfViewer;

public sealed partial class WatermarkReview
{
	private sealed record Candidate(Entry Entry, string Source);
	private sealed record Tag(int Start, int Depth, int First, string Source, bool Own, bool Header, bool Layer)
	{
		public bool Mixed;
		public bool StandardWatermark;
		public bool LayeredText;
		public bool Wrapped;
		public bool Closed;
	}
	private sealed record PathGroup(Matrix3x2 Matrix, double Alpha, int Start, int First, int TagDepth, string Style)
	{
		public bool Other;
	}

	// A lexer, not a substring search. Parenthesized strings, hex strings, comments,
	// dictionaries and arrays cannot inject an operator. Inline images are not tokenized.
	private sealed class Operators(string text)
	{
		private readonly PdfPageInheritance.ValueReader lexer = new(text);
		private readonly (int Start,int End)[] args = new (int,int)[128];
		public int Count, Start;
		public int End => lexer.Position;
		public string Op = "";
		public string Arg(int i) => i>=0 && i<Count ? text[args[i].Start..args[i].End] : "";
		public float N(int i) => i>=0 && i<Count && float.TryParse(text.AsSpan(args[i].Start,args[i].End-args[i].Start),
			NumberStyles.Float,CultureInfo.InvariantCulture,out float n) && float.IsFinite(n) ? n : throw Invalid();

		public bool Next()
		{
			Count=0;
			while (true)
			{
				lexer.Skip();
				int at=lexer.Position;
				if (at==text.Length) return Count==0 ? false : throw Invalid();
				if (Count==0) Start=at;
				char c=text[at];
				if (c is '(' or '<' or '[' or '/')
					lexer.Read(0);
				else
				{
					while (lexer.Position<text.Length && !PdfPageInheritance.ValueReader.Delimiter(text[lexer.Position]))
						lexer.Position++;
					if (at==lexer.Position) throw Invalid();
					if (!char.IsAsciiDigit(c) && c is not ('-' or '+' or '.'))
					{
						Op=text[at..lexer.Position];
						if (Op is "BI" or "ID" or "EI") throw Invalid();
						if (Op is not ("true" or "false" or "null")) return true;
					}
				}
				if (Count==args.Length) throw Invalid();
				args[Count++]=(at,lexer.Position);
			}
		}
	}

	private static string SourceName(Reader reader, Dict resource)
	{
		string subtype = Name(resource.GetValueOrDefault("Subtype",""));
		if (WaterName(subtype)) return subtype;
		if (resource.TryGetValue("PieceInfo",out var raw) && reader.Resolve(raw) is string s && s.StartsWith("<<",StringComparison.Ordinal))
		{
			foreach (var kv in Reader.ParseDictionary(s))
			{
				string val=reader.Resolve(kv.Value);
				if (!val.StartsWith("<<",StringComparison.Ordinal)) continue;
				var d=Reader.ParseDictionary(val);
				foreach (string key in new[] {"Private","Type","Subtype"})
				{
					string marker=Name(d.GetValueOrDefault(key,""));
					if (WaterName(marker)) return marker;
				}
			}
		}
		return "";
	}

	private static MarkEvidence? Match(MarkRule rule, MarkRule r)
	{
		if (rule.Kind!=r.Kind) return null;
		if (r.Fingerprint.Length!=0 && r.Fingerprint==rule.Fingerprint) return MarkEvidence.Exact;
		if (r.Kind==MarkKind.HiddenUrl) return null;
		bool closeShape = r.Shape.Length!=0 && r.Shape==rule.Shape;
		bool image = r.HasVisual && rule.HasVisual && BitOperations.PopCount(r.Visual ^ rule.Visual)<=8;
		if (r.Kind == MarkKind.Image ? !image : !closeShape && !image) return null;
		double aspect = Math.Abs(Math.Log(Math.Max(.0001,r.Aspect)/Math.Max(.0001,rule.Aspect)));
		double distance = Math.Abs(r.Bounds.X-rule.Bounds.X) + Math.Abs(r.Bounds.Y-rule.Bounds.Y);
		int score=(image?4:0)+(closeShape?3:0)+(aspect<.19?2:0)+(distance<.16?2:0)+
			(Math.Abs(r.Opacity-rule.Opacity)<.15?1:0)+(r.Rotation==rule.Rotation?1:0)+
			(Math.Abs(r.Order-rule.Order)<.22?1:0)+(r.HasLink && rule.HasLink?2:0);
		return score>=8 && (aspect<.36 || image) ? MarkEvidence.Similar : null;
	}

	public MarkPlan Scan(CancellationToken token = default, IProgress<int>? progress = null,
		int? samplePage = null, MarkBox? sample = null, MarkRule? rule = null)
	{
		if (samplePage.HasValue && ((uint)samplePage.Value>=(uint)PageCount || sample is not { Valid:true })) throw Invalid();
		var all=new List<Entry>();
		var cache=new Dictionary<int,Feature>();
		using var scans=new ScanTextReader(bytes);
		using var visuals=sample!=null || rule?.Kind==MarkKind.Image ? new ImageSamples(bytes) : null;
		for(int page = samplePage??0; page < (samplePage+1??PageCount); page++)
		{
			token.ThrowIfCancellationRequested();
			try
			{
				Dict dictionary=reader.Dictionary(pages[page]);
				var list=Analyze(page,dictionary,cache,sample,rule,visuals,scans,token);
				// A distributed pattern is a separate workflow. Do not silently turn
				// hundreds of individual placements into one default deletion.
				var tiles=list.Where(c=>c.Entry.Item is {Rule:not null,Reason:MarkEvidence.Artifact or MarkEvidence.Resource or MarkEvidence.LayeredText})
					.GroupBy(c=>c.Entry.Item.Rule!.Fingerprint)
					.Where(g=>g.Count()>=16 && g.Select(c=>c.Entry.Item.Bounds)
						.Select(b=>((int)(b.X*5),(int)(b.Y*5))).Distinct().Count()>=8)
					.Select(g=>g.Key).ToHashSet();
				if(tiles.Count!=0)
					for(int j=0;j<list.Count;j++)
					{
						var c=list[j];var item=c.Entry.Item;
						if(item.Rule!=null && tiles.Contains(item.Rule.Fingerprint))
							list[j]=c with {Entry=c.Entry with {Item=item with {CanRemove=false,Reason=MarkEvidence.Tiled,Confidence=MarkConfidence.Keep}}};
					}
				var links=ReadAnnotations(page,dictionary,list);
				var ids=new HashSet<string>(StringComparer.Ordinal);
				foreach(var c in list)
				{
					var item=c.Entry.Item;
					if (sample is MarkBox region && (region.Intersection(item.Bounds)<=0 || item.Bounds.Area>region.Area*16)) continue;
					var evidence=item.Reason;
					if(item.Rule!=null)
					{
						var feature=item.Rule with {HasLink=links.Any(l=>l.Item.Parent==item.Id)};
						if(rule!=null)
						{
							if(!item.CanRemove || Match(rule,feature) is not MarkEvidence m) continue;
							evidence=m;
							item=item with { Confidence=MarkConfidence.Possible };
						}
						item=item with {Rule=feature,Reason=evidence};
					}
					else if(rule!=null) continue;
					all.Add(c.Entry with {Item=item});
					ids.Add(item.Id);
					if (all.Count>MaxItems) throw new InvalidOperationException("Too many candidates for a safe preview.");
				}
				if(sample==null)
				{
					foreach(var link in links.Where(l=>l.Item.Parent!=null ? ids.Contains(l.Item.Parent) : rule==null))
						all.Add(rule==null ? link : link with { Item=link.Item with { Confidence=MarkConfidence.Possible }});
				}
			}
			catch(Exception ex) when(ex is IOException or InvalidDataException or OverflowException or FormatException or ArgumentException)
			{
				all.RemoveAll(x=>x.Item.Page==page);
				all.Add(Keep(page, MarkEvidence.Unsupported));
			}
			progress?.Report(page+1);
		}
		if (sample==null && rule==null)
		{
			var counts=all.Where(e=>e.Item.Reason==MarkEvidence.Unmarked).GroupBy(e=>e.Item.Rule!.Fingerprint)
				.ToDictionary(g=>g.Key,g=>g.Select(c=>c.Item.Page).Distinct().Count());
			for (int i=0;i<all.Count;i++)
			{
				var e=all[i];
				if(e.Item.Reason==MarkEvidence.Unmarked && counts[e.Item.Rule!.Fingerprint]>=2)
					all[i]=e with {Item=e.Item with {Reason=MarkEvidence.Repeat,Confidence=MarkConfidence.Possible}};
			}
		}
		if (all.Count>MaxItems) throw Invalid();
		return new MarkPlan(this,all);
	}

	private static Entry Keep(int page,MarkEvidence why) => new(new MarkItem($"{page}:keep:{why}",page,new(0,0,1,1),
		MarkKind.Protected,why,MarkConfidence.Keep,false,null),-1,-1,-1,[],false);

	private List<Entry> ReadAnnotations(int page, Dict dictionary, List<Candidate> items)
	{
		var links=new List<Entry>();
		if(!dictionary.TryGetValue("Annots",out var annots) || Value(dictionary,"Annots")=="null") return links;
		var entries=reader.ArrayItems(annots).ToArray();
		var dicts=entries.Select(v=>reader.Resolve(v)).Select(s=>s.StartsWith("<<",StringComparison.Ordinal)?Reader.ParseDictionary(s):new Dict()).ToArray();
		var parents=dicts.SelectMany(d=>new[]{d.GetValueOrDefault("IRT"),d.GetValueOrDefault("Parent")}).Where(v=>v!=null).ToHashSet();
		for (int i=0; i<dicts.Length;i++)
		{
			var a=dicts[i];
			string kind=Name(Value(a,"Subtype"));
			if (kind is not ("Watermark" or "Link")) continue;
			var rect=Numbers(a,"Rect",4);
			if(rect.Length!=4)continue;
			var box=Box(page,Matrix3x2.Identity,rect[0],rect[1],rect[2],rect[3]);
			if (!box.Valid) continue;
			bool locked=parents.Contains(entries[i]) || a.ContainsKey("IRT") || a.ContainsKey("Popup") || a.ContainsKey("AA") ||
				a.ContainsKey("StructParent") || (int.TryParse(Value(a,"F"),out int f) && (f & (64|128|512))!=0);
			string id=$"{page}:a:{i}";
			if(kind=="Watermark")
			{
				var mark=new MarkItem(id,page,box,MarkKind.Annotation,locked?MarkEvidence.Mixed:MarkEvidence.Standard,
					locked?MarkConfidence.Keep:MarkConfidence.Explicit,!locked,null);
				items.Add(new(new(mark,-1,-1,i,[],false),""));
				continue;
			}
			Dict action=Child(a,"A");
			if (Value(action,"S")!="/URI" || a.ContainsKey("Dest") || action.ContainsKey("Next"))continue;
			string uri=Text(Value(action,"URI"));
			if (!Uri.TryCreate(uri,UriKind.Absolute,out var url) || url.Scheme is not ("https" or "http")) continue;
			string brand=Name(Value(a,"Private"));
			var near=items.Where(c=>c.Entry.Item.CanRemove && c.Entry.Item.Kind is MarkKind.Form or MarkKind.Image or MarkKind.Vector &&
				c.Entry.Item.Bounds.Intersection(box)>=.75*Math.Max(box.Area,c.Entry.Item.Bounds.Area)).ToArray();
			if (near.Length==0) continue;
			var matches=near.Where(c=>brand.Length>=2 && c.Source.StartsWith(brand,StringComparison.OrdinalIgnoreCase) && WaterName(c.Source)).ToArray();
			bool certain=!locked && matches.Length==1;
			var item=new MarkItem(id,page,box,MarkKind.Link,certain?MarkEvidence.Associated:MarkEvidence.AmbiguousLink,
				certain?matches[0].Entry.Item.Confidence:MarkConfidence.Keep,certain,null,certain?matches[0].Entry.Item.Id:null,url.Host);
			links.Add(new(item,-1,-1,i,[],false));
		}
		return links;
	}
}
