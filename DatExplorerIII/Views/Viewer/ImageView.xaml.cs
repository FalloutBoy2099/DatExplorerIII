namespace DatExplorerIII.Views.Viewer
{
	using System;
	using System.IO;
	using System.Runtime.InteropServices;
	using System.Windows;
	using System.Windows.Controls;
	using System.Windows.Input;
	using System.Windows.Media;
	using System.Windows.Media.Imaging;
	using Microsoft.Win32;
	using Models.Graphics;
	using Services.Interface;
	using ViewModels.Viewer;

	/// <summary>
	/// A picture: the wheel of the mouse magnifies it, the button of the wheel shows it at its real size, and the picture shown
	/// can be saved as a PNG or copied.
	/// </summary>
	public partial class ImageView : UserControl
	{
		public ImageView()
		{
			InitializeComponent();
		}

		private void OnImageWheel(Object sender, MouseWheelEventArgs e)
		{
			if (((FrameworkElement)sender).DataContext is ImageViewerViewModel image && e.Delta != 0)
			{
				image.Wheel(e.Delta);
				e.Handled = true;
			}
		}

		private void OnImageMouseDown(Object sender, MouseButtonEventArgs e)
		{
			if (e.ChangedButton == MouseButton.Middle && ((FrameworkElement)sender).DataContext is ImageViewerViewModel image)
			{
				image.ActualSize();
				e.Handled = true;
			}
		}

		private void OnSavePng(Object sender, RoutedEventArgs e)
		{
			if (DataContext is not ImageViewerViewModel { Picture: { } picture })
				return;

			SaveFileDialog dialog = new()
			{
				Title = Loc.Get("Str.ViewerSavePng"),
				Filter = Loc.Get("Str.ViewerPngFilter"),
				DefaultExt = ".png",
				AddExtension = true,
				OverwritePrompt = true,
			};

			if (dialog.ShowDialog(Window.GetWindow(this)) != true)
				return;

			try
			{
				PngBitmapEncoder encoder = new();
				encoder.Frames.Add(BitmapFrame.Create(ToBitmap(picture)));
				using FileStream stream = File.Create(dialog.FileName);
				encoder.Save(stream);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				MessageBox.Show(Window.GetWindow(this), exception.Message, Loc.Get("Str.ViewerSavePng"), MessageBoxButton.OK, MessageBoxImage.Error);
			}
		}

		private void OnCopyImage(Object sender, RoutedEventArgs e)
		{
			if (DataContext is not ImageViewerViewModel { Picture: { } picture })
				return;

			try
			{
				Clipboard.SetImage(ToBitmap(picture));
			}
			catch (ExternalException)
			{
				// Another program holds the clipboard: nothing to do, the user can try again.
			}
		}

		private static BitmapSource ToBitmap(PixelImage picture)
		{
			BitmapSource bitmap = BitmapSource.Create(picture.Width, picture.Height, 96, 96, PixelFormats.Bgra32, null, picture.Pixels, picture.Width * 4);
			bitmap.Freeze();
			return bitmap;
		}
	}
}
