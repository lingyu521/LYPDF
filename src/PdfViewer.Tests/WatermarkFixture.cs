// SPDX-License-Identifier: GPL-3.0-only
using System.Text;

namespace PdfViewer.Tests;

// Generated on demand. The two pages share contents and resources and intentionally
// have different media dimensions, crop origins, rotation and annotation arrays.
internal static class WatermarkFixture
{
    internal static string Object(string name,int x,int y) => $"q 1 0 0 1 {x} {y} cm /{name} Do Q";
    internal static string Mark(string subtype,int x=30,int y=40) =>
        $"/Artifact <</Type/Pagination/Subtype/{subtype}>> BDC {Object("Symbol",x,y)} EMC";

    internal const string PageImage="q 420 0 0 340 0 0 cm /Pic Do Q";
    internal const string PathOverlay="/Part <</MCID 0>> BDC "+PageImage+
        " q /DeviceRGB cs .8 .1 0 scn 1 i EMC /FNCTTag <</JTWM/2020#2F8#2F5#201:02:03:456>> BDC "+
        "32 250 m 47 254 l 32 258 l h 55 250 m 63 254 l 55 258 l h f EMC";
    internal static string CornerOverlay(string suffix) =>
        "1 i "+PageImage+" q /DeviceRGB cs .9 0 0 scn 1 i "+
        "/FNCTTag <</JTWM/2021#2F7#2F9#202:07:53"+suffix+">> BDC "+
        "325 286 m 340 290 l 325 294 l h 350 286 m 388 290 l 350 294 l h f EMC";
    internal const string SampleUrl="www.sample.invalid";
    internal const string WhiteUrl="q BT /DeviceRGB cs 1 1 1 scn /F1 12 Tf 130 90 Td [("+SampleUrl+")] TJ ET Q ";

    internal static byte[] Make(string content,bool annotate=false,bool signed=false,bool alternate=false,
        string? layerText=null,bool privateMark=true,bool locked=false,string? urlCopy=null,string imageProperties="",
        string ordinaryLinkBox="30 40 70 62")
    {
        string Stream(string data,string attributes="") =>
            $"<< {attributes} /Length {data.Length} >>\nstream\n{data}\nendstream";
        string form=Stream("0.1 0.4 0.9 rg 0 0 40 22 re f","/Type/XObject/Subtype/Form/BBox[0 0 40 22]/Resources<<>>");
        string image=string.Concat(Enumerable.Range(0,64).Select(i=>(char)((i%8>i/8?230:33)+(alternate?4:0))));
        string names=alternate?"/Symbol 18 0 R /Pic 19 0 R":"/Symbol 6 0 R /Pic 7 0 R";
        string bitmap=Stream(image,"/Type/XObject/Subtype/Image/Width 8/Height 8/BitsPerComponent 8/ColorSpace/DeviceGray "+imageProperties);
        string annotations=annotate?"/Annots[9 0 R 10 0 R 11 0 R 12 0 R 13 0 R]":signed?"/Annots[16 0 R]":"";
        string catalog=signed?"/AcroForm<</Fields[16 0 R]/SigFlags 3>>":"";
        if(layerText!=null)
        {
            catalog+="/OCProperties<</OCGs[20 0 R]/D<</Order[20 0 R]/ON[20 0 R]"+
                (locked?"/Locked[20 0 R]":"")+">>>>";
            form=Stream(layerText,"/Type/XObject/Subtype/Form/BBox[0 0 40 22]/OC 20 0 R/Resources<</Font<</F1 21 0 R>>>>"+
                (privateMark?"/PieceInfo<</Vendor<</Private/Watermark>>>>":""));
        }
        if(urlCopy!=null)names+=" /SourceCopy 22 0 R";
        string[] objects=[
            $"<< /Type/Catalog /Pages 2 0 R {catalog} >>",
            $"<< /Type/Pages /Kids[3 0 R 4 0 R] /Count 2 /Resources<< /Font<</F1 21 0 R>> /XObject<< {names} /Seal 6 0 R /App 14 0 R >> "+
            "/Properties<</Water<</Type/Pagination/Subtype/Watermark>>>> >> >>",
            $"<< /Type/Page /Parent 2 0 R /MediaBox[0 0 400 300] /Contents 5 0 R {annotations} >>",
            "<< /Type/Page /Parent 2 0 R /MediaBox[0 0 460 360] /CropBox[10 20 410 320] /Rotate 90 /Contents 5 0 R >>",
            Stream(content),form,bitmap,
            "<< /S/URI /URI(https://sample.invalid/art) >>",
            "<< /Type/Annot/Subtype/Link/Rect[30 40 70 62]/Border[0 0 0]/Private/Acme/A 8 0 R >>",
            $"<< /Type/Annot/Subtype/Link/Rect[{ordinaryLinkBox}]/Border[0 0 0]/A 8 0 R >>",
            "<< /Type/Annot/Subtype/Link/Rect[220 60 260 82]/Border[0 0 0]/Private/Acme/A 8 0 R >>",
            "<< /Type/Annot/Subtype/Watermark/Rect[90 120 130 142]/AP<</N 6 0 R>> >>",
            "<< /Type/Annot/Subtype/FreeText/Rect[175 140 215 162]/Contents(review)/AP<</N 6 0 R>> >>",
            Stream("0 0 0 rg 0 0 40 22 re f","/Type/XObject/Subtype/Form/BBox[0 0 40 22]/Resources<<>>/PieceInfo<</Vendor<</Private/Watermark>>>>"),
            "<< /Type/Sig /Filter/Adobe.PPKLite /SubFilter/adbe.pkcs7.detached /ByteRange[0 1 6 1] /Contents<0000> >>",
            "<< /FT/Sig /Type/Annot /Subtype/Widget /Rect[0 0 1 1] /V 15 0 R /T(Test) >>",
            "<<>>",form,bitmap,
            "<< /Type/OCG /Name(Watermark) >>",
            "<< /Type/Font/Subtype/Type1/BaseFont/Helvetica >>",
            Stream($"BT 1 1 1 rg /F1 12 Tf ({urlCopy}) Tj ET",
                "/Type/XObject/Subtype/Form/BBox[0 0 240 40]/Resources<</Font<</F1 21 0 R>>>>")
        ];
        var pdf=new StringBuilder("%PDF-1.7\n");
        var table=new StringBuilder($"xref\n0 {objects.Length+1}\n0000000000 65535 f \n");
        for(int i=0;i<objects.Length;i++)
        {
            table.Append($"{pdf.Length:0000000000} 00000 n \n");
            pdf.Append($"{i+1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int offset=pdf.Length;
        pdf.Append(table).Append($"trailer\n<< /Size {objects.Length+1} /Root 1 0 R >>\nstartxref\n{offset}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }
}
