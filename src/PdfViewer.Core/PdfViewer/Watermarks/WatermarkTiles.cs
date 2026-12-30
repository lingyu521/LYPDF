// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Entry = PdfViewer.MarkPlan.Entry;

namespace PdfViewer;

public sealed partial class WatermarkReview
{
	private const int TileLimit=1024;

	// Never infer a watermark from its placement alone. Unmarked uses of a
	// resource are a separate population even when their pixels are identical.
	private static void ClassifyTiles(List<Candidate> list,int page,bool inspect,CancellationToken token)
	{
		// Cap the page BEFORE splitting by fingerprint: rounding variations
		// must not let several partial grids bypass the safety limit.
		static bool EligibleKind(MarkItem i)=>i.Rule!=null && i.Reason is MarkEvidence.Artifact or
			MarkEvidence.LayeredText or MarkEvidence.Own or MarkEvidence.Resource or MarkEvidence.MarginText;
		if(list.Count(x=>EligibleKind(x.Entry.Item))>TileLimit)
		{
			list.RemoveAll(x=>EligibleKind(x.Entry.Item) || x.Entry.Item.Reason==MarkEvidence.Limit);
			list.Add(new(Keep(page,MarkEvidence.Limit),""));
		}
		bool textLimit=list.Any(x=>x.Entry.Item.Reason==MarkEvidence.Limit);
		var sets=list.Select((c,i)=>(c.Entry.Item,i)).Where(p=>p.Item.Rule!=null &&
			p.Item.Kind is MarkKind.Image or MarkKind.Vector or MarkKind.Form or MarkKind.MarginText)
			.GroupBy(p=>(p.Item.Kind, p.Item.Reason,
				Key:p.Item.Kind==MarkKind.MarginText?TextTileKey(p.Item.Rule):p.Item.Rule!.Fingerprint))
			.Where(g=>!string.IsNullOrEmpty(g.Key.Key) && g.Count()>=4).ToArray();
		foreach(var group in sets)
		{
			token.ThrowIfCancellationRequested();
			bool marked=group.Key.Reason is MarkEvidence.Artifact or MarkEvidence.LayeredText or MarkEvidence.Own
				or MarkEvidence.Resource or MarkEvidence.MarginText;
			if(!marked && group.Key.Reason!=MarkEvidence.Unmarked)continue;
			var first=group.First().Item.Rule!;
			bool limit=group.Count()>TileLimit;
			bool grid=!limit && Regular(group.Select(x=>x.Item.Bounds).ToArray());
			if(!grid && group.Count()<8 && !marked)continue;
			bool eligible=grid && marked && !(textLimit && group.Key.Kind==MarkKind.MarginText) && group.All(p=>p.Item.CanRemove &&
				p.Item.Rule!.Rotation==first.Rotation && Math.Abs(p.Item.Rule.Opacity-first.Opacity)<.001);
			string key=Digest(FormattableString.Invariant($"{group.Key.Kind}/{group.Key.Reason}/{group.Key.Key}/{first.Rotation}/{first.Opacity:F3}/{first.Bounds.Width:F3}/{first.Bounds.Height:F3}"));
			foreach(var (item,index) in group)
			{
				var c=list[index];
				var next=item with {CanRemove=inspect && eligible,
					Confidence=inspect && eligible?MarkConfidence.Possible:MarkConfidence.Keep,
					Reason=limit?MarkEvidence.Limit:MarkEvidence.Tiled,
					Rule=item.Rule! with {TileKey=eligible?key:null}};
				list[index]=c with {Entry=c.Entry with {Item=next}};
			}
		}
		if(list.Any(x=>x.Entry.Item.Reason==MarkEvidence.Limit))
		{
			list.RemoveAll(x=>x.Entry.Item.Reason==MarkEvidence.Limit);
			list.Add(new(Keep(page,MarkEvidence.Limit),""));
		}
	}

	private static bool Regular(MarkBox[] boxes)
	{
		var first=boxes[0];
		if(boxes.Any(b=>!b.Valid || b.X<0 || b.Y<0 || b.Right>1 || b.Bottom>1 ||
			Math.Abs(b.Width-first.Width)>.01*first.Width || Math.Abs(b.Height-first.Height)>.01*first.Height))return false;
		// Complete rectangular lattice with one isolated call per site.
		var xs=Axis(boxes.Select(b=>b.X),first.Width);
		var ys=Axis(boxes.Select(b=>b.Y),first.Height);
		if(xs.Count<2 || ys.Count<2 || xs.Count*ys.Count!=boxes.Length)return false;
		var cells=new HashSet<(int,int)>();
		return boxes.All(b=>cells.Add((xs.FindIndex(x=>Math.Abs(b.X-x)<=first.Width*.01),
			ys.FindIndex(y=>Math.Abs(b.Y-y)<=first.Height*.01))));

		static List<double> Axis(IEnumerable<double> values,double size)
		{
			List<double> coords=[];
			foreach(var v in values.Order())
				if(coords.Count==0 || v-coords[^1]>size*.01)coords.Add(v);
			if(coords.Count<2)return [];
			double step=coords[1]-coords[0];
			return step>=size && coords.Select((x,i)=>Math.Abs(x-coords[0]-step*i)).All(d=>d<=.02*step)?coords:[];
		}
	}

	// Keep only entries from the new output for the next operation. The report
	// must not retain an earlier document, stream offsets or unverified IDs.
	private MarkPlan ReportResult(MarkPlan previous,HashSet<string> removed,ISet<string>? kept,
		List<Entry> fresh,HashSet<string> fingerprints,CancellationToken token)
	{
		static object Identity(MarkItem i)=>(i.Page,i.Kind,i.Bounds,i.Rule?.Fingerprint,i.Detail);
		var excluded=previous.Items.Where(i=>kept?.Contains(i.Id)==true && !removed.Contains(i.Id))
			.GroupBy(Identity).Where(g=>g.Count()==1).Select(g=>g.Key).ToHashSet();
		var report=new List<Entry>();
		foreach(var e in fresh)
		{
			token.ThrowIfCancellationRequested();
			var i=e.Item;
			var disposition=i.Kind==MarkKind.Link ? MarkDisposition.RetainedLink :
				i.Reason==MarkEvidence.Scan ? MarkDisposition.Scan :
				excluded.Contains(Identity(i)) ? MarkDisposition.Kept :
				i.Reason is MarkEvidence.Limit or MarkEvidence.Unsupported or MarkEvidence.Mixed or MarkEvidence.Nested ||
				i.Reason==MarkEvidence.Tiled && i.Rule?.IsTile!=true ? MarkDisposition.Unverified :
				MarkDisposition.Suspected;
			if(disposition==MarkDisposition.Suspected && !i.CanRemove && i.Reason!=MarkEvidence.Repeat &&
				i.Rule?.IsTile!=true && (i.Rule==null || !fingerprints.Contains(i.Rule.Fingerprint)))continue;
			report.Add(e with {Item=i with {Disposition=disposition,CanRemove=false,Confidence=MarkConfidence.Keep}});
		}
		foreach(var i in previous.Items.Where(i=>removed.Contains(i.Id)))
		{
			var item=new MarkItem("deleted:"+i.Id,i.Page,i.Bounds,MarkKind.Removed,i.Reason,MarkConfidence.Keep,false,null,
				Detail:i.Kind.ToString()){Disposition=MarkDisposition.Removed};
			report.Add(new(item,-1,-1,-1,[],false));
		}
		return new MarkPlan(this,report){ReadOnlyResult=true,Fresh=new MarkPlan(this,fresh)};
	}
}
