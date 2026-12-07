using System;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Ocr;

public interface IOcrEngine : IDisposable
{
	Task<OcrResult> RecognizeAsync(OcrBitmap bitmap, OcrQuality quality, CancellationToken cancellation);
}
