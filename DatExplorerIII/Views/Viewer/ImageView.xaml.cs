namespace DatExplorerIII.Views.Viewer
{
	using System;
	using System.IO;
	using System.Linq;
	using System.Threading.Tasks;
	using System.Runtime.InteropServices;
	using System.Windows;
	using System.Windows.Controls;
	using System.Windows.Input;
	using System.Windows.Media;
	using System.Windows.Media.Imaging;
	using Microsoft.Win32;
	using Models.Graphics;
	using Services.Interface;
	using Services.Media;
	using ViewModels.Viewer;

	/// <summary>
	/// A picture: the wheel of the mouse magnifies it, the button of the wheel shows it at its real size, and the picture shown
	/// can be saved as a PNG or copied.
	/// </summary>
	public partial class ImageView : UserControl
	{
		private Int32 _activeWrites;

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

		private async void OnSavePng(Object sender, RoutedEventArgs e)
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

			String path = dialog.FileName;
			await WriteAsync(Loc.Get("Str.ViewerSavePng"), () => File.WriteAllBytes(path, PngEncoder.Encode(picture)));
		}

		/// <summary>Saves the animation that is shown as a GIF file.</summary>
		private async void OnSaveGif(Object sender, RoutedEventArgs e)
		{
			if (DataContext is not ImageViewerViewModel image || image.GetAnimation() is not { } animation)
				return;

			SaveFileDialog dialog = new()
			{
				Title = Loc.Get("Str.ViewerSaveGif"),
				Filter = Loc.Get("Str.ViewerGifFilter"),
				DefaultExt = ".gif",
				AddExtension = true,
				OverwritePrompt = true,
			};

			if (dialog.ShowDialog(Window.GetWindow(this)) != true)
				return;

			String path = dialog.FileName;
			await WriteAsync(Loc.Get("Str.ViewerSaveGif"), () => File.WriteAllBytes(path, GifEncoder.Encode(animation.Frames, animation.Durations, animation.LoopCount)));
		}

		/// <summary>Saves each picture of the animation that is shown as a PNG file: the name chosen, with the number of the picture (name_001.png).</summary>
		private async void OnSaveFrames(Object sender, RoutedEventArgs e)
		{
			if (DataContext is not ImageViewerViewModel image || image.GetAnimation() is not { } animation)
				return;

			String title = Loc.Get("Str.ViewerSaveFrames");
			SaveFileDialog dialog = new()
			{
				Title = title,
				Filter = Loc.Get("Str.ViewerPngFilter"),
				DefaultExt = ".png",
				AddExtension = true,
				// The dialog only knows the name that was typed: the files that would be replaced are asked about below.
				OverwritePrompt = false,
			};

			if (dialog.ShowDialog(Window.GetWindow(this)) != true)
				return;

			String folder = Path.GetDirectoryName(dialog.FileName) ?? String.Empty;
			String name = Path.GetFileNameWithoutExtension(dialog.FileName);
			Int32 digits = Math.Max(3, animation.Frames.Count.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
			String[] targets = Enumerable.Range(1, animation.Frames.Count)
				.Select(number => Path.Combine(folder, $"{name}_{number.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(digits, '0')}.png"))
				.ToArray();

			Int32 existing = targets.Count(File.Exists);
			if (existing > 0 && MessageBox.Show(Window.GetWindow(this), Loc.Format("Str.ViewerFramesOverwrite", existing), title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
				return;

			await WriteAsync(title, () =>
			{
				for (Int32 i = 0; i < targets.Length; i++)
				{
					File.WriteAllBytes(targets[i], PngEncoder.Encode(animation.Frames[i]));
				}
			});
		}

		/// <summary>
		/// Does the work of writing a file (the encoding of a picture can take seconds) away from the thread of the interface, with the
		/// wait cursor, and tells the user when the disk refuses.
		/// </summary>
		private async Task WriteAsync(String title, Action write)
		{
			Window? owner = Window.GetWindow(this);
			if (_activeWrites++ == 0)
				Mouse.OverrideCursor = Cursors.Wait;
			try
			{
				await Task.Run(write);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
			{
				if (owner is { IsLoaded: true })
					MessageBox.Show(owner, exception.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
				else
					MessageBox.Show(exception.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
			}
			finally
			{
				if (--_activeWrites == 0)
					Mouse.OverrideCursor = null;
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
