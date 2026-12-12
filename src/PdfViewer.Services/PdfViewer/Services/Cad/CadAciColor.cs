using PdfViewer.Annotations;

namespace PdfViewer.Services.Cad;

internal static class CadAciColor
{
	internal static short NearestIndex(int? rgb)
	{
		bool flag;
		switch (rgb)
		{
		case null:
		case 0:
		case 16777215:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			return 7;
		}
		int num = (rgb.Value >> 16) & 0xFF;
		int num2 = (rgb.Value >> 8) & 0xFF;
		int num3 = rgb.Value & 0xFF;
		short result = 7;
		int num4 = int.MaxValue;
		for (short num5 = 1; num5 <= 255; num5++)
		{
			uint num6 = ((num5 == 7) ? 16777215u : AciPalette.GetRgb(num5));
			int num7 = num - (int)(num6 >> 16);
			int num8 = num2 - (int)((num6 >> 8) & 0xFF);
			int num9 = num3 - (int)(num6 & 0xFF);
			int num10 = num7 * num7 + num8 * num8 + num9 * num9;
			if (num10 < num4)
			{
				num4 = num10;
				result = num5;
			}
		}
		return result;
	}
}
