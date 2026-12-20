using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace PdfViewer.Annotations;

public static class RevuHatchSet
{
	public const string Title = "LYPDF Fill Patterns";

	/// <summary>Writes line-and-dot tiles for PDF display and editing compatibility tests.
	/// The BHX root name is a format identifier. Keep the pattern names stored in the PDF.</summary>
	public static (byte[] Data, int Omitted) Create(IEnumerable<AnnotSpec> annotations)
	{
		var variants = annotations.Where(BluebeamHatchInterop.Supports)
			.Select(BluebeamHatchInterop.DescribeCustom).OfType<BluebeamHatchInterop.CustomTile>()
			.ToLookup(tile => tile.Name, StringComparer.OrdinalIgnoreCase);
		var defaults = BluebeamHatchInterop.LypdfStyles
			.Select(style => BluebeamHatchInterop.DescribeCustom(new AnnotSpec { FillStyle = style }))
			.OfType<BluebeamHatchInterop.CustomTile>().Where(tile => !variants.Contains(tile.Name));
		var groups = defaults.Concat(variants.SelectMany(group => group))
			.GroupBy(tile => tile.Name, StringComparer.OrdinalIgnoreCase);
		var set = new XElement("BluebeamRevuHatchSet", new XAttribute("Version", 1),
			new XElement("Title", EncodeTitle()));
		int omitted = 0;
		foreach (var group in groups)
		{
			var tile = group.First();
			if (group.Any(other => other.Cell.Identity != tile.Cell.Identity) ||
				tile.Cell.Elements.Any(element => element is not (HatchLine or HatchCircle)))
			{
				omitted++;
				continue;
			}
			set.Add(new XElement("Hatch", new XAttribute("Name", tile.Name),
				new XElement("ScaleX", Number(tile.Width / 18.0)),
				new XElement("ScaleY", Number(tile.Height / 18.0)),
				new XElement("Size", "QuarterInch"),
				new XElement("LineWidth", Number(tile.Cell.LineWidth)),
				tile.Cell.Elements.Select(element => ConvertElement(tile, element))));
		}

		using var output = new MemoryStream();
		new XDocument(new XDeclaration("1.0", "utf-8", null), set).Save(output);
		return (output.ToArray(), omitted);
	}

	private static XElement ConvertElement(BluebeamHatchInterop.CustomTile tile, HatchElement element)
	{
		double Y(float y) => (tile.Height - y) / (double)tile.Height;
		if (element is HatchLine line)
		{
			return new XElement("Element", new XAttribute("Type", "Line"),
				new XAttribute("X1", Number(line.X1 / (double)tile.Width)), new XAttribute("Y1", Number(Y(line.Y1))),
				new XAttribute("X2", Number(line.X2 / (double)tile.Width)), new XAttribute("Y2", Number(Y(line.Y2))));
		}
		var dot = (HatchCircle)element;
		// Revu's BHX small dot has a fixed radius. The original radius remains
		// in the PDF tile for readers and LYPDF edits.
		return new XElement("Element", new XAttribute("Type", "Dot"), new XAttribute("Size", "Small"),
			new XAttribute("X", Number(dot.Cx / (double)tile.Width)), new XAttribute("Y", Number(Y(dot.Cy))));
	}

	private static string Number(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);

	private static string EncodeTitle()
	{
		using var output = new MemoryStream();
		using (var compressor = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
			compressor.Write(Encoding.UTF8.GetBytes(Title));
		return Convert.ToHexString(output.ToArray()).ToLowerInvariant();
	}
}
