using System.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace PdfViewer.WinUI;

public sealed class ThumbItem : INotifyPropertyChanged
{
	private WriteableBitmap? _image;
	private ImageSource? _preview;
	internal bool PreviewPending { get; set; }

	// Only Image holds the definitive page raster. The temporary view is
	// displayed immediately but cannot satisfy a render or cache lookup.
	public ImageSource? DisplayImage => _image ?? _preview;

	internal ImageSource? Preview
	{
		set
		{
			if (_image == null && _preview != value)
			{
				_preview = value;
				Notify(nameof(DisplayImage));
			}
		}
	}

	private double _width = 200.0;

	private double _height = 260.0;

	public WriteableBitmap? Image
	{
		get
		{
			return _image;
		}
		set
		{
			if ((object)_image != value)
			{
				_image = value;
				_preview = null;
				Notify(nameof(Image));
				Notify(nameof(DisplayImage));
			}
		}
	}

	public double DisplayWidth
	{
		get
		{
			return _width;
		}
		set
		{
			if (_width != value)
			{
				_width = value;
				Notify("DisplayWidth");
			}
		}
	}

	public double DisplayHeight
	{
		get
		{
			return _height;
		}
		set
		{
			if (_height != value)
			{
				_height = value;
				Notify("DisplayHeight");
			}
		}
	}

	public int RenderVersion { get; set; } = -1;

	public string Label { get; set; } = "";

	public int Page { get; set; }

	public event PropertyChangedEventHandler? PropertyChanged;

	private void Notify(string name)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
	}
}
