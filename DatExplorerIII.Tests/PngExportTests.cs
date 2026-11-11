namespace DatExplorerIII.Tests
{
	using System;
	using System.Buffers.Binary;
	using System.IO;
	using System.Linq;
	using DatExplorerIII.Models.Graphics;
	using DatExplorerIII.Services.Media;
	using Xunit;

	/// <summary>The PNG files the program writes.</summary>
	public sealed class PngExportTests
	{
		private static PixelImage Gradient(Int32 width, Int32 height)
		{
			Byte[] pixels = new Byte[width * height * 4];
			for (Int32 y = 0; y < height; y++)
			{
				for (Int32 x = 0; x < width; x++)
				{
					Int32 i = ((y * width) + x) * 4;
					pixels[i] = (Byte)(x * 7);
					pixels[i + 1] = (Byte)(y * 11);
					pixels[i + 2] = (Byte)((x + y) * 3);
					pixels[i + 3] = (Byte)(255 - (x * 5));
				}
			}

			return new PixelImage(width, height, pixels);
		}

		[Fact]
		public void Png_HasTheSignatureAndTheSizeInItsHeader()
		{
			Byte[] png = PngEncoder.Encode(Gradient(37, 21));
			Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], png[..8]);
			Assert.Equal(37u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)));
			Assert.Equal(21u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20)));
			Assert.Equal("IEND", System.Text.Encoding.ASCII.GetString(png, png.Length - 8, 4));
		}

		[Fact]
		public void Png_IsReadBackIdentical()
		{
			// The decoders of Windows are the judge: the picture they read is the one that was written (alpha included).
			PixelImage original = Gradient(40, 30);
			PixelImage back = PictureDecoder.Decode(PngEncoder.Encode(original), ".png");
			Assert.Equal(original.Width, back.Width);
			Assert.Equal(original.Height, back.Height);
			Assert.True(original.Pixels.SequenceEqual(back.Pixels));
			Assert.Equal("PNG", PictureDecoder.Detect(PngEncoder.Encode(original))?.ToString());
		}

		[Fact]
		public void Png_HoldsASingleColorPicture()
		{
			PixelImage one = new(1, 1, [10, 20, 30, 255]);
			PixelImage back = PictureDecoder.Decode(PngEncoder.Encode(one), ".png");
			Assert.Equal([10, 20, 30, 255], back.Pixels);
		}
	}
}
