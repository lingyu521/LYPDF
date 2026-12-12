using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Cad;

public static class CadLayout
{
	public static int[] Validate(CadExportOptions options, int pageCount)
	{
		ArgumentNullException.ThrowIfNull(options, "options");
		if (pageCount < 1)
		{
			throw new ArgumentOutOfRangeException("pageCount");
		}
		if (!Enum.IsDefined(options.Format) || !Enum.IsDefined(options.Version) || !Enum.IsDefined(options.Arrangement))
		{
			throw new ArgumentException("Invalid CAD export enum value.", "options");
		}
		if (!double.IsFinite(options.Scale) || options.Scale < 1E-06 || options.Scale > 1000000.0)
		{
			throw new ArgumentOutOfRangeException("Scale", "Scale must be between 0.000001 and 1000000.");
		}
		if (!double.IsFinite(options.PageGapMm) || options.PageGapMm < 0.0 || options.PageGapMm > 100000.0)
		{
			throw new ArgumentOutOfRangeException("PageGapMm");
		}
		if (options.Columns < 0 || options.Columns > 10000)
		{
			throw new ArgumentOutOfRangeException("Columns");
		}
		if (options.MaxEntities < 1 || options.MaxEntities > 5000000)
		{
			throw new ArgumentOutOfRangeException("MaxEntities");
		}
		if (options.MaxImageBytes < 1 || options.MaxImageBytes > 1073741824)
		{
			throw new ArgumentOutOfRangeException("MaxImageBytes");
		}
		int[] array = ((options.Pages == null) ? Enumerable.Range(0, pageCount).ToArray() : ((int[])options.Pages.Clone()));
		int num = array.Length;
		bool flag = ((num > 10000 || num == 0));
		if (flag || array.Any((int p) => p < 0 || p >= pageCount))
		{
			throw new ArgumentException("Select 1–10000 valid PDF pages.", "Pages");
		}
		if (array.Distinct().Count() != array.Length)
		{
			throw new ArgumentException("Duplicate pages are not allowed.", "Pages");
		}
		return array;
	}

	public static IReadOnlyList<CadPagePlacement> Arrange(CadScene scene, CadExportOptions options)
	{
		ArgumentNullException.ThrowIfNull(scene, "scene");
		if (scene.Pages.Count == 0)
		{
			return Array.Empty<CadPagePlacement>();
		}
		Validate(options with
		{
			Pages = null
		}, scene.Pages.Count);
		int num = options.Arrangement switch
		{
			CadArrangement.Horizontal => scene.Pages.Count, 
			CadArrangement.Vertical => 1, 
			_ => (options.Columns > 0) ? Math.Min(options.Columns, scene.Pages.Count) : ((int)Math.Ceiling(Math.Sqrt(scene.Pages.Count))), 
		};
		double num2 = options.PageGapMm * options.Scale;
		double[] array = new double[num];
		double[] array2 = new double[(scene.Pages.Count + num - 1) / num];
		for (int i = 0; i < scene.Pages.Count; i++)
		{
			CadPage cadPage = scene.Pages[i];
			if (!double.IsFinite(cadPage.WidthMm) || !double.IsFinite(cadPage.HeightMm) || cadPage.WidthMm <= 0.0 || cadPage.HeightMm <= 0.0)
			{
				throw new ArgumentException("Invalid visible page dimensions.", "scene");
			}
			array[i % num] = Math.Max(array[i % num], cadPage.WidthMm * options.Scale);
			array2[i / num] = Math.Max(array2[i / num], cadPage.HeightMm * options.Scale);
		}
		double num3 = array.Sum() + num2 * (double)(num - 1);
		double num4 = array2.Sum() + num2 * (double)(array2.Length - 1);
		if (!double.IsFinite(num3) || !double.IsFinite(num4) || Math.Max(num3, num4) > 1000000000000.0)
		{
			throw new ArgumentException("CAD model extents exceed the supported range.", "options");
		}
		List<CadPagePlacement> list = new List<CadPagePlacement>(scene.Pages.Count);
		double num5 = num4;
		for (int j = 0; j < array2.Length; j++)
		{
			double num6 = 0.0;
			for (int k = 0; k < num; k++)
			{
				int num7 = j * num + k;
				if (num7 >= scene.Pages.Count)
				{
					break;
				}
				CadPage cadPage2 = scene.Pages[num7];
				double width = cadPage2.WidthMm * options.Scale;
				double num8 = cadPage2.HeightMm * options.Scale;
				list.Add(new CadPagePlacement(num7, num6, num5 - num8, width, num8));
				num6 += array[k] + num2;
			}
			num5 -= array2[j] + num2;
		}
		return list;
	}
}
