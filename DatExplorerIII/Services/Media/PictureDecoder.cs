namespace DatExplorerIII.Services.Media
{
	using System;
	using System.IO;
	using System.Windows.Media;
	using System.Windows.Media.Imaging;
	using Formats.Graphics;
	using Models.Graphics;

	/// <summary>
	/// Reads the usual picture files into pictures made of pixels: PCX, TGA, QOI, DDS and WebP with the readers of the program, the others
	/// (PNG, BMP, JPEG, GIF, TIFF, ICO, JPEG XR) with the decoders of Windows. The format is
	/// recognized by the start of the file; the extension only tells the formats that have no signature (TGA).
	/// </summary>
	public static class PictureDecoder
	{
		/// <summary>The pictures larger than this (in pixels) are not decoded: they would take too much memory.</summary>
		private const Int64 MaxPixels = 100L * 1024 * 1024;

		private static ReadOnlySpan<Byte> Png => [0x89, 0x50, 0x4E, 0x47];

		private static ReadOnlySpan<Byte> Jpeg => [0xFF, 0xD8, 0xFF];

		private static ReadOnlySpan<Byte> Ico => [0, 0, 1, 0];

		private static ReadOnlySpan<Byte> JpegXr => [0x49, 0x49, 0xBC];

		/// <summary>
		/// The name of the format of a picture ("PNG", "DDS (DXT5)"...), or null when it is not one the program knows.
		/// </summary>
		/// <param name="extension">The extension of the file, with its dot: it settles the formats that have no signature.</param>
		public static String? Detect(ReadOnlySpan<Byte> data, String extension = "")
		{
			if (data.StartsWith(Png))
				return "PNG";

			if (data.StartsWith("BM"u8))
				return "BMP";

			if (data.StartsWith(Jpeg))
				return "JPEG";

			if (data.StartsWith("GIF8"u8))
				return "GIF";

			if (data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8))
				return "TIFF";

			if (data.StartsWith(Ico) && data.Length > 6)
				return "ICO";

			if (data.StartsWith(JpegXr))
				return "JPEG XR";

			if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
				return "WebP (" + WebPReader.Describe(data) + ")";

			if (QoiReader.IsQoi(data))
				return "QOI";

			if (DdsReader.IsDds(data))
				return "DDS (" + DdsReader.Describe(data) + ")";

			if (PcxReader.IsPcx(data))
				return "PCX";

			if (extension.Equals(".tga", StringComparison.OrdinalIgnoreCase) && TgaReader.IsTga(data))
				return "TGA";

			return null;
		}

		/// <summary>
		/// Decodes a picture (the first image of an animated GIF). Any thread can do it: the result is plain data.
		/// </summary>
		/// <param name="extension">The extension of the file, with its dot (it settles the formats that have no signature).</param>
		/// <exception cref="InvalidDataException">The data is not a picture that can be read.</exception>
		public static PixelImage Decode(Byte[] data, String extension = "")
		{
			String? format = Detect(data, extension);
			return format switch
			{
				"PCX" => PcxReader.Read(data),
				"TGA" => TgaReader.Read(data),
				"QOI" => QoiReader.Read(data),
								not null when format.StartsWith("DDS", StringComparison.Ordinal) => DdsReader.Read(data),
				not null when format.StartsWith("WebP", StringComparison.Ordinal) => WebPReader.Read(data),
				_ => DecodeWithWindows(data),
			};
		}

		private static PixelImage DecodeWithWindows(Byte[] data)
		{
			try
			{
				using MemoryStream stream = new(data);
				BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
				BitmapFrame frame = decoder.Frames[0];

				if ((Int64)frame.PixelWidth * frame.PixelHeight > MaxPixels)
					throw new InvalidDataException("The picture is too large.");

				BitmapSource source = frame.Format == PixelFormats.Bgra32 ? frame : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
				Byte[] pixels = new Byte[frame.PixelWidth * frame.PixelHeight * 4];
				source.CopyPixels(pixels, frame.PixelWidth * 4, 0);
				return new PixelImage(frame.PixelWidth, frame.PixelHeight, pixels);
			}
			catch (Exception exception) when (exception is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or IOException)
			{
				throw new InvalidDataException("This is not a picture that can be read.", exception);
			}
		}
	}
}
