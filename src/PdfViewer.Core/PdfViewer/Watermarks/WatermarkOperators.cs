// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading;
using Reader = PdfViewer.PdfPageInheritance.SnapshotReader;
using Dict = System.Collections.Generic.Dictionary<string, string>;
using Entry = PdfViewer.MarkPlan.Entry;

namespace PdfViewer;

public sealed partial class WatermarkReview
{
	private List<Candidate> Analyze(int page, Dict dictionary, Dictionary<int,Feature> cache,
		MarkBox? sample, MarkRule? rule, ImageSamples? visuals, ScanTextReader scans, CancellationToken token,bool recheckVectors)
	{
		var result=new List<Candidate>();
		string text=Contents(dictionary);
		var resources=Resources(dictionary);
		var objects=Child(resources,"XObject");
		var states=Child(resources,"ExtGState");
		var properties=Child(resources,"Properties");
		var overlay=ScanOverlay(page,text,resources,token);
		var stack=new Stack<PathGroup>();
		var tags=new Stack<Tag>();
		var lex=new Operators(text);
		Matrix3x2 matrix=Matrix3x2.Identity;
		double alpha=1;
		int step=0, pathStart=-1;
		bool clip=false, textMode=false, broken=false;
		string style="";
		bool vectors=recheckVectors || sample!=null || rule?.Kind==MarkKind.Vector;
		float l=0,t=0,r=0,b=0;
		var coords=new List<float>();
		var operators=new StringBuilder();
		while(lex.Next())
		{
			if ((++step&2047)==0)token.ThrowIfCancellationRequested();
			if (stack.Count>128 || tags.Count>128 || step>8_000_000 || result.Count>MaxItems)throw Invalid();
			string op=lex.Op;
			if(tags.TryPeek(out var current) && current.Source!="" && current.Depth==stack.Count && op!="EMC")
			{
				if (op=="q" && !current.Wrapped)current.Wrapped=true;
				else if (op is not ("Do" or "m" or "l" or "c" or "v" or "y" or "h" or "re" or "S" or "s" or "f" or "f*" or "F" or "B" or "B*" or "b" or "b*"))current.Mixed=true;
			}
			switch(op)
			{
				case "q":
					if (pathStart>=0) broken=true;
					stack.Push(new(matrix,alpha,lex.Start,result.Count,tags.Count,style));
					break;
				case "Q":
					if(!stack.TryPop(out var g))throw Invalid();
					if (pathStart>=0) broken=true;
					if (tags.TryPeek(out var a) && a.Depth==stack.Count && a.Wrapped)a.Closed=true;
					if(vectors && !g.Other && g.TagDepth==tags.Count && result.Count>g.First+1 && result.Count-g.First<=128 &&
						!tags.Any(x=>x.Source!="" || x.Header || x.Layer))
						AddCombination(g.First,g.Start,lex.End);
					matrix=g.Matrix; alpha=g.Alpha; style=g.Style;
					break;
				case "cm":
					if(lex.Count!=6)throw Invalid();
					matrix=new Matrix3x2(lex.N(0),lex.N(1),lex.N(2),lex.N(3),lex.N(4),lex.N(5))*matrix;
					if(pathStart>=0)broken=true;
					break;
				case "g": case "rg": case "k": case "sc": case "scn": case "G": case "RG": case "K": case "SC": case "SCN":
					style=text[lex.Start..lex.End];
					if(pathStart>=0)broken=true;
					break;
				case "gs":
					var state=Child(states,Name(lex.Arg(0)));
					if(state.TryGetValue("ca",out var ca))alpha=Number(reader.Resolve(ca));
					if(pathStart>=0)broken=true;
					break;
				case "BMC": case "BDC":
					Other();
					if(pathStart>=0)broken=true;
					string name=Name(lex.Arg(0));
					string value=lex.Arg(1);
					var args=value.StartsWith("<<",StringComparison.Ordinal)?Reader.ParseDictionary(value):Child(properties,Name(value));
					string typ=Name(Value(args,"Type"));
					string sub=Name(Value(args,"Subtype"));
					bool own=name==PageDecorationTags.Watermark;
					bool header=name==PageDecorationTags.HeaderFooter || ProtectedName(sub) || ProtectedName(name) || args.ContainsKey("MCID");
					bool layer=name=="OC";
					bool named=name=="Watermark" || own;
					bool artifact=name=="Artifact" && (sub=="Watermark" || (WaterName(sub) && typ=="Pagination") || typ=="Watermark");
					string source=named?name:artifact?(WaterName(sub)?sub:typ):"";
					if(overlay?.TagStart==lex.Start)source="JTWM";
					if(tags.TryPeek(out var outer) && outer.Source!="")outer.Mixed=true;
					tags.Push(new(lex.Start,stack.Count,result.Count,source,own,header,layer)
					{
						Mixed=pathStart>=0 || textMode,
						StandardWatermark=op=="BDC" && lex.Count==2 && name=="Artifact" && sub=="Watermark" &&
							(!args.ContainsKey("Type") || typ=="Pagination")
					});
					break;
				case "EMC":
					if (!tags.TryPop(out var mark))throw Invalid();
					if(mark.Source!="") CloseMark(mark);
					break;
				case "Do":
					if(pathStart>=0 || textMode || lex.Count!=1)throw Invalid();
					AddObject(Name(lex.Arg(0)));
					Other();
					break;
				case "BT": textMode=true;Other();break;
				case "ET": textMode=false;break;
				case "Tj": case "TJ": case "'": case "\"": case "sh":
					Other();
					if(tags.TryPeek(out var m) && m.Source!="")m.Mixed=true;
					break;
				case "W": case "W*":clip=true; Other();break;
				case "m": case "l": case "c": case "v": case "y": case "h": case "re":
					if(op=="m" && coords.Count==2 && operators.ToString()=="m")
					{
						// A move followed by another move paints nothing (PDFium starts paths at 0,0).
						coords.Clear(); operators.Clear(); l=t=float.PositiveInfinity;r=b=float.NegativeInfinity;
					}
					if(pathStart<0) {pathStart=lex.Start;l=t=float.PositiveInfinity;r=b=float.NegativeInfinity;}
					if (vectors || (tags.TryPeek(out var tag) && tag.Source!=""))
					{
						operators.Append(op);
						if(coords.Count>200_000)throw Invalid();
						if(op=="re")
						{
							AddPoint(lex.N(0),lex.N(1));AddPoint(lex.N(0)+lex.N(2),lex.N(1)+lex.N(3));
						}
						else for (int j=0;j<lex.Count;j+=2) AddPoint(lex.N(j),lex.N(j+1));
					}
					break;
				case "S":case "s":case "f":case "f*":case "F":case "B":case "B*":case "b":case "b*":case "n":
					if(op!="n" && pathStart>=0 && !clip && !broken && coords.Count!=0)
						AddVector(op);
					else
					{
						Other();
						if(op!="n" && tags.TryPeek(out var tagPath))tagPath.Mixed=true;
					}
					pathStart=-1;coords.Clear();operators.Clear();broken=false;clip=false;
					break;
				case "w": case "J": case "j": case "M": case "d": case "ri": case "i": case "cs": case "CS":
					if(pathStart>=0)broken=true;
					break;
				default:
					Other();
					if(tags.TryPeek(out var unknown) && unknown.Source!="")unknown.Mixed=true;
					if(pathStart>=0)broken=true;
					break;
			}
		}
		// Only the verified end-of-stream overlay can own an unmatched final save.
		if(tags.Count!=0 || textMode || clip || stack.Count!=(overlay?.OpenState==true?1:0) ||
			stack.Count==1 && stack.Peek().Start!=overlay?.StyleStart)throw Invalid();
		if(rule==null || rule.Kind==MarkKind.MarginText)
		{
			if(MarginLabel(page,text,resources,scans) is {} label)result.Add(label);
			else
			{
				var labels=ExtraTexts(page,text,resources,scans,sample!=null,token,out string? issue);
				if(labels.Count!=0)
				{
					// Replace only the empty tag placeholders for positively identified text.
					var spans=labels.Select(x=>x.Entry.Start).ToHashSet();
					result.RemoveAll(x=>x.Entry.Item.Reason==MarkEvidence.Mixed &&
						int.TryParse(x.Entry.Item.Id.Split(':').Last(),out int pos) && spans.Contains(pos));
					result.AddRange(labels);
				}
				if(issue!=null)result.Add(new(Keep(page,issue switch
				{
					"limit"=>MarkEvidence.Limit,"mixed"=>MarkEvidence.Mixed,_=>MarkEvidence.Unsupported
				}),""));
			}
		}
		if(overlay?.Url is { } url && (rule==null || rule.Kind==MarkKind.HiddenUrl))
		{
			var covered=CoveredAddress(page,objects,overlay,url,scans);
			if(covered!=null)result.Add(covered);
		}
		return result;

		void Other()
		{
			foreach(var frame in stack)frame.Other=true;
		}
		void AddPoint(float x,float y)
		{
			l=Math.Min(l,x);r=Math.Max(r,x);t=Math.Min(t,y);b=Math.Max(b,y); coords.Add(x);coords.Add(y);
		}
		void Add(int start, int end, MarkBox box, MarkKind kind, Feature feature, string source, MarkEvidence? protect,
			string[] names,bool transparent, double? ratio=null)
		{
			if(!box.Valid)return;
			if(result.Count>=MaxItems)throw Invalid();
			Tag? current=tags.FirstOrDefault(x=>x.Source!="");
			if(tags.Any(x=>x.Header))protect=MarkEvidence.Header;
			if(tags.Any(x=>x.Layer))protect=MarkEvidence.Layer;
			if(box.Area>.83 && current==null) protect=kind==MarkKind.Image ? MarkEvidence.Scan:MarkEvidence.Frame;
			if(current!=null)source=current.Source;
			bool clear=source.Length!=0;
			var reason=protect??(current?.Own==true?MarkEvidence.Own:current!=null?MarkEvidence.Artifact:
				clear?MarkEvidence.Resource:MarkEvidence.Unmarked);
			bool can=protect==null && (clear || sample!=null || rule!=null);
			var trust=protect!=null ? MarkConfidence.Keep : clear ? MarkConfidence.Explicit :
				sample!=null || rule!=null || alpha<.95 ? MarkConfidence.Possible : MarkConfidence.Keep;
			var paper=geometry[page];
			double pa=paper.Box.Width/paper.Box.Height;
			double aspect=ratio??box.Width/box.Height*((paper.Rotation&1)==0?pa:1/pa);
			int angle=(int)Math.Round(Math.Atan2(matrix.M12,matrix.M11)*180/Math.PI);
			var f=new MarkRule(kind,feature.Fingerprint,feature.Shape,box,aspect,alpha,angle,
				(double)start/Math.Max(1,text.Length),false,feature.Visual,feature.HasVisual);
			var item=new MarkItem($"{page}:c:{start}:{end}",page,box,kind,reason,trust,can,f,null,source);
			result.Add(new(new(item,start,end,-1,names,transparent),source));
		}
		void AddObject(string name)
		{
			if (!objects.TryGetValue(name,out string? raw)) throw Invalid();
			var rf=reader.Reference(raw);
			var d=reader.Dictionary(rf);
			string subtype=Value(d,"Subtype");
			if(subtype is not ("/Image" or "/Form"))throw Invalid();
			bool image=subtype=="/Image";
			float[] bounds=image?[0,0,1,1]:Numbers(d,"BBox",4);
			if(bounds.Length!=4)throw Invalid();
			float[] tr=Numbers(d,"Matrix",6);
			var transform=tr.Length==0?matrix:new Matrix3x2(tr[0],tr[1],tr[2],tr[3],tr[4],tr[5])*matrix;
			var box=Box(page,transform,bounds[0],bounds[1],bounds[2],bounds[3]);
			if(!box.Valid)
			{
				if(tags.TryPeek(out var hidden))hidden.Mixed=true;
				return;
			}
			var oc=Child(d,"OC");
			string source=SourceName(reader,d);
			bool explicitTag=tags.Any(z=>z.Source!="") || source!="";
			var info=Child(d,"PieceInfo");
			string layer=Text(Value(oc,"Name"));
			MarkEvidence? blocked=ProtectedName(name) || ProtectedName(layer) || info.Keys.Any(ProtectedName)?MarkEvidence.Frame:null;
			if(oc.Count!=0 && !explicitTag)blocked=MarkEvidence.Layer;
			if(oc.Count!=0 && (oc.ContainsKey("Intent") || Value(oc,"Type")=="/OCG"))
			{
				// An OCG controls display/print visibility. An isolated, independently
				// marked text Form can be removed without changing the group itself.
				if(blocked==null && !image && box.Area<.83 && tags.Count==1 &&
					tags.Peek() is {StandardWatermark:true,Header:false,Mixed:false} wm &&
					IsLayeredTextWatermark(rf,d,oc,info,token))
					wm.LayeredText=true;
				else blocked??=MarkEvidence.Layer;
			}
			if(box.Area>.83 && !explicitTag)blocked=image?MarkEvidence.Scan:MarkEvidence.Frame;
			if(!image && !explicitTag && blocked==null && HasNestedMark(rf))blocked=MarkEvidence.Nested;
			var feature=blocked!=null?new Feature("",""):ResourceFeature(rf,0,[],cache);
			if (image && blocked==null && visuals!=null && (sample==null || sample.Value.Intersection(box)>0))
				feature=visuals.Add(feature,page,reader.StreamBytes(rf,out _),token);
			Add(lex.Start,lex.End,box,image?MarkKind.Image:MarkKind.Form,feature,source,blocked,[name],
				Value(Child(d,"Group"),"S")=="/Transparency",
				Math.Abs((bounds[2]-bounds[0])/(bounds[3]-bounds[1]))*Math.Sqrt((transform.M11*transform.M11+transform.M12*transform.M12)/
				Math.Max(1e-12,transform.M21*transform.M21+transform.M22*transform.M22)));
		}
		void AddVector(string op)
		{
			var box=Box(page,matrix,l,t,r,b);
			if(!box.Valid || (!tags.Any(z=>z.Source!="") &&
				(!vectors || box.Area<.000001 || box.Area>.8)))
			{
				Other();
				return;
			}
			var signature=new StringBuilder(operators.ToString()).Append(op);
			string shape=Digest(signature.ToString());
			for(int k=0;k<coords.Count;k++)
			{
				double v=(k&1)==0?(coords[k]-l)/Math.Max(.00001,r-l):(coords[k]-t)/Math.Max(.00001,b-t);
				signature.Append(':').Append((int)Math.Round(1000*v));
			}
			double ratio=(r-l)/Math.Max(.00001,b-t);
			signature.Append(':').Append(ratio.ToString("F3",CultureInfo.InvariantCulture)).Append(':').Append(style);
			var feature=new Feature(Digest(signature.ToString()),shape);
			if (tags.Count==0 && rule!=null && rule.Kind==MarkKind.Vector && rule.Shape!=shape && !rule.Shape.StartsWith("group:",StringComparison.Ordinal)){Other();return;}
			Add(pathStart,lex.End,box,MarkKind.Vector,feature,"",null,[],false);
		}
		void AddCombination(int first, int start, int end)
		{
			var parts=result.Skip(first).ToArray();
			if(parts.Any(x=>x.Entry.Item.Kind!=MarkKind.Vector || x.Entry.Item.Reason!=MarkEvidence.Unmarked ||
				x.Entry.Item.Rule!.Shape.StartsWith("group:",StringComparison.Ordinal)))return;
			var box=parts.Aggregate(default(MarkBox),(z,y)=>z.Union(y.Entry.Item.Bounds));
			// Normalize in the unrotated crop frame. Page rotation is a viewing property.
			MarkBox Local(MarkBox v)=>geometry[page].Rotation switch
			{
				1=>new(v.Y,1-v.Right,v.Height,v.Width),
				2=>new(1-v.Right,1-v.Bottom,v.Width,v.Height),
				3=>new(1-v.Bottom,v.X,v.Height,v.Width),
				_=>v
			};
			var bounds=Local(box);
			var signature=string.Join(";",parts.Select(x=>
			{
				var item=x.Entry.Item;var p=Local(item.Bounds);
				return FormattableString.Invariant($"{item.Rule!.Fingerprint}/{(p.X-bounds.X)/bounds.Width:F3}/{(p.Y-bounds.Y)/bounds.Height:F3}/{p.Width/bounds.Width:F3}/{p.Height/bounds.Height:F3}");
			}));
			var shape="group:"+Digest(string.Join(";",parts.Select(x=>x.Entry.Item.Rule!.Shape)));
			Add(start,end,box,MarkKind.Vector,new(Digest(signature),shape),"",null,[],false);
		}
		void CloseMark(Tag a)
		{
			var children=result.Skip(a.First).ToArray();
			if (children.Length==0)
			{
				result.Add(new(Keep(page,MarkEvidence.Mixed) with {Item=Keep(page,MarkEvidence.Mixed).Item with {Id=$"{page}:skip:{a.Start}"}},a.Source));
				return;
			}
			bool safe=!a.Mixed && a.Depth==stack.Count && !textMode && pathStart<0 &&
				(!a.LayeredText || children.Length==1 && children[0].Entry.Item.Kind==MarkKind.Form) &&
				((a.Wrapped && a.Closed) || children.Length==1) &&
				children.All(x=>x.Entry.Item.CanRemove && x.Entry.Item.Rule!=null);
			if (!safe)
			{
				for (int j=a.First;j<result.Count;j++)
				{
					var c=result[j];
					result[j]=c with { Entry=c.Entry with { Item=c.Entry.Item with {CanRemove=false,Confidence=MarkConfidence.Keep,Reason=MarkEvidence.Mixed}}};
				}
				return;
			}
			var first=children[0].Entry;
			var box=children.Aggregate(default(MarkBox),(z,y)=>z.Union(y.Entry.Item.Bounds));
			var feature=first.Item.Rule! with {Bounds=box};
			if(children.Length>1)feature=feature with { Fingerprint=Digest(string.Join(";",children.Select(c=>c.Entry.Item.Rule!.Fingerprint))) };
			var item=first.Item with { Id=$"{page}:c:{a.Start}:{lex.End}",Bounds=box,Rule=feature,
				Reason=a.LayeredText?MarkEvidence.LayeredText:first.Item.Reason };
			bool tagged=overlay?.TagStart==a.Start;
			if(tagged)
			{
				if(children.Length!=1 || item.Kind!=MarkKind.Vector || box.Area>.20)throw Invalid();
				item=item with {Reason=MarkEvidence.TaggedPath,Detail=Digest(overlay!.Stamp+":"+feature.Shape)};
			}
			result.RemoveRange(a.First,children.Length);
			result.Add(new(new(item,a.Start,lex.End,-1,children.SelectMany(c=>c.Entry.Names).ToArray(),
				children.Any(c=>c.Entry.Transparency),tagged && overlay!.OpenState),a.Source));
		}
	}

	// Never infer removability from a layer name. Require both the enclosing
	// Artifact subtype and independent Form metadata, then inspect the payload.
	private bool IsLayeredTextWatermark(Reader.Ref form,Dict d,Dict oc,Dict pieceInfo,CancellationToken token)
	{
		if(Value(oc,"Type")!="/OCG" || oc.ContainsKey("Intent") || d.ContainsKey("StructParents") ||
			d.ContainsKey("StructParent") || d.ContainsKey("Ref") || d.ContainsKey("OPI") ||
			!reader.TryReference(d["OC"],out var layer) ||
			!pieceInfo.Keys.Any(key=>Name(Value(Child(pieceInfo,key),"Private"))=="Watermark"))return false;

		var properties=Child(reader.Dictionary(reader.Root),"OCProperties");
		if(!properties.TryGetValue("OCGs",out var groups) || !reader.References(groups).Contains(layer))return false;
		var config=Child(properties,"D");
		if(config.Count==0 || properties.ContainsKey("Configs"))return false;
		if(config.TryGetValue("Locked",out var locked) && reader.References(locked).Contains(layer))return false;

		var fonts=Child(Child(d,"Resources"),"Font");
		var ops=new Operators(Encoding.Latin1.GetString(ReadStream(form)));
		bool inText=false,hasFont=false,painted=false;
		int depth=0,steps=0;
		while(ops.Next())
		{
			if((++steps&255)==0)token.ThrowIfCancellationRequested();
			if(steps>32_768)return false;
			switch(ops.Op)
			{
				case "q" when !inText: if(++depth>64)return false;break;
				case "Q" when !inText: if(--depth<0)return false;break;
				case "BT" when !inText: inText=true;hasFont=false;break;
				case "ET" when inText: inText=false;break;
				case "Tf" when inText:
					if(ops.Count!=2 || ops.N(1)==0 || Value(Child(fonts,Name(ops.Arg(0))),"Subtype") is not
						("/Type0" or "/Type1" or "/MMType1" or "/TrueType"))return false;
					hasFont=true;break;
				case "Tj" or "TJ" when inText && hasFont:
					if(ops.Count!=1)return false;
					var operand=ops.Arg(0);
					if(ops.Op=="Tj" ? !TextString(operand) : !operand.StartsWith('[') ||
						!reader.ArrayItems(operand).Any(TextString))return false;
					painted=true;break;
				case "Tr": if(ops.Count!=1 || ops.N(0) is not (0 or 1 or 2))return false;break;
				case "Td": case "TD": case "Tm": case "T*": case "Tc": case "Tw": case "Tz": case "TL": case "Ts":
				case "g": case "G": case "rg": case "RG": case "k": case "K":
				case "i": case "J": case "j": case "d": case "w": case "M": case "cm": break;
				default:return false; // paths, images, nested marks, clipping, other drawing operators
			}
		}
		return painted && !inText && depth==0;

		static bool TextString(string s) => s.Length>2 && (s[0]=='(' || s[0]=='<' && s[1]!='<');
	}

	private bool HasNestedMark(Reader.Ref rf)
	{
		var body=Encoding.Latin1.GetString(ReadStream(rf));
		if(!body.Contains("Watermark",StringComparison.OrdinalIgnoreCase))return false;
		var ops=new Operators(body);
		while(ops.Next())
			if(ops.Op is "BMC" or "BDC" && (Name(ops.Arg(0))==PageDecorationTags.Watermark ||
				ops.Arg(1).Contains("Watermark",StringComparison.OrdinalIgnoreCase)))return true;
		return false;
	}
}
