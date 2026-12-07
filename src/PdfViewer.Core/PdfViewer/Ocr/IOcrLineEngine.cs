using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Ocr;

public interface IOcrLineEngine
{
	Task<OcrResult> RecognizeLineAsync(OcrBitmap bitmap, CancellationToken cancellation);
}
