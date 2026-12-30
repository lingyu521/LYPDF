// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading;
using Reader = PdfViewer.PdfPageInheritance.SnapshotReader;
using Dict = System.Collections.Generic.Dictionary<string,string>;

namespace PdfViewer;

public sealed partial class WatermarkReview
{
	private sealed record ScanUrl(string Text, string Font, int End);
	private sealed record Overlay(int StyleStart, int TagStart, string Stamp, bool OpenState, ScanUrl? Url);

	// A legacy producer starts the decoration's graphics state inside the preceding
	// Part, then ends the page without restoring it. Prove the entire envelope,
	// including the opaque underlay, before accepting that one specific imbalance.
	private Overlay? ScanOverlay(int page,string text,Dict resources,CancellationToken token)
	{
		if(!text.Contains("Do",StringComparison.Ordinal) ||
			(!text.Contains("JTWM",StringComparison.Ordinal) &&
			 !text.Contains("www.",StringComparison.OrdinalIgnoreCase) &&
			 !text.Contains("http",StringComparison.OrdinalIgnoreCase)))return null;

		var op=new Operators(text);
		bool next=op.Next();
		bool At(string name,int n)=>next && op.Op==name && op.Count==n;
		void Advance()=>next=op.Next();
		bool Take(string name,int n=0)
		{
			if(!At(name,n))return false;
			Advance();
			return true;
		}

		ScanUrl? url=null;
		if(At("q",0))
		{
			Advance();
			if(At("BT",0))
			{
				var label=ReadWhiteLabel(op,Child(resources,"Font"));
				if(label==null)return null;
				Advance();
				if(!At("Q",0))return null;
				if(IsWebAddress(label.Value.Text))url=new(label.Value.Text,label.Value.Font,op.End);
				Advance();
			}
			else return null;
		}
		Take("ri",1);
		Take("i",1);
		if(At("gs",1))
		{
			var state=Child(Child(resources,"ExtGState"),Name(op.Arg(0)));
			if(state.Count==0 || state.Keys.Any(k=>k is not ("BM" or "SMask" or "CA" or "ca" or "AIS" or "Type")) ||
				Value(state,"SMask") is not ("" or "/None") || Value(state,"BM") is not ("" or "/Normal") ||
				state.ContainsKey("ca") && Number(Value(state,"ca"))!=1)return null;
			Advance();
		}

		bool part=At("BDC",2) && Name(op.Arg(0))=="Part";
		if(part)Advance();
		if(!Take("q") || !At("cm",6))return null;
		var matrix=new Matrix3x2(op.N(0),op.N(1),op.N(2),op.N(3),op.N(4),op.N(5));
		if(matrix.M12!=0 || matrix.M21!=0 || matrix.M11==0 || matrix.M22==0 ||
			Box(page,matrix,0,0,1,1).Area<.99999)return null;
		Advance();
		if(!At("Do",1))return null;
		var image=Child(Child(resources,"XObject"),Name(op.Arg(0)));
		if(Value(image,"Subtype")!="/Image" || image.ContainsKey("SMask") || image.ContainsKey("Mask") ||
			image.ContainsKey("OC") || image.ContainsKey("SMaskInData") || image.ContainsKey("Alternates") ||
			Value(image,"ImageMask") is not ("" or "false") || Value(image,"Filter")=="/JPXDecode")return null;
		Advance();
		if(!Take("Q"))return null;
		if(part && Take("EMC"))part=false;
		if(!next)return part || url==null?null:new(-1,-1,"",false,url);

		int style=op.Start;
		if(!Take("q"))return null;
		if(At("cs",1) && Name(op.Arg(0))=="DeviceRGB")Advance();
		if(!At("scn",3) && !At("rg",3))return null;
		for(int i=0;i<3;i++)if(op.N(i) is <0 or >1)return null;
		string color=text[op.Start..op.End];
		Advance();
		int styles=0;
		while(At("J",1) || At("d",2) || At("j",1) || At("w",1) || At("M",1) || At("i",1))
		{
			if(++styles>16)return null;
			Advance();
		}
		if(part && !Take("EMC"))return null;
		// After a path-only removal the independently selectable label can remain.
		if(Take("Q"))return !next && url!=null?new(-1,-1,"",false,url):null;
		if(!At("BDC",2) || Name(op.Arg(0))!="FNCTTag" || !op.Arg(1).StartsWith("<<",StringComparison.Ordinal))return null;
		int tag=op.Start;
		var props=Reader.ParseDictionary(op.Arg(1));
		if(props.Count!=1 || !props.TryGetValue("JTWM",out string? raw))return null;
		string stamp=Name(raw);
		// JTWM may omit leading zeros in the millisecond field. Validate only;
		// retain the original stamp for grouping and never rewrite the input.
		if(!DateTime.TryParseExact(stamp,
			["yyyy/M/d H:m:s:fff","yyyy/M/d H:m:s:ff","yyyy/M/d H:m:s:f","yyyy/M/d H:m:s"],
			CultureInfo.InvariantCulture,DateTimeStyles.None,out _))return null;
		Advance();

		int steps=0,moves=0;
		while(At("m",2) || At("l",2) || At("c",6) || At("v",4) || At("y",4) || At("h",0))
		{
			if((++steps&2047)==0)token.ThrowIfCancellationRequested();
			if(steps>100_000 || steps==1 && op.Op!="m")return null;
			if(op.Op=="m")moves++;
			Advance();
		}
		if(moves<2 || !(Take("f") || Take("f*") || Take("F")) || !Take("EMC"))return null;
		bool open=!next;
		if(!open && (!Take("Q") || next))return null;
		return new(style,tag,stamp+":"+color,open,url);
	}

	private static bool IsWebAddress(string value) =>
		value.Length is >=6 and <=2048 && value.All(c=>c>' ' && c<127 && c!='\\') &&
		(value.StartsWith("www.",StringComparison.OrdinalIgnoreCase) ||
		 value.StartsWith("https://",StringComparison.OrdinalIgnoreCase) ||
		 value.StartsWith("http://",StringComparison.OrdinalIgnoreCase)) &&
		PdfTextUrlWatermark.TryAddress(value,out var uri) && uri!.HostNameType==UriHostNameType.Dns &&
		uri.Host.Contains('.') && uri.UserInfo.Length==0;

	// A single literal text show. No concatenation of words, nested drawing,
	// clipping, invisible OCR runs or arbitrary font encodings.
	private (string Text,string Font)? ReadWhiteLabel(Operators op,Dict fonts)
	{
		bool white=false,device=false;
		string? value=null,font=null;
		for(int i=0;i<32 && op.Next();i++)
		{
			if(op.Op=="ET" && op.Count==0 && value!=null && font!=null)return (value,font);
			if(value!=null)return null;
			switch(op.Op)
			{
				case "cs" when op.Count==1 && Name(op.Arg(0))=="DeviceRGB":device=true;white=false;break;
				case "rg" when op.Count==3:
				case "scn" or "sc" when device && op.Count==3:
					device=true;white=op.N(0)==1 && op.N(1)==1 && op.N(2)==1;break;
				case "g" when op.Count==1:device=false;white=op.N(0)==1;break;
				case "Tr" when op.Count==1 && op.N(0)==0:break;
				case "Tf" when op.Count==2 && op.N(1)>0:
					var name=Name(op.Arg(0));
					if(font!=null || !fonts.TryGetValue(name,out font) ||
						Value(Child(fonts,name),"Subtype") is not ("/Type0" or "/TrueType" or "/Type1"))return null;
					break;
				case "CS" or "SCN" or "i" or "w" when op.Count==1:
				case "Td" or "TD" when op.Count==2:
				case "Tm" when op.Count==6:break;
				case "Tj" or "TJ" when op.Count==1 && white && font!=null:
					var s=op.Arg(0);
					if(op.Op=="TJ")
					{
						if(!s.StartsWith('['))return null;
						var parts=reader.ArrayItems(s).Take(2).ToArray();
						if(parts.Length!=1)return null;
						s=parts[0];
					}
					if(!s.StartsWith('(') || s.Length>2050 || s.Contains('\\'))return null;
					value=Text(s);
					break;
				default:return null;
			}
		}
		return null;
	}


	private Candidate? CoveredAddress(int index,Dict objects,Overlay overlay,ScanUrl label,ScanTextReader scans)
	{
		if(!scans.TryRead(index,label.Text,out var rect))return null;
		var bounds=Box(index,Matrix3x2.Identity,rect.left,rect.bottom,rect.right,rect.top);
		if(!bounds.Valid || bounds.Area>=.20)return null;

		// Some producers leave one unpainted source Form with the same font and
		// literal. Only detach that local resource if the page no longer invokes it.
		var copies=new List<string>();
		foreach(var pair in objects)
		{
			if(!reader.TryReference(pair.Value,out var rf))continue;
			var form=reader.Dictionary(rf);
			if(Value(form,"Subtype")!="/Form" || form.ContainsKey("OC") || form.ContainsKey("StructParents") ||
				form.ContainsKey("StructParent") || form.ContainsKey("PieceInfo") || ProtectedName(pair.Key))continue;
			var fonts=Child(Child(form,"Resources"),"Font");
			if(!fonts.Values.Contains(label.Font) || !int.TryParse(Value(form,"Length"),out var length) ||
				length is <=0 or >16384 || Value(form,"Filter") is not ("" or "/FlateDecode" or "/Fl"))continue;
			var ops=new Operators(Encoding.Latin1.GetString(ReadStream(rf)));
			if(ops.Next() && ops.Op=="BT" && ops.Count==0 && ReadWhiteLabel(ops,fonts)==(label.Text,label.Font) &&
				!ops.Next())copies.Add(pair.Key);
		}
		var key=Digest("covered:"+label.Text);
		var rule=new MarkRule(MarkKind.HiddenUrl,key,key,bounds,bounds.Width/bounds.Height,1,0,0,false,0,false);
		var item=new MarkItem($"{index}:c:0:{label.End}",index,bounds,MarkKind.HiddenUrl,MarkEvidence.CoveredUrl,
			copies.Count==1?MarkConfidence.Explicit:MarkConfidence.Possible,true,rule,null,label.Text);
		return new(new(item,0,label.End,-1,copies.Count==1?[copies[0]]:[],false,overlay.OpenState),"");
	}

	// Require an isolated trailing text run after the entire scan. No resource
	// deletion, text rewriting, page-wide URL search or link inference.
	private Candidate? MarginLabel(int page,string text,Dict resources,ScanTextReader scans)
	{
		if(text.Length>32768 || !text.Contains("Tj",StringComparison.Ordinal) ||
			!text.Contains("Do",StringComparison.Ordinal))return null;
		var op=new Operators(text);
		bool At(string name,int count=0)
		{
			if(op.Op!=name || op.Count!=count)return false;
			for(int i=0;i<count;i++)
			{
				var arg=op.Arg(i);
				if(i==0 && name is "Do" or "Tf") { if(!arg.StartsWith('/') || arg.Length<2)return false; }
				else if(name=="Tj") { if(!arg.StartsWith('(') && (!arg.StartsWith('<') || arg.StartsWith("<<",StringComparison.Ordinal)))return false; }
				else if(!float.TryParse(arg,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,
					CultureInfo.InvariantCulture,out float n) || !float.IsFinite(n))return false;
			}
			return true;
		}
		bool Next(string name,int count=0)=>op.Next() && At(name,count);
		if(!Next("q"))return null;
		int depth=1;
		bool image=false;
		while(depth!=0)
		{
			if(!op.Next())return null;
			if(At("Q")){depth--;continue;}
			if(image)return null;
			if(At("q") && depth<8){depth++;continue;}
			if(At("cm",6) && op.N(0)!=0 && op.N(1)==0 && op.N(2)==0 && op.N(3)!=0)continue;
			if(At("m",2) || At("re",4))
			{
				if(At("m",2))
				{
					float x=op.N(0),y=op.N(1);
					if(!Next("l",2) || op.N(1)!=y || op.N(0)==x)return null;
					float right=op.N(0);
					if(!Next("l",2) || op.N(0)!=right || op.N(1)==y)return null;
					float top=op.N(1);
					if(!Next("l",2) || op.N(0)!=x || op.N(1)!=top || !Next("h"))return null;
				}
				else if(op.N(2)==0 || op.N(3)==0)return null;
				if(!op.Next() || !(At("W") || At("W*")) || !Next("n"))return null;
				continue;
			}
			if(!At("Do",1))return null;
			var pic=Child(Child(resources,"XObject"),Name(op.Arg(0)));
			if(Value(pic,"Subtype")!="/Image" || pic.Keys.Any(k=>k is "Mask" or "SMask" or "OC" or
				"SMaskInData" or "Alternates" or "ImageMask") || Value(pic,"Filter")=="/JPXDecode")return null;
			image=true;
		}
		if(!image || !Next("q"))return null;
		int start=op.Start;
		if(!op.Next())return null;
		PdfiumNative.FS_RECTF? clip=null;
		if(At("re",4))
		{
			clip=new PdfiumNative.FS_RECTF { left=op.N(0),bottom=op.N(1),right=op.N(0)+op.N(2),top=op.N(1)+op.N(3) };
			if(!Next("W") || !Next("n") || !op.Next())return null;
		}
		if(At("cm",6))
		{
			if(op.N(0)!=1 || op.N(1)!=0 || op.N(2)!=0 || op.N(3)!=1 || op.N(4)!=0 || op.N(5)!=0 || !op.Next())return null;
		}
		if(At("BT") && (!Next("Tf",2) || op.N(1)<=0 || !Child(resources,"Font").ContainsKey(Name(op.Arg(0))) || !Next("TL",1) || !Next("ET") || !op.Next()))return null;
		if(!At("rg",3) || op.N(0) is <0 or >1 || op.N(1) is <0 or >1 || op.N(2) is <0 or >1 || !Next("BT") || !Next("Tm",6) || op.N(0)!=1 || op.N(1)!=0 ||
			op.N(2)!=0 || op.N(3)!=1 || !Next("Tf",2) || op.N(1) is <=0 or >36)return null;
		var font=Child(Child(resources,"Font"),Name(op.Arg(0)));
		if(Value(font,"Subtype") is not ("/TrueType" or "/Type1" or "/Type0") ||
			!op.Next() || At("TL",1) && !op.Next() || !At("Tj",1) || op.Arg(0).Length>2048 ||
			!op.Next() || At("T*") && !op.Next() || !At("ET") || !Next("Q"))return null;
		int end=op.End;
		if(op.Next() || !scans.ReadMargin(page,out var label,out var rect,out var scan))return null;
		if(clip is { } cut && (!float.IsFinite(cut.right) || !float.IsFinite(cut.top) || rect.left<cut.left || rect.right>cut.right || rect.bottom<cut.bottom || rect.top>cut.top))return null;
		var paper=geometry[page].Box;
		if(rect.left<paper.Left || rect.right>paper.Right || rect.top>paper.Top || rect.bottom<paper.Bottom)return null;
		var bounds=Box(page,Matrix3x2.Identity,rect.left,rect.bottom,rect.right,rect.top);
		if(Box(page,Matrix3x2.Identity,scan.left,scan.bottom,scan.right,scan.top).Area<.95 ||
			!bounds.Valid || bounds.Area>.05 || Math.Min(bounds.Width,bounds.Height)>.06 ||
			Math.Min(Math.Min(bounds.Right,1-bounds.X),Math.Min(bounds.Bottom,1-bounds.Y))>.10)return null;
		var key=HashBytes(Encoding.UTF8.GetBytes(FormattableString.Invariant(
			$"margin:{geometry[page].Rotation}:{bounds.X:F4}:{bounds.Y:F4}:{bounds.Width:F4}:{bounds.Height:F4}:{label}:{Digest(text[start..end])}")));
		var rule=new MarkRule(MarkKind.MarginText,key,"",bounds,bounds.Width/bounds.Height,1,geometry[page].Rotation,1,false,0,false);
		var item=new MarkItem($"{page}:c:{start}:{end}",page,bounds,MarkKind.MarginText,MarkEvidence.MarginText,
			MarkConfidence.Possible,true,rule,null,label);
		return new(new(item,start,end,-1,[],false),"");
	}

	internal static bool MayCoverUrl(nint page)
	{
		if(page==0 || PdfiumNative.FPDFPage_CountObjects(page) is not (2 or 3))return false;
		var obj=PdfiumNative.FPDFPage_GetObject(page,0);
		var image=PdfiumNative.FPDFPage_GetObject(page,1);
		return obj!=0 && image!=0 && PdfiumNative.FPDFPageObj_GetType(obj)==PdfiumNative.FPDF_PAGEOBJ_TEXT &&
			PdfiumNative.FPDFPageObj_GetType(image)==PdfiumNative.FPDF_PAGEOBJ_IMAGE &&
			PdfiumNative.FPDFTextObj_GetTextRenderMode(obj)==0 &&
			PdfiumNative.FPDFPageObj_GetFillColor(obj,out var r,out var g,out var b,out var a)!=0 &&
			r==255 && g==255 && b==255 && a==255;
	}

	// Lazy, per-scan document owned under the existing PDFium gate. The actual
	// decoded glyphs must match the operand, and the opaque image must paint next.
	internal sealed class ScanTextReader(byte[] pdf) : IDisposable
	{
		private PdfDocument? doc;
		internal PdfDocument Document => doc ??= new PdfDocument(pdf);
		public void Dispose()=>doc?.Dispose();
		public bool ReadMargin(int index,out string label,out PdfiumNative.FS_RECTF box,out PdfiumNative.FS_RECTF scan)
		{
			label="";box=scan=default;
			doc??=new PdfDocument(pdf);
			nint page=doc.OpenPage(index);
			if(page==0)return false;
			try
			{
				if(PdfiumNative.FPDFPage_CountObjects(page)!=2)return false;
				var image=PdfiumNative.FPDFPage_GetObject(page,0);
				var obj=PdfiumNative.FPDFPage_GetObject(page,1);
				if(image==0 || obj==0 || PdfiumNative.FPDFPageObj_GetType(image)!=PdfiumNative.FPDF_PAGEOBJ_IMAGE ||
					PdfiumNative.FPDFPageObj_GetType(obj)!=PdfiumNative.FPDF_PAGEOBJ_TEXT ||
					PdfiumNative.FPDFTextObj_GetTextRenderMode(obj)!=0 ||
					PdfiumNative.FPDFPageObj_GetFillColor(obj,out var r,out var g,out var b,out var a)==0 || a!=255 ||
					Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))<80 ||
					PdfiumNative.FPDFPageObj_GetBounds(image,out var l,out var bot,out var right,out var top)==0 ||
					PdfiumNative.FPDFPageObj_GetBounds(obj,out var x,out var y,out var x2,out var y2)==0 ||
					x<l || y<bot || x2>right || y2>top || x>=x2 || y>=y2)return false;
				var text=PdfiumNative.FPDFText_LoadPage(page);
				if(text==0)return false;
				try
				{
					ulong size=PdfiumNative.FPDFTextObj_GetText(obj,text,Array.Empty<ushort>(),0);
					if(size is <6 or >258 || size%2!=0)return false;
					var chars=new ushort[size/2];
					if(PdfiumNative.FPDFTextObj_GetText(obj,text,chars,size)!=size || chars[^1]!=0)return false;
					label=new string(chars[..^1].Select(v=>(char)v).ToArray());
					if(label.Any(c=>char.IsControl(c) || c=='\uFFFD' ||
						char.GetUnicodeCategory(c)==UnicodeCategory.Format) || !IsMarginLabel(label))return false;
					box=new(){left=x,bottom=y,right=x2,top=y2};
					scan=new(){left=l,bottom=bot,right=right,top=top};
					return true;
				}
				finally {PdfiumNative.FPDFText_ClosePage(text);}
			}
			finally {PdfiumNative.FPDF_ClosePage(page);}
		}

		internal static bool IsMarginLabel(string text)
		{
			if (text.Length>128 || ProtectedName(text) || text.Contains('@') ||
				new[]{"图号","图名","项目名称","设计单位","工程名称","页码","编号","编制","版权","copyright","title","drawing","sheet ","page "}
					.Any(s=>text.Contains(s,StringComparison.OrdinalIgnoreCase)))return false;
			return text.Trim().ToUpperInvariant() is "样本" or "仅供内部使用" or "SAMPLE" or "DRAFT" or "INTERNAL USE ONLY" || SingleDomain(text)!=null;
		}

		internal static string? SingleDomain(string text)
		{
			// A file extension in the path is not another host. Keep rejecting credentials
			// and any second URL in the suffix, even when a query embeds one.
			if(text.Contains('@') || text.Contains('\\'))return null;
			var link=text.Trim();
			if(!link.Any(char.IsWhiteSpace))
			{
				int scheme=link.IndexOf("://",StringComparison.Ordinal);
				if(scheme>=0 && !(link.StartsWith("https://",StringComparison.OrdinalIgnoreCase) ||
					link.StartsWith("http://",StringComparison.OrdinalIgnoreCase)))return null;
				int start=scheme<0?0:scheme+3;
				int path=link.IndexOfAny(['/','?','#'],start);
				if(path>start && link.AsSpan(start,path-start).Contains('.'))
				{
					if(link[path..].Contains("//",StringComparison.Ordinal))return null;
					text=link[start..path];
				}
			}
			var parts=new string(text.Select(c=>char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : ' ').ToArray());
			string? domain=null;
			foreach(var run in parts.Split(' ',StringSplitOptions.RemoveEmptyEntries))
			{
				var names=run.Trim('.').Split('.');
				if(names.Length<2)continue;
				var suffix=names[^1].ToLowerInvariant();
				if(suffix is not ("com" or "net" or "org" or "info" or "edu" or "gov" or "biz" or "online" or "site" or "xyz" or "design")
					&& !(suffix.Length==2 && suffix.All(char.IsAsciiLetter)))return null;
				if(run.StartsWith('.') || !names.All(n=>n.Length is >0 and <=63 && n[0]!='-' && n[^1]!='-') || !names[^2].Any(char.IsAsciiLetter))return null;
				if(domain!=null)return null;
				domain=run.TrimEnd('.');
			}
			return domain;
		}

		public bool TryRead(int index,string address,out PdfiumNative.FS_RECTF box)
		{
			box=default;
			doc??=new PdfDocument(pdf);
			nint page=doc.OpenPage(index);
			if(page==0)return false;
			try
			{
				if(!MayCoverUrl(page))return false;
				var obj=PdfiumNative.FPDFPage_GetObject(page,0);
				var image=PdfiumNative.FPDFPage_GetObject(page,1);
				if(PdfiumNative.FPDFPageObj_GetBounds(obj,out var x1,out var y1,out var x2,out var y2)==0 ||
					PdfiumNative.FPDFPageObj_GetBounds(image,out var l,out var bot,out var right,out var top)==0 ||
					x1<l-.01f || x2>right+.01f || y1<bot-.01f || y2>top+.01f)return false;
				var text=PdfiumNative.FPDFText_LoadPage(page);
				if(text==0)return false;
				try
				{
					var data=new ushort[address.Length+1];
					ulong size=(ulong)data.Length*2;
					if(PdfiumNative.FPDFTextObj_GetText(obj,text,null!,0)!=size ||
						PdfiumNative.FPDFTextObj_GetText(obj,text,data,size)!=size)return false;
					for(int i=0;i<address.Length;i++)if(data[i]!=address[i])return false;
					box=new(){left=x1,bottom=y1,right=x2,top=y2};
					return true;
				}
				finally {PdfiumNative.FPDFText_ClosePage(text);}
			}
			finally {PdfiumNative.FPDF_ClosePage(page);}
		}
	}
}
