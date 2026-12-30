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

	private static bool Extra(MarkRule rule)=>rule.Shape.StartsWith("text:",StringComparison.Ordinal);

	private static void GroupLabels(List<Entry> all,bool repeatedOnly,CancellationToken token)
	{
		var groups=new Dictionary<string,List<(MarkRule Rule,string Key)>>();
		var pagesByGroup=new HashSet<(string,int)>();
		var counts=new Dictionary<string,int>();
		for(int i=0;i<all.Count;i++)
		{
			var entry=all[i];
			if(entry.Item.Kind!=MarkKind.MarginText || entry.Item.Rule?.IsTile==true)continue;
			token.ThrowIfCancellationRequested();
			var rule=entry.Item.Rule!;
			string key=rule.Fingerprint;
			if(Extra(rule))
			{
				// Compare to an immutable anchor, not the preceding page (no cumulative drift).
				int colon=rule.Shape.IndexOf(':',5);
				string family=colon>5?rule.Shape[..colon]:rule.Shape;
				if(!groups.TryGetValue(family,out var anchors))groups[family]=anchors=[];
				int index=anchors.FindIndex(a=>a.Key==key || SimilarText(a.Rule,rule));
				if(index>=0)key=anchors[index].Key;
				else if(anchors.Count<32)anchors.Add((rule,key));
			}
			string group="text/"+key;
			if(pagesByGroup.Add((group,entry.Item.Page)))counts[group]=counts.GetValueOrDefault(group)+1;
			all[i]=entry with {Item=entry.Item with {TextGroup=group}};
		}
		// Repetition on a single sheet does not establish cross-page evidence.
		if(repeatedOnly)all.RemoveAll(e=>e.Item.TextGroup is {} group && counts[group]<2 && !Extra(e.Item.Rule!));
	}

	public bool CanOnlyHere(MarkPlan sample,string id) =>
		sample.Owner==this && sample.SampleOnly && sample.SelectionBox is {} box &&
		sample.Index.TryGetValue(id,out var entry) && entry.Item.CanRemove && entry.Item.Rule!=null &&
		entry.Item.Kind is MarkKind.MarginText or MarkKind.Image or MarkKind.Form or MarkKind.Vector &&
		MarginSample(box,entry.Item.Bounds,true) && entry.Start>=0 && entry.End>entry.Start;

	public MarkPlan OnlyHere(MarkPlan sample,string id)
	{
		if(!CanOnlyHere(sample,id))throw Invalid();
		var entry=sample.Index[id];
		// Keep only the actual selected operator span and its own same-page link.
		var single=new List<Entry>{entry with {Item=entry.Item with {Confidence=MarkConfidence.Possible}}};
		foreach(var link in sample.SampleLinks.Where(l=>l.Item.Parent==id && l.Item.Page==entry.Item.Page && l.Item.CanRemove))
			single.Add(link with {Item=link.Item with {Reason=MarkEvidence.ReviewLink,Confidence=MarkConfidence.Possible}});
		return new MarkPlan(this,single);
	}

	// Re-read verified output once. No rescanning on page changes, no second save or page bitmap cache.
	public MarkPlan Recheck(byte[] output,MarkPlan previous,IEnumerable<string> ids,CancellationToken token=default,ISet<string>? kept=null)
	{
		if(previous.Owner!=this || previous.SampleOnly || previous.ReadOnlyResult)throw Invalid();
		token.ThrowIfCancellationRequested();
		var selected=previous.Select(ids);
		if(previous.VerifiedOutput is not {} proof || !selected.SequenceEqual(proof.Ids) || HashBytes(output)!=proof.Hash)
			throw Invalid();
		var removed=selected.ToHashSet();
		var result=new WatermarkReview(output,proof.Hash,geometry,token);
		return result.ScanCore(token,null,null,null,null,previous,removed:removed,kept:kept);
	}

	private static MarkEvidence? Match(MarkRule rule, MarkRule r)
	{
		if (rule.Kind!=r.Kind) return null;
		if(rule.IsTile || r.IsTile)return rule.TileKey==r.TileKey ? MarkEvidence.Exact : null;
		if (r.Fingerprint.Length!=0 && r.Fingerprint==rule.Fingerprint) return MarkEvidence.Exact;
		if (r.Kind==MarkKind.MarginText)
			return Extra(rule) && Extra(r) && SimilarText(rule,r) ? MarkEvidence.Similar : null;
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
		int? samplePage = null, MarkBox? sample = null, MarkRule? rule = null,int? matchPage=null) =>
		ScanCore(token,progress,samplePage,sample,rule,null,matchPage);

	private MarkPlan ScanCore(CancellationToken token,IProgress<int>? progress,int? samplePage,
		MarkBox? sample,MarkRule? rule,MarkPlan? previous,int? matchPage=null,
		HashSet<string>? removed=null,ISet<string>? kept=null)
	{
		if(matchPage is int n && (rule==null || (uint)n>=(uint)PageCount))throw Invalid();
		if(samplePage.HasValue!=sample.HasValue || sample!=null && rule!=null)throw Invalid();
		var sampleLinks=new List<Entry>();
		bool checking=previous!=null;
		var prior=previous?.Items.ToLookup(i=>i.Page);
		var priorLinks=previous?.Index.Values.Where(e=>e.Hotspot!=null).Select(e=>e.Hotspot!).ToHashSet();
		var fingerprints=previous?.Items.Where(i=>i.CanRemove && i.Rule!=null).Select(i=>i.Rule!.Fingerprint).ToHashSet();
		bool vectors=previous?.Items.Any(i=>i.CanRemove && i.Kind==MarkKind.Vector)==true;
		if (samplePage.HasValue && ((uint)samplePage.Value>=(uint)PageCount || sample is not { Valid:true })) throw Invalid();
		var all=new List<Entry>();
		var cache=new Dictionary<int,Feature>();
		using var scans=new ScanTextReader(bytes);
		using var visuals=sample!=null || rule is {Kind:MarkKind.Image,IsTile:false} ? new ImageSamples(bytes) : null;
		int? singlePage=samplePage??matchPage;
		for(int page = singlePage??0; page < (singlePage+1??PageCount); page++)
		{
			token.ThrowIfCancellationRequested();
			try
			{
				Dict dictionary=reader.Dictionary(pages[page]);
				var list=Analyze(page,dictionary,cache,sample,rule,visuals,scans,token,vectors);
				ClassifyTiles(list,page,sample!=null || rule?.IsTile==true,token);
				var links=ReadAnnotations(page,dictionary,list,prior?[page],priorLinks);
				var ids=new HashSet<string>(StringComparer.Ordinal);
				var linked=links.Select(l=>l.Item.Parent).ToHashSet();
				foreach(var c in list)
				{
					token.ThrowIfCancellationRequested();
					var item=c.Entry.Item;
					if (item.Reason!=MarkEvidence.Limit && sample is MarkBox region && (region.Intersection(item.Bounds)<=0 || item.Bounds.Area>region.Area*16)) continue;
					if(sample is MarkBox box && (item.Kind==MarkKind.MarginText || item.Rule?.IsTile==true) &&
						!MarginSample(box,item.Bounds,item.Rule?.IsTile==true || Extra(item.Rule!)))continue;
					var evidence=item.Reason;
					if(item.Rule!=null)
					{
						var feature=item.Rule with {HasLink=linked.Contains(item.Id)};
						if(rule!=null)
						{
							if(!item.CanRemove || Match(rule,feature) is not MarkEvidence m) continue;
							evidence=m;
							item=item with { Confidence=MarkConfidence.Possible };
						}
						item=item with {Rule=feature,Reason=evidence};
					}
					else if(rule!=null && item.Reason!=MarkEvidence.Limit) continue;
					if(checking && !item.CanRemove && item.Reason is MarkEvidence.Unmarked or MarkEvidence.Frame or MarkEvidence.Content &&
						(item.Rule==null || !fingerprints!.Contains(item.Rule.Fingerprint)))continue;
					all.Add(c.Entry with {Item=item});
					ids.Add(item.Id);
					if (all.Count>MaxItems) throw new InvalidOperationException("Too many candidates for a safe preview.");
				}
				if(sample!=null)
					sampleLinks.AddRange(links.Where(l=>l.Item.Parent!=null && ids.Contains(l.Item.Parent)));
				else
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
		if(sample==null)
		{
			GroupLabels(all,rule==null && !checking,token);
			ConfirmMarginLinks(all);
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
		if (all.Count>MaxItems) throw new InvalidOperationException("Too many candidates for a safe preview.");
		if(checking)return ReportResult(previous!,removed!,kept,all,fingerprints!,token);
		return new MarkPlan(this,all){SampleOnly=sample!=null,SampleLinks=sampleLinks,SelectionBox=sample,ReadOnlyResult=checking};
	}

	internal static bool MarginSample(MarkBox box,MarkBox text,bool large=false)
	{
		double cx=text.X+text.Width/2,cy=text.Y+text.Height/2;
		return box.Valid && text.Valid && box.X>=0 && box.Y>=0 && box.Right<=1 && box.Bottom<=1 &&
			box.Area<=Math.Min(large ? .50 : .05,8*text.Area) && box.Intersection(text)>=.75*text.Area &&
			box.X<=cx && cx<=box.Right && box.Y<=cy && cy<=box.Bottom;
	}

	private static Entry Keep(int page,MarkEvidence why) => new(new MarkItem($"{page}:keep:{why}",page,new(0,0,1,1),
		MarkKind.Protected,why,MarkConfidence.Keep,false,null),-1,-1,-1,[],false);

	// A wider invisible hotspot needs independent evidence on multiple pages.
	// Do not grant a link rectangle a pixel-difference allowance.
	internal static bool MarginHotspot(MarkBox text,MarkBox link)
	{
		if(!text.Valid || !link.Valid || link.Area>.04 || link.Area>5*text.Area ||
			text.Intersection(link)<.80*text.Area)return false;
		bool vertical=text.Height>text.Width;
		double length=vertical?text.Height:text.Width, span=vertical?link.Height:link.Width;
		double width=vertical?text.Width:text.Height, thickness=vertical?link.Width:link.Height;
		return length>=3*width && span>=.85*length && span<=2.2*length && thickness<=2.5*width &&
			Math.Abs(vertical?link.Y-text.Y:link.X-text.X)<=.12*length &&
			Math.Abs(vertical?link.X-text.X:link.Y-text.Y)<=.5*width;
	}

	private bool InvisibleBorder(Dict a)
	{
		bool border=Value(a,"Border") is not ("" or "null");
		if(!border && !a.ContainsKey("BS"))return false;
		if(border)
		{
			var b=reader.ArrayItems(a["Border"]).Take(4).ToArray();
			if(b.Length!=3 || b.Any(v=>Number(reader.Resolve(v))!=0))return false;
		}
		if(!a.ContainsKey("BS"))return true;
		var bs=Child(a,"BS");
		return bs.Keys.All(k=>k is "W" or "Type" or "S") && Value(bs,"Type") is "" or "/Border" &&
			Value(bs,"S") is "" or "/S" && bs.ContainsKey("W") && Number(Value(bs,"W"))==0;
	}

	private static string LinkKey(string uri,MarkBox box) =>
		Digest(FormattableString.Invariant($"{uri}:{box.X:F4}:{box.Y:F4}:{box.Width:F4}:{box.Height:F4}"));

	private Entry? MarginLink(int page,Dict a,Dict action,string uri,Uri url,MarkBox box,Entry parent,string id,int index)
	{
		if(a.Keys.Any(k=>k is not ("Type" or "Subtype" or "Rect" or "Border" or "BS" or "NM" or "H" or "A" or "F")) ||
			Value(a,"Type") is not ("" or "/Annot") || Value(a,"F") is not ("" or "0" or "4") ||
			Value(a,"H") is not ("" or "/N" or "/I" or "/O" or "/P") ||
			action.Keys.Any(k=>k is not ("Type" or "S" or "URI")) || Value(action,"Type") is not ("" or "/Action") ||
			uri.Length>2048 || uri.Any(c=>c<=' ' || c>=127 || c=='\\') || url.HostNameType!=UriHostNameType.Dns ||
			!url.IsDefaultPort || url.UserInfo!="" || !InvisibleBorder(a))return null;
		var text=parent.Item.Bounds;
		bool aligned=MarginHotspot(text,box);
		if(!aligned && !(box.Area<=Math.Min(.04,3*text.Area) && text.Intersection(box)>=.80*text.Area &&
			(box.Width>box.Height)==(text.Width>text.Height)))return null;
		var rect=Numbers(a,"Rect",4);
		var paper=geometry[page].Box;
		if(rect[0]<paper.Left || rect[1]<paper.Bottom || rect[2]>paper.Right || rect[3]>paper.Top ||
			rect[0]>=rect[2] || rect[1]>=rect[3])return null;
		string root=url.Scheme+"://"+url.Host;
		var authority=uri.Split(['/', '?','#']).ElementAtOrDefault(2);
		if(authority==null || !(authority.Equals(url.Host,StringComparison.OrdinalIgnoreCase) ||
			authority.Equals(url.Host+":"+url.Port,StringComparison.OrdinalIgnoreCase)))return null;
		string? domain=ScanTextReader.SingleDomain(parent.Item.Detail!);
		static string Host(string s)=>s.StartsWith("www.",StringComparison.OrdinalIgnoreCase)?s[4..]:s;
		if(domain==null || !Host(domain).Equals(Host(url.Host),StringComparison.OrdinalIgnoreCase))return null;
		bool basic=aligned && (uri.Equals(root,StringComparison.OrdinalIgnoreCase) || uri.Equals(root+"/",StringComparison.OrdinalIgnoreCase));
		var item=new MarkItem(id,page,box,MarkKind.Link,basic?MarkEvidence.MarginLink:MarkEvidence.ReviewLink,
			MarkConfidence.Possible,true,null,parent.Item.Id,basic?url.Host:uri);
		var key=LinkKey(uri,box);
		return new Entry(item,-1,-1,index,[],false){Hotspot=key};
	}

	private static void ConfirmMarginLinks(List<Entry> all)
	{
		var parents=all.Where(e=>e.Item.Kind==MarkKind.MarginText).ToDictionary(e=>e.Item.Id);
		var valid=all.Where(e=>e.Hotspot!=null && parents.ContainsKey(e.Item.Parent!))
			.GroupBy(e=>(e.Hotspot,parents[e.Item.Parent!].Item.Rule!.Fingerprint)).Where(g=>g.Select(e=>e.Item.Page).Distinct().Skip(1).Any())
			.SelectMany(g=>g).Select(e=>e.Item.Parent!).ToHashSet();
		all.RemoveAll(e=>e.Hotspot!=null && !parents.ContainsKey(e.Item.Parent!));
		for(int i=0;i<all.Count;i++)
		{
			var e=all[i];
			if(e.Hotspot!=null && !valid.Contains(e.Item.Parent!))
				all[i]=e with {Item=e.Item with {Reason=MarkEvidence.ReviewLink}};
			if(e.Item.Kind==MarkKind.MarginText)
				all[i]=e with {Item=e.Item with {Rule=e.Item.Rule! with {HasLink=valid.Contains(e.Item.Id)}}};
		}
	}

	internal static bool IsolatedHotspot(MarkBox text,MarkBox link,IReadOnlyList<MarkBox> boxes)
	{
		int touched=0;
		foreach(var box in boxes)
		{
			if(!box.Valid)return false;
			if((box.Intersection(text)>0 || box.Intersection(link)>0) && ++touched>1)return false;
		}
		return touched==1;
	}

	private List<Entry> ReadAnnotations(int page, Dict dictionary, List<Candidate> items,IEnumerable<MarkItem>? prior,HashSet<string>? priorLinks)
	{
		var links=new List<Entry>();
		if(!dictionary.TryGetValue("Annots",out var annots) || Value(dictionary,"Annots")=="null") return links;
		var entries=reader.ArrayItems(annots).ToArray();
		var dicts=entries.Select(v=>reader.Resolve(v)).Select(s=>s.StartsWith("<<",StringComparison.Ordinal)?Reader.ParseDictionary(s):new Dict()).ToArray();
		var parents=dicts.SelectMany(d=>new[]{d.GetValueOrDefault("IRT"),d.GetValueOrDefault("Parent")}).Where(v=>v!=null).ToHashSet();
		var retained=prior?.Where(i=>i.Kind is MarkKind.Link or MarkKind.MarginText || i.Rule?.HasLink==true).Select(i=>i.Bounds).ToArray();
		var margins=items.Where(c=>c.Entry.Item.Kind==MarkKind.MarginText).ToArray();
		var hotspots=new List<MarkBox>();
		bool known=true;
		if(dicts.Any(a=>Name(Value(a,"Subtype"))=="Link"))
		{
			// Count conflicts before removing destinations, locked or unsafe actions.
			foreach(var other in dicts)
			{
				if(Name(Value(other,"Subtype"))!="Link")continue;
				var r=Numbers(other,"Rect",4);
				if(r.Length!=4 || r[2]<=r[0] || r[3]<=r[1] || other.ContainsKey("QuadPoints"))
				{ known=false; break; }
				hotspots.Add(Box(page,Matrix3x2.Identity,r[0],r[1],r[2],r[3]));
			}
		}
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
			if(retained!=null && (retained.Any(b=>b.Intersection(box)>0) || priorLinks!.Contains(LinkKey(uri,box))))
			{
				links.Add(new(new MarkItem(id,page,box,MarkKind.Link,MarkEvidence.RetainedLink,MarkConfidence.Keep,
					false,null,null,url.Host),-1,-1,i,[],false));
			}
			var touching=margins.Where(m=>m.Entry.Item.Bounds.Intersection(box)>0).Take(2).ToArray();
			if(touching.Length!=0)
			{
				var margin=touching[0];
				if(touching.Length==1 && known && !locked && margin.Entry.Item.CanRemove && MarginHotspot(margin.Entry.Item.Bounds,box) &&
					IsolatedHotspot(margin.Entry.Item.Bounds,box,hotspots) && MarginLink(page,a,action,uri,url,box,margin.Entry,id,i) is { } hit)
					links.Add(hit);
				continue;
			}
			string brand=Name(Value(a,"Private"));
			var near=items.Where(c=>c.Entry.Item.CanRemove && c.Entry.Item.Kind is MarkKind.Form or MarkKind.Image or MarkKind.Vector &&
				c.Entry.Item.Bounds.Intersection(box)>=.75*Math.Max(box.Area,c.Entry.Item.Bounds.Area)).ToArray();
			if (near.Length==0) continue;
			var matches=near.Where(c=>brand.Length>=2 && c.Source.StartsWith(brand,StringComparison.OrdinalIgnoreCase) && WaterName(c.Source)).ToArray();
			bool certain=known && !locked && matches.Length==1 && near.Length==1 && IsolatedHotspot(matches[0].Entry.Item.Bounds,box,hotspots) && !a.ContainsKey("AP") && !a.ContainsKey("OC") &&
				url.UserInfo.Length==0 && action.Keys.All(k=>k is "Type" or "S" or "URI");
			var item=new MarkItem(id,page,box,MarkKind.Link,certain?MarkEvidence.Associated:MarkEvidence.AmbiguousLink,
				certain?matches[0].Entry.Item.Confidence:MarkConfidence.Keep,certain,null,certain?matches[0].Entry.Item.Id:null,url.Host);
			links.Add(new(item,-1,-1,i,[],false));
		}
		var ambiguous=links.Where(l=>l.Item.Parent!=null).GroupBy(l=>l.Item.Parent)
			.Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
		links.RemoveAll(l=>ambiguous.Contains(l.Item.Parent));
		return links.GroupBy(e=>e.Item.Id).Select(g=>g.Last()).ToList();
	}
}
