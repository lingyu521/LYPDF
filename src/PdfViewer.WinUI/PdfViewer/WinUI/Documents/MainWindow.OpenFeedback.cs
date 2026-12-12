using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private DispatcherQueueTimer? _pdfLoadingDelay;

	private bool IsPdfLoading =>
		!_shutdownRequested && (_pendingOpenRequests > 0 || _viewSession is { WaitingForFirstPage: true });

	private void UpdatePdfLoadingNotice()
	{
		if (!IsPdfLoading)
		{
			_pdfLoadingDelay?.Stop();
			PdfLoadingRing.IsActive = false;
			PdfLoadingNotice.Visibility = Visibility.Collapsed;
			return;
		}

		if (PdfLoadingNotice.Visibility == Visibility.Visible || _pdfLoadingDelay?.IsRunning == true)
			return;

		if (_pdfLoadingDelay == null)
		{
			_pdfLoadingDelay = DispatcherQueue.CreateTimer();
			_pdfLoadingDelay.Interval = TimeSpan.FromMilliseconds(200);
			_pdfLoadingDelay.IsRepeating = false;
			_pdfLoadingDelay.Tick += (_, _) =>
			{
				if (!IsPdfLoading)
					return;

				PdfLoadingNotice.Visibility = Visibility.Visible;
				PdfLoadingRing.IsActive = true;
				if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
				{
					FrameworkElementAutomationPeer.CreatePeerForElement(PdfLoadingText)?
						.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
				}
			};
		}
		_pdfLoadingDelay.Start();
	}

	private void FinishInitialPdfView(PdfDocument document)
	{
		if (_viewSession is { WaitingForFirstPage: true } session && session.Doc == document)
		{
			session.WaitingForFirstPage = false;
			UpdatePdfLoadingNotice();
		}
	}
}
