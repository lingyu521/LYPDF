namespace PdfViewer.Services.Drawings;

public sealed record DrawingRegistrationEvidence(PdfPoint ExpectedCorner, PdfPoint? DetectedCorner, double[] HorizontalGridMm, double[] VerticalGridMm);
