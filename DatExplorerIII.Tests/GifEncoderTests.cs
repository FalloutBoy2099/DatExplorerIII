namespace DatExplorerIII.Tests
{
	using System;
	using System.IO;
	using System.Linq;
	using System.Windows.Media.Imaging;
	using DatExplorerIII.Models.Graphics;
	using DatExplorerIII.Services.Media;
	using Xunit;

	/// <summary>The GIF files the program writes (the decoders of Windows read them back).</summary>
	public sealed class GifEncoderTests
	{
		/// <summary>A picture of a few colors, whose pixels are transparent where asked.</summary>
		private static PixelImage Frame(Int32 width, Int32 height, Int32 seed, Int32 colors, Boolean holes)
		{
			Random random = new(seed);
			Byte[][] palette = Enumerable.Range(0, colors).Select(_ => new Byte[] { (Byte)random.Next(256), (Byte)random.Next(256), (Byte)random.Next(256) }).ToArray();
			Byte[] pixels = new Byte[width * height * 4];
			for (Int32 y = 0; y < height; y++)
			{
				for (Int32 x = 0; x < width; x++)
				{
					Int32 i = ((y * width) + x) * 4;
					Byte[] color = palette[((x / 5) + (y / 3) + random.Next(2)) % colors];
					pixels[i] = color[2];
					pixels[i + 1] = color[1];
					pixels[i + 2] = color[0];
					pixels[i + 3] = holes && (x + y) % 7 == 0 ? (Byte)0 : (Byte)255;
				}
			}

			return new PixelImage(width, height, pixels);
		}

		private static BitmapSource Read(Byte[] gif, Int32 frame)
		{
			using MemoryStream stream = new(gif);
			GifBitmapDecoder decoder = new(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
			return new FormatConvertedBitmap(decoder.Frames[frame], System.Windows.Media.PixelFormats.Bgra32, null, 0);
		}

		private static Byte[] Pixels(BitmapSource source)
		{
			Byte[] pixels = new Byte[source.PixelWidth * source.PixelHeight * 4];
			source.CopyPixels(pixels, source.PixelWidth * 4, 0);
			return pixels;
		}

		[Fact]
		public void Gif_KeepsTheFramesTheirColorsAndTheirTransparency()
		{
			PixelImage[] frames = [Frame(40, 30, 1, 6, true), Frame(40, 30, 2, 6, true), Frame(40, 30, 3, 6, true)];
			Byte[] gif = GifEncoder.Encode(frames, [100, 50, 230], 0);

			Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(gif, 0, 6));
			using (MemoryStream stream = new(gif))
			{
				Assert.Equal(3, new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.Count);
			}

			// The first frame has no more than 255 colors: it comes back the same, the holes still clear.
			Byte[] back = Pixels(Read(gif, 0));
			for (Int32 i = 0; i < frames[0].Pixels.Length; i += 4)
			{
				if (frames[0].Pixels[i + 3] == 0)
				{
					Assert.Equal(0, back[i + 3]);
				}
				else
				{
					Assert.Equal(frames[0].Pixels[i], back[i]);
					Assert.Equal(frames[0].Pixels[i + 1], back[i + 1]);
					Assert.Equal(frames[0].Pixels[i + 2], back[i + 2]);
					Assert.Equal(255, back[i + 3]);
				}
			}
		}

		[Fact]
		public void Gif_TellsTheNumberOfRepeats_AsViewersCountThem()
		{
			PixelImage[] frames = [Frame(8, 8, 1, 2, false), Frame(8, 8, 2, 2, false)];
			Byte[] pattern = "NETSCAPE2.0"u8.ToArray();

			// For ever: 0. Three plays: the first one and two repeats. Once: no extension at all (a GIF plays once by itself).
			Byte[] forEver = GifEncoder.Encode(frames, [30, 30], 0);
			Byte[] thrice = GifEncoder.Encode(frames, [30, 30], 3);
			Byte[] once = GifEncoder.Encode(frames, [30, 30], 1);
			// After the name: the size of the block (3), its type (1), then the count on two bytes.
			Int32 at = IndexOf(thrice, pattern) + 11 + 2;
			Assert.Equal(2, thrice[at] | (thrice[at + 1] << 8));
			at = IndexOf(forEver, pattern) + 11 + 2;
			Assert.Equal(0, forEver[at] | (forEver[at + 1] << 8));
			Assert.Equal(-1, IndexOf(once, pattern));
		}

		[Fact]
		public void Gif_ReducesAPictureOfManyColors()
		{
			// Noise has thousands of colors: the palette is cut down, and the picture is still there with its size.
			PixelImage noise = Frame(150, 120, 5, 4000, false);
			Byte[] gif = GifEncoder.Encode([noise, noise], [40, 40]);
			BitmapSource back = Read(gif, 1);
			Assert.Equal(150, back.PixelWidth);
			Assert.Equal(120, back.PixelHeight);
		}

		[Fact]
		public void Gif_ReducedColorsStayCloseToTheOriginal()
		{
			// A smooth gradient has thousands of colors: the palette is cut down, and the picture is still close to the original.
			Byte[] pixels = new Byte[64 * 64 * 4];
			for (Int32 y = 0; y < 64; y++)
			{
				for (Int32 x = 0; x < 64; x++)
				{
					Int32 i = ((y * 64) + x) * 4;
					pixels[i] = (Byte)(x * 4);
					pixels[i + 1] = (Byte)(y * 4);
					pixels[i + 2] = (Byte)((x + y) * 2);
					pixels[i + 3] = 255;
				}
			}

			Byte[] back = Pixels(Read(GifEncoder.Encode([new PixelImage(64, 64, pixels)], [100]), 0));
			Int32 worst = 0;
			for (Int32 i = 0; i < pixels.Length; i += 4)
			{
				for (Int32 c = 0; c < 3; c++)
				{
					worst = Math.Max(worst, Math.Abs(pixels[i + c] - back[i + c]));
				}
			}

			Assert.InRange(worst, 0, 40);
		}

		[Fact]
		public void Gif_RefusesPicturesThatDoNotFitTogether()
		{
			Assert.Throws<ArgumentException>(() => GifEncoder.Encode([], []));
			Assert.Throws<ArgumentException>(() => GifEncoder.Encode([Frame(4, 4, 1, 2, false), Frame(5, 4, 1, 2, false)], [10, 10]));
		}

		private static Int32 IndexOf(Byte[] data, Byte[] pattern)
		{
			for (Int32 i = 0; i + pattern.Length <= data.Length; i++)
			{
				if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern))
					return i;
			}

			return -1;
		}
	}
}
