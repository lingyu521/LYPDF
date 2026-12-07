using System;

namespace PdfViewer.Ocr;

public readonly record struct OcrCacheKey(Guid Document, int ContentVersion, int Page, PdfRect Region, string Model, OcrQuality Quality, int Parameters = 1);
