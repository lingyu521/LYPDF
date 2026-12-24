// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace PdfViewer;

public sealed partial class WatermarkReview
{
	// Decode only the corresponding image, never the drawing behind it. This lookup
	// is local to the snapshot. A rule carries neither a handle nor an object number.
	private sealed class ImageSamples(byte[] source) : IDisposable
	{
		private PdfDocument? document;
		private readonly Dictionary<string,ulong?> hashes = new();
		public void Dispose() => document?.Dispose();

		public Feature Add(Feature feature, int pageIndex, ReadOnlyMemory<byte> stream, CancellationToken token)
		{
			if (!hashes.TryGetValue(feature.Fingerprint,out var hash))
			{
				document ??= new PdfDocument(source);
				var page = document.OpenPage(pageIndex);
				if(page==0) return feature;
				try
				{
					int count=PdfiumNative.FPDFPage_CountObjects(page);
					for (int i=0;i<count;i++)
					{
						if((i&255)==0)token.ThrowIfCancellationRequested();
						nint obj=PdfiumNative.FPDFPage_GetObject(page,i);
						if(PdfiumNative.FPDFPageObj_GetType(obj)!=PdfiumNative.FPDF_PAGEOBJ_IMAGE ||
							PdfiumNative.FPDFImageObj_GetImageDataRaw(obj,null,0)!=(ulong)stream.Length)continue;
						byte[] data=new byte[stream.Length];
						if(PdfiumNative.FPDFImageObj_GetImageDataRaw(obj,data,(ulong)data.Length)!=(ulong)data.Length ||
							!data.AsSpan().SequenceEqual(stream.Span))continue;
						nint bitmap=PdfiumNative.FPDFImageObj_GetBitmap(obj);
						if(bitmap==0)break;
						try { hash=Signature(bitmap); }
						finally { PdfiumNative.FPDFBitmap_Destroy(bitmap); }
						break;
					}
				}
				finally { PdfiumNative.FPDF_ClosePage(page); }
				hashes[feature.Fingerprint]=hash;
			}
			return hash.HasValue ? feature with {HasVisual=true,Visual=hash.Value} : feature;
		}

		private static ulong? Signature(nint bitmap)
		{
			int w=PdfiumNative.FPDFBitmap_GetWidth(bitmap), h=PdfiumNative.FPDFBitmap_GetHeight(bitmap);
			int stride=PdfiumNative.FPDFBitmap_GetStride(bitmap);
			int bpp=PdfiumNative.FPDFBitmap_GetFormat(bitmap) switch { 1=>1, 2=>3, 3 or 4=>4, _=>0 };
			nint ptr=PdfiumNative.FPDFBitmap_GetBuffer(bitmap);
			if(w<=0 || h<=0 || bpp==0 || stride<(long)w*bpp || (long)stride*h>int.MaxValue || ptr==0)return null;
			Span<int> gray=stackalloc int[64];
			int sum=0,min=255,max=0;
			for(int i=0;i<64;i++)
			{
				int x=(int)((2L*(i%8)+1)*w/16),y=(int)((2L*(i/8)+1)*h/16);
				int p=y*stride+x*bpp;
				int v=bpp==1?Marshal.ReadByte(ptr,p):
					(Marshal.ReadByte(ptr,p)+2*Marshal.ReadByte(ptr,p+1)+Marshal.ReadByte(ptr,p+2))/4;
				sum+=gray[i]=v;
				min=Math.Min(min,v);max=Math.Max(max,v);
			}
			if(max-min<12)return null;
			ulong key=0;
			for(int i=0;i<64;i++)if(gray[i]*64>=sum)key|=1UL<<i;
			return key;
		}
	}
}
