using System;
using System.Globalization;

namespace PdfViewer;

internal sealed class InvariantCultureScope : IDisposable
{
	private readonly CultureInfo _previous = CultureInfo.CurrentCulture;

	private InvariantCultureScope()
	{
		CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
	}

	public static IDisposable Enter()
	{
		return new InvariantCultureScope();
	}

	public void Dispose()
	{
		CultureInfo.CurrentCulture = _previous;
	}
}
