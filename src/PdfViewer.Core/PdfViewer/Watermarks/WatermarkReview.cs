// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Reader = PdfViewer.PdfPageInheritance.SnapshotReader;
using Ref = PdfViewer.PdfPageInheritance.SnapshotReader.Ref;
using Dict = System.Collections.Generic.Dictionary<string, string>;

namespace PdfViewer;

// Normalized, rotated CropBox coordinates, with the origin at the upper left.
public readonly record struct MarkBox(double X, double Y, double Width, double Height)
{
	public double Right => X + Width;
	public double Bottom => Y + Height;
	public double Area => Width * Height;
	public bool Valid => Width > 0 && Height > 0 && double.IsFinite(X + Y + Width + Height);
	public double Intersection(MarkBox b) => Math.Max(0, Math.Min(Right, b.Right) - Math.Max(X, b.X)) *
		Math.Max(0, Math.Min(Bottom, b.Bottom) - Math.Max(Y, b.Y));
	public MarkBox Union(MarkBox b) => !Valid ? b : !b.Valid ? this : new(Math.Min(X, b.X), Math.Min(Y, b.Y),
		Math.Max(Right, b.Right) - Math.Min(X, b.X), Math.Max(Bottom, b.Bottom) - Math.Min(Y, b.Y));
}

public enum MarkKind { Form, Image, Vector, Annotation, Link, Protected, HiddenUrl, MarginText, Removed }
public enum MarkDisposition { None, Removed, Kept, Suspected, RetainedLink, Unverified, Scan }
public enum MarkEvidence { Own, Standard, Artifact, Resource, Associated, Exact, Similar, Repeat, Unmarked,
	Header, Frame, Scan, Mixed, Content, Layer, Unsupported, Annotation, AmbiguousLink, Nested, Tiled, LayeredText, TaggedPath, CoveredUrl, MarginText, MarginLink, ReviewLink, RetainedLink, Limit }
public enum MarkConfidence { Explicit, Possible, Keep }

// Rules contain visual/content features only. Never transfer a PDF reference or a byte range.
public sealed record MarkRule(MarkKind Kind, string Fingerprint, string Shape, MarkBox Bounds, double Aspect,
	double Opacity, int Rotation, double Order, bool HasLink, ulong Visual, bool HasVisual)
{
	internal string? TileKey {get;init;}
	public bool IsTile => TileKey!=null;
}
public sealed record MarkItem(string Id, int Page, MarkBox Bounds, MarkKind Kind, MarkEvidence Reason,
	MarkConfidence Confidence, bool CanRemove, MarkRule? Rule, string? Parent = null, string? Detail = null)
{
	public MarkDisposition Disposition {get;internal init;}
	public bool DefaultSelected => Rule?.IsTile!=true && Kind is not (MarkKind.MarginText or MarkKind.Link) && CanRemove && Confidence == MarkConfidence.Explicit;
	internal string? TextGroup {get;init;}
	public string Group => Disposition+"/"+(Rule?.TileKey ?? TextGroup ?? $"{Kind}/{Reason}/{Confidence}/{(Kind == MarkKind.Link || Reason == MarkEvidence.TaggedPath ? Detail : Rule?.Fingerprint)}");
}

public sealed class MarkPlan
{
	internal sealed record Entry(MarkItem Item, int Start, int End, int Annot, string[] Names, bool Transparency, bool CloseState=false)
	{
		internal string? Hotspot {get;init;}
	}
	internal readonly IReadOnlyDictionary<string, Entry> Index;
	internal readonly WatermarkReview Owner;
	internal MarkBox? SelectionBox {get;init;}
	internal bool SampleOnly {get;init;}
	internal IReadOnlyList<Entry> SampleLinks {get;init;}=[];
	internal (string Hash,string[] Ids)? VerifiedOutput;
	internal MarkPlan? Fresh {get;init;}
	public (WatermarkReview Review,MarkPlan Plan) ContinueReview() =>
		ReadOnlyResult && Fresh!=null ? (Owner,Fresh) : throw new InvalidOperationException();
	public bool ReadOnlyResult {get;internal init;}
	public RenderedBitmap ResultPage(int page,int size,CancellationToken token=default) =>
		ReadOnlyResult ? Owner.Preview(page,size,token:token) : throw new InvalidOperationException();
	public IReadOnlyList<MarkItem> Items { get; }
	public int PageCount => Owner.PageCount;
	internal MarkPlan(WatermarkReview owner, List<Entry> entries)
	{
		Owner = owner;
		Index = new ReadOnlyDictionary<string, Entry>(entries.ToDictionary(e => e.Item.Id));
		Items = Array.AsReadOnly(entries.Select(e => e.Item).ToArray());
	}
	public static void SyncLinks(IEnumerable<MarkItem> items,HashSet<string> selected,bool enabled,ISet<string>? changedParents=null)
	{
		foreach(var item in items)
		{
			if(item.Kind!=MarkKind.Link)continue;
			if(!enabled || !item.CanRemove || item.Parent==null || !selected.Contains(item.Parent))
				selected.Remove(item.Id);
			else if(item.Reason!=MarkEvidence.ReviewLink && (changedParents==null || changedParents.Contains(item.Parent)))
				selected.Add(item.Id);
		}
	}

	public string[] Select(IEnumerable<string> selected, IEnumerable<int>? pages = null)
	{
		var filter = pages?.ToHashSet();
		var ids = selected.ToHashSet(StringComparer.Ordinal);
		if (ids.Any(id => !Index.TryGetValue(id, out var entry) || !entry.Item.CanRemove))
			throw new InvalidOperationException("Selection changed. Review again.");
		return Items.Where(x => ids.Contains(x.Id) && (filter == null || filter.Contains(x.Page)) &&
			(x.Parent == null || ids.Contains(x.Parent))).Select(x => x.Id).ToArray();
	}
}

public sealed partial class WatermarkReview
{
	private readonly byte[] bytes;
	private readonly Reader reader;
	private readonly Ref[] pages;
	private readonly (PdfPageBox Box, int Rotation)[] geometry;
	private const int MaxPageBytes = 64 * 1024 * 1024;
	private const int MaxItems = 50000;
	public int PageCount => pages.Length;
	public string Hash { get; }
	public byte[] Snapshot() => (byte[])bytes.Clone();

	// Caller holds PdfiumGate for capture, image sampling, rendering and commit.
	public static WatermarkReview Capture(PdfDocument source, CancellationToken token = default)
	{
		token.ThrowIfCancellationRequested();
		if (source.HasSignatures || !source.AllowsEditRecovery || !PdfTextUrlWatermark.CanModifyPageContent(source))
			throw new UnauthorizedAccessException("Signed or restricted PDF.");
		return new WatermarkReview(Save(source), source, token);
	}

	private static byte[] Save(PdfDocument doc)
	{
		using var output = new PdfSnapshotStream();
		if (!PdfiumSave.SaveTo(doc.DocPtr, output).ok) throw Invalid();
		return output.Finish();
	}

	private WatermarkReview(byte[] pdf, PdfDocument source, CancellationToken token)
		: this(pdf, source.GetOriginalSha256(), Enumerable.Range(0, source.PageCount).Select(i =>
		{
			token.ThrowIfCancellationRequested();
			return (source.GetVisibleBox(i), source.GetPageRotation(i));
		}).ToArray(), token) { }

	internal WatermarkReview(byte[] pdf, string hash, (PdfPageBox Box,int Rotation)[] paper, CancellationToken token)
	{
		bytes = pdf;
		Hash = hash;
		reader = new Reader(pdf);
		pages = reader.PageSequence(paper.Length, token).Select(p => new Ref(p.Number, p.Generation)).ToArray();
		geometry = paper;
	}

	private static IOException Invalid() => new("Cannot isolate PDF drawing instructions safely.");
	private static string HashBytes(ReadOnlySpan<byte> value) => Convert.ToHexString(SHA256.HashData(value));
	private static string Digest(string value) => HashBytes(Encoding.Latin1.GetBytes(value));
	private static string Name(string value) => value.StartsWith('/') ? Reader.DecodeName(value[1..]) : "";
	private string Value(Dict dict, string key) => dict.TryGetValue(key, out var value) ? reader.Resolve(value) : "";
	private Dict Child(Dict dict, string key) => Value(dict, key) is string s && s.StartsWith("<<", StringComparison.Ordinal)
		? Reader.ParseDictionary(s) : new();
	private Dict Resources(Dict page)
	{
		for (int i = 0; i < 64; i++)
		{
			if (page.ContainsKey("Resources")) return Child(page, "Resources");
			if (!page.TryGetValue("Parent", out var parent)) return new();
			page = reader.Dictionary(reader.Reference(parent));
		}
		throw Invalid();
	}
	private float[] Numbers(Dict dict, string key, int count)
	{
		if (!dict.TryGetValue(key, out var raw)) return [];
		float[] values = reader.ArrayItems(raw).Take(count + 1).Select(v => Number(reader.Resolve(v))).ToArray();
		return values.Length == count ? values : throw Invalid();
	}
	private static float Number(string s) =>
		float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n) ? n : throw Invalid();
	private static string Text(string value)
	{
		if (value.Length < 2) return "";
		if (value[0] == '(') return value[1..^1].Replace("\\(", "(").Replace("\\)", ")").Replace("\\\\", "\\");
		if (value[0] == '<' && value[1] != '<')
		{
			try { return Encoding.Latin1.GetString(Convert.FromHexString(value[1..^1])); }
			catch (FormatException) { return ""; }
		}
		return Name(value);
	}

	private byte[] ReadStream(Ref reference, bool allowRaw = false)
	{
		var data = reader.StreamBytes(reference, out Dict d);
		string filter = Value(d, "Filter");
		if (filter.StartsWith('[')) filter = string.Join(" ", reader.ArrayItems(filter));
		if (data.Length > MaxPageBytes) throw Invalid();
		if (filter.Length == 0) return data.ToArray();
		if (filter is not ("/FlateDecode" or "/Fl") || Value(d,"DecodeParms") is not ("" or "null" or "[null]"))
		{
			if (allowRaw) return data.ToArray();
			throw Invalid();
		}
		using var stream = new ZLibStream(new MemoryStream(data.ToArray(), false), CompressionMode.Decompress);
		using var output = new MemoryStream();
		byte[] buffer = new byte[32768];
		int n;
		while ((n = stream.Read(buffer)) > 0)
		{
			if (output.Length + n > MaxPageBytes) throw Invalid();
			output.Write(buffer, 0, n);
		}
		return output.ToArray();
	}

	private string Contents(Dict page)
	{
		if (!page.TryGetValue("Contents", out var value) || value == "null") return "";
		var refs = reader.Resolve(value).StartsWith('[') ? reader.References(value) : new[] { reader.Reference(value) };
		var s = new StringBuilder();
		foreach (var item in refs)
		{
			byte[] data = ReadStream(item);
			if (s.Length + data.Length > MaxPageBytes) throw Invalid();
			if (s.Length != 0) s.Append('\n');
			s.Append(Encoding.Latin1.GetString(data));
		}
		return s.ToString();
	}

	private MarkBox Box(int page, Matrix3x2 matrix, float x1, float y1, float x2, float y2)
	{
		var (b, rotation) = geometry[page];
		double l = 1, r = 0, t = 1, bot = 0;
		void Include(float x, float y)
		{
			var p = Vector2.Transform(new(x,y), matrix);
			var a = (p.X - b.Left) / b.Width;
			var v = (b.Top - p.Y) / b.Height;
			(a,v) = rotation switch { 1 => (1-v,a), 2 => (1-a,1-v), 3 => (v,1-a), _ => (a,v) };
			l=Math.Min(l,a); t=Math.Min(t,v); r=Math.Max(r,a); bot=Math.Max(bot,v);
		}
		Include(x1,y1); Include(x1,y2); Include(x2,y1); Include(x2,y2);
		l=Math.Clamp(l,0,1); r=Math.Clamp(r,0,1); t=Math.Clamp(t,0,1); bot=Math.Clamp(bot,0,1);
		return new(l,t,r-l,bot-t);
	}

	private static bool WaterName(string value) => value.Length <= 96 && value.EndsWith("Watermark", StringComparison.OrdinalIgnoreCase) &&
		!value.StartsWith("Not", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("Non", StringComparison.OrdinalIgnoreCase);
	private static bool ProtectedName(string text) => new[]{"stamp","signature","seal","logo","titleblock","header","footer","title_block","图框","图签","公章","签名","印章","页眉","页脚"}
		.Any(w => text.Contains(w,StringComparison.OrdinalIgnoreCase));

	private sealed record Feature(string Fingerprint, string Shape, ulong Visual = 0, bool HasVisual = false);
	private Feature ResourceFeature(Ref reference, int depth, HashSet<int> visiting, Dictionary<int,Feature> cache)
	{
		if (cache.TryGetValue(reference.Number,out var hit)) return hit;
		if (depth > 6 || !visiting.Add(reference.Number) || cache.Count > MaxItems) throw Invalid();
		var d = reader.Dictionary(reference);
		byte[] body = ReadStream(reference,true);
		string hash = HashBytes(body);
		if (Value(d,"Subtype") == "/Image")
		{
			string space = Value(d,"ColorSpace");
			string size = Value(d,"Width")+"x"+Value(d,"Height")+":"+Value(d,"BitsPerComponent")+":"+space;
			if (d.TryGetValue("SMask", out var mask) && reader.TryReference(mask,out var mr))
				hash += ResourceFeature(mr,depth+1,visiting,cache).Fingerprint;
			hit = new(Digest(size+hash), size);
		}
		else
		{
			// Include child artwork. Never infer content identity from object numbers.
			var parts = new StringBuilder(hash);
			foreach (var kv in Child(Child(d,"Resources"),"XObject").OrderBy(x=>x.Key,StringComparer.Ordinal))
				parts.Append(kv.Key).Append(ResourceFeature(reader.Reference(kv.Value),depth+1,visiting,cache).Fingerprint);
			string shape = body.Length > 1_000_000 ? hash : Digest(new string(Encoding.Latin1.GetString(body)
				.Where(c=>char.IsAsciiLetter(c) || c=='*').ToArray()));
			hit = new(Digest(parts.ToString()),shape);
		}
		visiting.Remove(reference.Number);
		return cache[reference.Number] = hit;
	}
}
