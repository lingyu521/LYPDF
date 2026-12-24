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
	private sealed class ScanTextReader(byte[] pdf) : IDisposable
	{
		private PdfDocument? doc;
		public void Dispose()=>doc?.Dispose();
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
