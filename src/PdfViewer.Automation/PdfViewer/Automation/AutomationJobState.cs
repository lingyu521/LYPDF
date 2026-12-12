namespace PdfViewer.Automation;

public enum AutomationJobState
{
	Queued,
	Running,
	CancelRequested,
	Completed,
	Failed,
	Cancelled,
	UnknownAfterCrash
}
