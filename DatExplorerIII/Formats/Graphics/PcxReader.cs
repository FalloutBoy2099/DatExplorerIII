namespace DatExplorerIII.Formats.Graphics
{
	using System;
	using System.Buffers.Binary;
	using System.IO;
	using System.Threading;
	using Models.Graphics;

	/// <summary>
	/// Reads the pictures of ZSoft Paintbrush (.pcx): a header of 128 bytes (the signature 0x0A, the version, the encoding, the bits per
	/// plane, the window, the 16 colors of the header, the count of planes and the bytes per line), then lines compressed by run length, and for
	/// the pictures of 256 colors a palette of 768 bytes after the pixels, behind the marker 0x0C. Pictures of 1, 2, 4 and 8 bits per plane
	/// and of 1 to 4 planes are read (24 bits pictures have 3 planes of 8 bits).
	/// </summary>
	public static class PcxReader
	{
		/// <summary>The pictures larger than this (in pixels) are not decoded: they would take too much memory.</summary>
		private const Int64 MaxPixels = 100L * 1024 * 1024;

		private const Int32 HeaderSize = 128;

		/// <summary>True when the data starts like a PCX file.</summary>
		public static Boolean IsPcx(ReadOnlySpan<Byte> data)
		{
			return data.Length > HeaderSize && data[0] == 0x0A && data[1] <= 5 && data[2] is 0 or 1 && data[3] is 1 or 2 or 4 or 8;
		}

		/// <exception cref="InvalidDataException">The data is not a valid PCX file.</exception>
		public static PixelImage Read(Byte[] data, CancellationToken cancellationToken = default)
		{
			if (!IsPcx(data))
				throw new InvalidDataException("This is not a PCX picture.");

			Int32 bits = data[3];
			Int32 width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8)) - BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)) + 1;
			Int32 height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10)) - BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)) + 1;
			Int32 planes = data[65];
			Int32 lineBytes = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(66));
			if (width <= 0 || height <= 0 || (Int64)width * height > MaxPixels)
				throw new InvalidDataException("The size of the picture is impossible.");

			if (planes is < 1 or > 4 || lineBytes < ((width * bits) + 7) / 8)
				throw new InvalidDataException("The format of the picture is impossible.");

			// The lines, one plane after the other, decompressed.
			Int32 rowSize = lineBytes * planes;
			Int64 rawBytes = (Int64)rowSize * height;
			Int64 maxRawBytes = MaxPixels * 4;
			Int64 availableBytes = data.Length - HeaderSize;
			Int64 maxPossibleBytes = data[2] == 0 ? availableBytes : availableBytes * 63L;
			if (rawBytes > maxRawBytes)
				throw new InvalidDataException("The picture is too large.");

			if (rawBytes > maxPossibleBytes)
				throw new InvalidDataException("The picture is incomplete.");

			Byte[] raw = new Byte[rawBytes];
			Int32 position = HeaderSize;
			Int32 written = 0;
			if (data[2] == 0)
			{
				Int32 count = Math.Min(raw.Length, data.Length - position);
				Array.Copy(data, position, raw, 0, count);
				position += count;
				written = count;
			}
			else
			{
				while (written < raw.Length && position < data.Length)
				{
					Byte value = data[position++];
					Int32 run = 1;
					if ((value & 0xC0) == 0xC0)
					{
						run = value & 0x3F;
						if (position >= data.Length)
							break;

						value = data[position++];
					}

					Int32 count = Math.Min(run, raw.Length - written);
					Array.Fill(raw, value, written, count);
					written += count;
				}
			}

			if (written < raw.Length)
				throw new InvalidDataException("The picture is incomplete.");

			Byte[]? palette = ReadPalette(data, position, bits, planes);
			Byte[] pixels = new Byte[width * height * 4];
			for (Int32 y = 0; y < height; y++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				Int32 row = y * rowSize;
				for (Int32 x = 0; x < width; x++)
				{
					Int32 offset = ((y * width) + x) * 4;
					Byte red, green, blue;
					if (bits == 8 && planes >= 3)
					{
						red = raw[row + x];
						green = raw[row + lineBytes + x];
						blue = raw[row + (2 * lineBytes) + x];
						pixels[offset + 3] = planes == 4 ? raw[row + (3 * lineBytes) + x] : (Byte)255;
					}
					else
					{
						// An index from the bits of the planes (the first plane gives the lowest bit).
						Int32 index = 0;
						for (Int32 plane = 0; plane < planes; plane++)
						{
							Int32 bit = x * bits;
							Int32 value = (raw[row + (plane * lineBytes) + (bit >> 3)] >> (8 - bits - (bit & 7))) & ((1 << bits) - 1);
							index |= value << (plane * bits);
						}

						if (palette != null && index * 3 + 2 < palette.Length)
						{
							red = palette[index * 3];
							green = palette[(index * 3) + 1];
							blue = palette[(index * 3) + 2];
						}
						else if (planes * bits == 1)
						{
							red = green = blue = (Byte)(index * 255);
						}
						else
						{
							red = green = blue = (Byte)(index * 255 / ((1 << (planes * bits)) - 1));
						}

						pixels[offset + 3] = 255;
					}

					pixels[offset] = blue;
					pixels[offset + 1] = green;
					pixels[offset + 2] = red;
				}
			}

			return new PixelImage(width, height, pixels);
		}

		/// <summary>The palette of the picture (RGB, 8 bits), or null when it has none (gray levels are then used).</summary>
		private static Byte[]? ReadPalette(Byte[] data, Int32 position, Int32 bits, Int32 planes)
		{
			if (bits == 8 && planes == 1)
			{
				// 256 colors: a palette of 768 bytes at the end of the file, behind the marker 0x0C.
				Int32 start = data.Length - 769;
				if (start >= position && data[start] == 0x0C)
					return data.AsSpan(start + 1, 768).ToArray();

				return null;
			}

			// The palette of the header is not reliable for black and white pictures.
			if (bits * planes is > 1 and <= 4)
				return data.AsSpan(16, 48).ToArray();

			return null;
		}
	}
}
