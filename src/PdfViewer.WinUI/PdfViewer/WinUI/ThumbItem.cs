using System.ComponentModel;
using Microsoft.UI.Xaml.Media.Imaging;

namespace PdfViewer.WinUI;

public sealed class ThumbItem : INotifyPropertyChanged
{
	private WriteableBitmap? _image;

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
				Notify("Image");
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
