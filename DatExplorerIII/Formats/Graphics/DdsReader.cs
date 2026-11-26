namespace DatExplorerIII.Formats.Graphics
{
	using System;
	using System.Buffers.Binary;
	using System.IO;
	using System.Threading;
	using Models.Graphics;

	/// <summary>
	/// Reads the textures of DirectDraw Surface (.dds): the signature "DDS ", a header of 124 bytes (the size, the pixel format with its
	/// four character code or its masks of colors), optionally a header of DirectX 10, then the levels of the texture. Only the first
	/// level of the first face is read. The block compressions BC1 to BC5 (DXT1, DXT3, DXT5, ATI1, ATI2) and BC7, and the pictures with
	/// masks of colors (8, 16, 24 and 32 bits) are read; BC6H (high dynamic range) is not.
	/// </summary>
	public static class DdsReader
	{
		/// <summary>The pictures larger than this (in pixels) are not decoded: they would take too much memory.</summary>
		private const Int64 MaxPixels = 100L * 1024 * 1024;

		private const Int32 HeaderSize = 128;
		private const Int32 Dx10HeaderSize = 20;

		private enum Compression
		{
			None,
			Bc1,
			Bc2,
			Bc3,
			Bc4,
			Bc5,
			Bc7,
		}

		/// <summary>A number of the header as a whole number; a header that holds one that is too large is not a valid file.</summary>
		/// <exception cref="InvalidDataException">The number does not fit.</exception>
		private static Int32 ToInt(UInt32 value)
		{
			if (value > Int32.MaxValue)
				throw new InvalidDataException("The header of the texture holds a number that is impossible.");

			return (Int32)value;
		}

		/// <summary>True when the data starts like a DDS file.</summary>
		public static Boolean IsDds(ReadOnlySpan<Byte> data)
		{
			return data.Length >= HeaderSize && data.StartsWith("DDS "u8) && BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) == 124;
		}

		/// <summary>The way the pixels are stored ("DXT5", "BC5", "RGBA 32 bits"...), or an empty text when the data is not a DDS file.</summary>
		public static String Describe(ReadOnlySpan<Byte> data)
		{
			if (!IsDds(data))
				return String.Empty;

			return TryGetLayout(data, out Compression compression, out Int32 bits, out _, out _, out _, out _) ? DescribeLayout(compression, bits) : "?";
		}

		/// <exception cref="InvalidDataException">The data is not a valid DDS file, or its format is not read.</exception>
		public static PixelImage Read(Byte[] data, CancellationToken cancellationToken = default)
		{
			if (!IsDds(data))
				throw new InvalidDataException("This is not a DDS picture.");

			Int32 height = ToInt(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12)));
			Int32 width = ToInt(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16)));
			if (width <= 0 || height <= 0 || (Int64)width * height > MaxPixels)
				throw new InvalidDataException("The size of the picture is impossible.");

			if (!TryGetLayout(data, out Compression compression, out Int32 bits, out Int32 dataStart, out UInt32[] masks, out Boolean luminance, out Boolean alphaOnly))
				throw new InvalidDataException("The format of the texture is not read.");

			Byte[] pixels = new Byte[width * height * 4];
			if (compression == Compression.None)
				ReadMasked(data, dataStart, width, height, bits, masks, luminance, alphaOnly, pixels, cancellationToken);
			else
				ReadBlocks(data, dataStart, width, height, compression, pixels, cancellationToken);

			return new PixelImage(width, height, pixels);
		}

		private static String DescribeLayout(Compression compression, Int32 bits)
		{
			return compression switch
			{
				Compression.Bc1 => "DXT1 (BC1)",
				Compression.Bc2 => "DXT3 (BC2)",
				Compression.Bc3 => "DXT5 (BC3)",
				Compression.Bc4 => "ATI1 (BC4)",
				Compression.Bc5 => "ATI2 (BC5)",
				Compression.Bc7 => "BC7",
				_ => bits + " bits",
			};
		}

		private static Boolean TryGetLayout(ReadOnlySpan<Byte> data, out Compression compression, out Int32 bits, out Int32 dataStart, out UInt32[] masks, out Boolean luminance, out Boolean alphaOnly)
		{
			compression = Compression.None;
			bits = 0;
			dataStart = HeaderSize;
			masks = new UInt32[4];
			luminance = false;
			alphaOnly = false;

			UInt32 flags = BinaryPrimitives.ReadUInt32LittleEndian(data[80..]);
			UInt32 fourCc = BinaryPrimitives.ReadUInt32LittleEndian(data[84..]);
			UInt32 rawBits = BinaryPrimitives.ReadUInt32LittleEndian(data[88..]);
			for (Int32 i = 0; i < 4; i++)
			{
				masks[i] = BinaryPrimitives.ReadUInt32LittleEndian(data[(92 + (i * 4))..]);
			}

			if ((flags & 0x4) != 0)
			{
				// A four character code (the first character is the lowest byte).
				if (fourCc == 0x30315844)
				{
					// "DX10": the format is in the extra header.
					if (data.Length < HeaderSize + Dx10HeaderSize)
						return false;

					dataStart = HeaderSize + Dx10HeaderSize;
					UInt32 dxgi = BinaryPrimitives.ReadUInt32LittleEndian(data[HeaderSize..]);
					switch (dxgi)
					{
						case 71 or 72: compression = Compression.Bc1; return true;
						case 74 or 75: compression = Compression.Bc2; return true;
						case 77 or 78: compression = Compression.Bc3; return true;
						case 80 or 81: compression = Compression.Bc4; return true;
						case 83 or 84: compression = Compression.Bc5; return true;
						case 98 or 99: compression = Compression.Bc7; return true;
						case 28 or 29:
							bits = 32;
							masks = [0x000000FF, 0x0000FF00, 0x00FF0000, 0xFF000000];
							return true;
						case 87 or 91:
							bits = 32;
							masks = [0x00FF0000, 0x0000FF00, 0x000000FF, 0xFF000000];
							return true;
						case 88 or 93:
							bits = 32;
							masks = [0x00FF0000, 0x0000FF00, 0x000000FF, 0];
							return true;
						case 61:
							bits = 8;
							masks = [0xFF, 0, 0, 0];
							luminance = true;
							return true;
						default: return false;
					}
				}

				switch (fourCc)
				{
					case 0x31545844: compression = Compression.Bc1; return true; // DXT1
					case 0x32545844 or 0x33545844: compression = Compression.Bc2; return true; // DXT2, DXT3
					case 0x34545844 or 0x35545844: compression = Compression.Bc3; return true; // DXT4, DXT5
					case 0x31495441 or 0x55344342: compression = Compression.Bc4; return true; // ATI1, BC4U
					case 0x32495441 or 0x55354342: compression = Compression.Bc5; return true; // ATI2, BC5U
					default: return false;
				}
			}

			if (rawBits is not (8 or 16 or 24 or 32))
				return false;

			bits = (Int32)rawBits;

			luminance = (flags & 0x20000) != 0;
			alphaOnly = (flags & 0x2) != 0 && (flags & 0x40) == 0 && !luminance;
			return (flags & 0x40) != 0 || luminance || alphaOnly;
		}

		private static void ReadMasked(Byte[] data, Int32 start, Int32 width, Int32 height, Int32 bits, UInt32[] masks, Boolean luminance, Boolean alphaOnly, Byte[] pixels, CancellationToken token)
		{
			Int32 bytes = bits / 8;
			Int64 needed = (Int64)width * height * bytes;
			if (data.Length - start < needed)
				throw new InvalidDataException("The picture is incomplete.");

			Boolean hasAlpha = masks[3] != 0 || alphaOnly;
			for (Int32 i = 0; i < width * height; i++)
			{
				if ((i & 0xFFFF) == 0)
					token.ThrowIfCancellationRequested();

				UInt32 value = 0;
				for (Int32 b = 0; b < bytes; b++)
				{
					value |= (UInt32)data[start + (i * bytes) + b] << (8 * b);
				}

				Byte red, green, blue;
				if (alphaOnly)
				{
					red = green = blue = 255;
				}
				else
				{
					red = Channel(value, masks[0]);
					green = luminance ? red : Channel(value, masks[1]);
					blue = luminance ? red : Channel(value, masks[2]);
				}

				Int32 offset = i * 4;
				pixels[offset] = blue;
				pixels[offset + 1] = green;
				pixels[offset + 2] = red;
				pixels[offset + 3] = alphaOnly ? Channel(value, masks[3]) : hasAlpha ? Channel(value, masks[3]) : (Byte)255;
			}
		}

		/// <summary>The channel of a pixel that a mask selects, scaled to 8 bits (0 when the mask is empty).</summary>
		private static Byte Channel(UInt32 value, UInt32 mask)
		{
			if (mask == 0)
				return 0;

			Int32 shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
			UInt32 max = mask >> shift;
			UInt32 part = (value & mask) >> shift;
			return (Byte)(((UInt64)part * 255u) / max);
		}

		private static void ReadBlocks(Byte[] data, Int32 start, Int32 width, Int32 height, Compression compression, Byte[] pixels, CancellationToken token)
		{
			Int32 blockBytes = compression is Compression.Bc1 or Compression.Bc4 ? 8 : 16;
			Int32 blocksWide = (width + 3) / 4;
			Int32 blocksHigh = (height + 3) / 4;
			if ((Int64)blocksWide * blocksHigh * blockBytes > data.Length - start)
				throw new InvalidDataException("The picture is incomplete.");

			Span<Byte> block = stackalloc Byte[64];
			Span<Byte> second = stackalloc Byte[16];
			Span<Byte> green = stackalloc Byte[16];
			for (Int32 by = 0; by < blocksHigh; by++)
			{
				token.ThrowIfCancellationRequested();
				for (Int32 bx = 0; bx < blocksWide; bx++)
				{
					ReadOnlySpan<Byte> source = data.AsSpan(start + (((by * blocksWide) + bx) * blockBytes), blockBytes);
					switch (compression)
					{
						case Compression.Bc1:
							DecodeColorBlock(source, block, true);
							break;
						case Compression.Bc2:
							DecodeColorBlock(source[8..], block, false);
							for (Int32 i = 0; i < 16; i++)
							{
								Int32 nibble = (source[i / 2] >> ((i & 1) * 4)) & 0xF;
								block[(i * 4) + 3] = (Byte)(nibble * 17);
							}

							break;
						case Compression.Bc3:
							DecodeColorBlock(source[8..], block, false);
							DecodeAlphaBlock(source, second);
							for (Int32 i = 0; i < 16; i++)
							{
								block[(i * 4) + 3] = second[i];
							}

							break;
						case Compression.Bc7:
							Bc7Decoder.DecodeBlock(source, block);
							break;
						case Compression.Bc4:
							DecodeAlphaBlock(source, second);
							for (Int32 i = 0; i < 16; i++)
							{
								block[i * 4] = block[(i * 4) + 1] = block[(i * 4) + 2] = second[i];
								block[(i * 4) + 3] = 255;
							}

							break;
						default:
							// Two channels: a normal map, whose third component is rebuilt.
							DecodeAlphaBlock(source, second);
							DecodeAlphaBlock(source[8..], green);
							for (Int32 i = 0; i < 16; i++)
							{
								Double x = (second[i] / 127.5) - 1;
								Double y = (green[i] / 127.5) - 1;
								Double z = Math.Sqrt(Math.Max(0, 1 - (x * x) - (y * y)));
								block[i * 4] = (Byte)Math.Round((z + 1) * 127.5);
								block[(i * 4) + 1] = green[i];
								block[(i * 4) + 2] = second[i];
								block[(i * 4) + 3] = 255;
							}

							break;
					}

					for (Int32 y = 0; y < 4 && (by * 4) + y < height; y++)
					{
						for (Int32 x = 0; x < 4 && (bx * 4) + x < width; x++)
						{
							block.Slice(((y * 4) + x) * 4, 4).CopyTo(pixels.AsSpan(((((by * 4) + y) * width) + (bx * 4) + x) * 4, 4));
						}
					}
				}
			}
		}

		/// <summary>Decodes the colors of a block of 8 bytes (two colors of 5:6:5 bits and 2 bits per pixel) into 16 pixels BGRA.</summary>
		/// <param name="oneBitAlpha">True for BC1, whose fourth color is transparent when the first color is not the greater one.</param>
		private static void DecodeColorBlock(ReadOnlySpan<Byte> source, Span<Byte> target, Boolean oneBitAlpha)
		{
			Int32 c0 = source[0] | (source[1] << 8);
			Int32 c1 = source[2] | (source[3] << 8);
			Span<Int32> colors = stackalloc Int32[16];
			Unpack565(c0, colors[0..4]);
			Unpack565(c1, colors[4..8]);
			Boolean fourColors = c0 > c1 || !oneBitAlpha;
			for (Int32 k = 0; k < 3; k++)
			{
				Int32 a = colors[k];
				Int32 b = colors[4 + k];
				if (fourColors)
				{
					colors[8 + k] = ((2 * a) + b) / 3;
					colors[12 + k] = (a + (2 * b)) / 3;
				}
				else
				{
					colors[8 + k] = (a + b) / 2;
					colors[12 + k] = 0;
				}
			}

			colors[3] = colors[7] = colors[11] = 255;
			colors[15] = fourColors ? 255 : 0;

			UInt32 indices = BinaryPrimitives.ReadUInt32LittleEndian(source[4..]);
			for (Int32 i = 0; i < 16; i++)
			{
				Int32 chosen = (Int32)((indices >> (i * 2)) & 3) * 4;
				// colors holds red, green, blue, alpha; the picture is BGRA.
				target[i * 4] = (Byte)colors[chosen + 2];
				target[(i * 4) + 1] = (Byte)colors[chosen + 1];
				target[(i * 4) + 2] = (Byte)colors[chosen];
				target[(i * 4) + 3] = (Byte)colors[chosen + 3];
			}
		}

		private static void Unpack565(Int32 color, Span<Int32> target)
		{
			Int32 red = (color >> 11) & 0x1F;
			Int32 green = (color >> 5) & 0x3F;
			Int32 blue = color & 0x1F;
			target[0] = (red << 3) | (red >> 2);
			target[1] = (green << 2) | (green >> 4);
			target[2] = (blue << 3) | (blue >> 2);
		}

		/// <summary>Decodes a block of 8 bytes of one channel (two values and 3 bits per pixel) into 16 values.</summary>
		private static void DecodeAlphaBlock(ReadOnlySpan<Byte> source, Span<Byte> target)
		{
			Int32 a0 = source[0];
			Int32 a1 = source[1];
			Span<Int32> values = stackalloc Int32[8];
			values[0] = a0;
			values[1] = a1;
			if (a0 > a1)
			{
				for (Int32 i = 1; i <= 6; i++)
				{
					values[1 + i] = (((7 - i) * a0) + (i * a1)) / 7;
				}
			}
			else
			{
				for (Int32 i = 1; i <= 4; i++)
				{
					values[1 + i] = (((5 - i) * a0) + (i * a1)) / 5;
				}

				values[6] = 0;
				values[7] = 255;
			}

			UInt64 indices = 0;
			for (Int32 i = 0; i < 6; i++)
			{
				indices |= (UInt64)source[2 + i] << (8 * i);
			}

			for (Int32 i = 0; i < 16; i++)
			{
				target[i] = (Byte)values[(Int32)((indices >> (i * 3)) & 7)];
			}
		}
	}
}
