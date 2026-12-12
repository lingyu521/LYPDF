using System;
using System.Text.Json.Serialization;

namespace PdfViewer;

public readonly struct PdfPoint : IEquatable<PdfPoint>
{
	[JsonInclude]
	public readonly double X;

	[JsonInclude]
	public readonly double Y;

	[JsonConstructor]
	public PdfPoint(double x, double y)
	{
		X = x;
		Y = y;
	}

	public PdfPoint Offset(double dx, double dy)
	{
		return new PdfPoint(X + dx, Y + dy);
	}

	public bool Equals(PdfPoint other)
	{
		if (X.Equals(other.X))
		{
			return Y.Equals(other.Y);
		}
		return false;
	}

	public override bool Equals(object? obj)
	{
		if (obj is PdfPoint other)
		{
			return Equals(other);
		}
		return false;
	}

	public override int GetHashCode()
	{
		return HashCode.Combine(X, Y);
	}

	public override string ToString()
	{
		return $"({X:0.###}, {Y:0.###})";
	}
}
