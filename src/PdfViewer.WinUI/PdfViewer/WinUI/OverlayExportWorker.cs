using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

internal static class OverlayExportWorker
{
	internal static int Run(string manifest)
	{
		SetErrorMode(3u);
		OverlayExportJob job = JsonSerializer.Deserialize<OverlayExportJob>(File.ReadAllText(manifest));
		try
		{
			PdfDocument a = new PdfDocument(job.A);
			try
			{
				PdfDocument b = new PdfDocument(job.B);
				try
				{
					if (job.Dpi > 0)
					{
						OverlayRasterExport.Plan plan = default;
						AtomicFile.Write(job.Output, (Stream stream) =>
						{
							plan = OverlayRasterExport.Write(stream, a, job.PageA, b, job.PageB, job.Dpi, job.Rotation * 90, job.Align, job.Mode, job.ColorA, job.ColorB, job.ToleranceMm, (int done, int total) =>
							{
								if (job.Progress != null)
								{
									AtomicFile.Write(job.Progress, Encoding.UTF8.GetBytes($"{done}/{total}"));
								}
							});
						});
						File.WriteAllText(job.Result, $"OK dpi={job.Dpi} eff={job.Dpi} mode={job.Mode} {plan.Width}x{plan.Height} tiles={plan.Tiles} bytes={new FileInfo(job.Output).Length}");
						return 0;
					}
					(double, double) pageSize = a.GetPageSize(job.PageA);
					(double, double) pageSize2 = b.GetPageSize(job.PageB);
					double num = ((job.Align == OverlayCompositor.AlignMode.Fit) ? Math.Min(pageSize.Item1 / pageSize2.Item1, pageSize.Item2 / pageSize2.Item2) : 1.0);
					bool flag = job.Rotation % 2 != 0;
					double val;
					if (!flag)
					{
						(val, _) = pageSize;
					}
					else
					{
						val = pageSize.Item2;
					}
					double num2;
					if (!flag)
					{
						(num2, _) = pageSize2;
					}
					else
					{
						num2 = pageSize2.Item2;
					}
					double pageW = Math.Max(val, num2 * num);
					double val2;
					if (flag)
					{
						(val2, _) = pageSize;
					}
					else
					{
						val2 = pageSize.Item2;
					}
					double num3;
					if (flag)
					{
						(num3, _) = pageSize2;
					}
					else
					{
						num3 = pageSize2.Item2;
					}
					double pageH = Math.Max(val2, num3 * num);
					OverlayVectorExport.Result result = OverlayVectorExport.Export(job.Output, a.DocPtr, job.PageA, pageSize, b.DocPtr, job.PageB, pageSize2, Color(job.ColorA), Color(job.ColorB), pageW, pageH, job.Rotation, job.Align, job.Mode, job.ToleranceMm);
					string contents = (result.Ok ? UiText.LF($"OK · {job.Mode} · A {result.CountA} / B {result.CountB} 对象 · 套色 {result.Tinted} 对象 · {string.Join("；", result.Notes)}") : ("FAIL · " + result.Message));
					File.WriteAllText(job.Result, contents);
					return (!result.Ok) ? 1 : 0;
				}
				finally
				{
					if (b != null)
					{
						((IDisposable)b).Dispose();
					}
				}
			}
			finally
			{
				if (a != null)
				{
					((IDisposable)a).Dispose();
				}
			}
		}
		catch (Exception ex)
		{
			File.WriteAllText(job.Result, "FAIL · " + ex.Message);
			return 1;
		}
		static byte[] Color(uint c)
		{
			return new byte[3]
			{
				(byte)(c >> 16),
				(byte)(c >> 8),
				(byte)c
			};
		}
	}

	[DllImport("kernel32.dll")]
	private static extern uint SetErrorMode(uint mode);
}
