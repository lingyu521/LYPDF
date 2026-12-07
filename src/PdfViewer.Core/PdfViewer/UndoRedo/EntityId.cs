using System;

namespace PdfViewer.UndoRedo;

public readonly struct EntityId : IEquatable<EntityId>
{
	public EntityKind Kind { get; }

	public string? Nm { get; }

	public int ObjNum { get; }

	public int Gen { get; }

	private EntityId(EntityKind kind, string? nm, int objNum, int gen)
	{
		Kind = kind;
		Nm = nm;
		ObjNum = objNum;
		Gen = gen;
	}

	public static EntityId Annotation(string pdfNm)
	{
		return new EntityId(EntityKind.Annotation, pdfNm, 0, 0);
	}

	public static EntityId PdfObject(int objNum, int gen = 0)
	{
		return new EntityId(EntityKind.PdfObject, null, objNum, gen);
	}

	public bool Equals(EntityId other)
	{
		if (Kind == other.Kind)
		{
			if (Kind != EntityKind.Annotation)
			{
				if (ObjNum == other.ObjNum)
				{
					return Gen == other.Gen;
				}
				return false;
			}
			return Nm == other.Nm;
		}
		return false;
	}

	public override bool Equals(object? obj)
	{
		if (obj is EntityId other)
		{
			return Equals(other);
		}
		return false;
	}

	public override int GetHashCode()
	{
		if (Kind != EntityKind.Annotation)
		{
			return HashCode.Combine(Kind, ObjNum, Gen);
		}
		return HashCode.Combine(Kind, Nm);
	}

	public override string ToString()
	{
		if (Kind != EntityKind.Annotation)
		{
			return $"Obj:{ObjNum}.{Gen}";
		}
		return "Anno:" + Nm;
	}
}
