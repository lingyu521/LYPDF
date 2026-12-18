// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace PdfViewer;

// In review, sheet coordinates are physical points measured from each page centre.
// The same positive, uniform scale and clockwise rotation are used for paper and ink.
public readonly record struct ReviewRegistration(double X, double Y, double Scale, double Angle)
{
	public PdfPoint Map(PdfPoint p)
	{
		var (s,c) = Math.SinCos(Angle);
		return new(X + Scale * (c*p.X - s*p.Y), Y + Scale * (s*p.X + c*p.Y));
	}

	public PdfPoint Unmap(PdfPoint p)
	{
		var (s,c) = Math.SinCos(Angle);
		return new(((p.X-X)*c + (p.Y-Y)*s)/Scale, ((p.Y-Y)*c - (p.X-X)*s)/Scale);
	}

	// Centred least-squares similarity, B -> A. Two pairs are exact. More pairs
	// balance pick error without introducing reflection, shear or unequal scales.
	public static bool TryFit(IReadOnlyList<PdfPoint> a, IReadOnlyList<PdfPoint> b, out ReviewRegistration result)
	{
		result = default;
		if (a.Count < 2 || b.Count != a.Count) return false;
		double ax=0, ay=0, bx=0, by=0;
		for (int i=0; i<a.Count; i++)
		{
			ax += a[i].X; ay += a[i].Y;
			bx += b[i].X; by += b[i].Y;
		}
		ax /= a.Count; ay /= a.Count; bx /= a.Count; by /= a.Count;
		double dot=0, cross=0, norm=0;
		for (int i=0; i<a.Count; i++)
		{
			double u = b[i].X-bx, v = b[i].Y-by, x = a[i].X-ax, y = a[i].Y-ay;
			dot += u*x + v*y;
			cross += u*y - v*x;
			norm += u*u + v*v;
		}
		if (norm < 1e-12) return false;
		double scale = Math.Sqrt(dot*dot + cross*cross)/norm;
		double angle = Math.Atan2(cross,dot);
		double tx = ax - (dot*bx - cross*by)/norm, ty = ay - (cross*bx + dot*by)/norm;
		if (!double.IsFinite(scale+angle+tx+ty) || scale < .01-1e-12 || scale > 100+1e-12) return false;
		result = new(tx,ty,Math.Clamp(scale,.01,100),Math.Abs(angle)<1e-12 ? 0 : angle);
		return true;
	}
}
