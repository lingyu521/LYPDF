namespace PdfViewer.Automation;

public sealed record AutomationArtifact(string ArtifactId, string Name, string MediaType, long Length, string Sha256, string? Uri = null);
