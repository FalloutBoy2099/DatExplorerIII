namespace DatExplorerIII.Formats.Graphics
{
	using System;
	using System.Buffers.Binary;
	using System.IO;
	using System.Threading;
	using Models.Graphics;

	/// <summary>
	/// Reads the pictures of Truevision (.tga): a header of 18 bytes (the length of the identifier, the type of the color map, the type of the
	/// picture, the color map, the size, the bits per pixel and the descriptor), the identifier, the color map, then the pixels, raw or
	/// compressed by run length. Pictures with a color map, in true colors (15, 16, 24 and 32 bits) and in gray levels are read.
	/// </summary>
	public static class TgaReader
	{
		/// <summary>The pictures larger than this (in pixels) are not decoded: they would take too much memory.</summary>
		private const Int64 MaxPixels = 100L * 1024 * 1024;

		private const Int32 HeaderSize = 18;

		/// <summary>True when the header looks like the one of a TGA file (the format has no signature at its start).</summary>
		public static Boolean IsTga(ReadOnlySpan<Byte> data)
		{
			if (data.Length < HeaderSize)
				return false;

			Int32 mapType = data[1];
			Int32 type = data[2];
			Int32 bits = data[16];
			Int32 width = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
			Int32 height = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
			if (mapType > 1 || width == 0 || height == 0)
				return false;

			return type switch
			{
				1 or 9 => mapType == 1 && bits == 8,
				2 or 10 => bits is 15 or 16 or 24 or 32,
				3 or 11 => bits is 8 or 16,
				_ => false,
			};
		}

		/// <exception cref="InvalidDataException">The data is not a valid TGA file.</exception>
		public static PixelImage Read(Byte[] data, CancellationToken cancellationToken = default)
		{
			if (!IsTga(data))
				throw new InvalidDataException("This is not a TGA picture.");

			Int32 idLength = data[0];
			Int32 type = data[2];
			Int32 mapStart = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(3));
			Int32 mapLength = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(5));
			Int32 mapBits = data[7];
			Int32 width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12));
			Int32 height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14));
			Int32 bits = data[16];
			Int32 descriptor = data[17];
			if ((Int64)width * height > MaxPixels)
				throw new InvalidDataException("The size of the picture is impossible.");

			Boolean indexed = type is 1 or 9;
			Boolean gray = type is 3 or 11;
			Boolean compressed = type >= 9;
			Int32 pixelBytes = (bits + 7) / 8;

			Int32 position = HeaderSize + idLength;
			Byte[]? map = null;
			if (data[1] == 1)
			{
				Int32 entryBytes = (mapBits + 7) / 8;
				if (mapBits is not (15 or 16 or 24 or 32) || position + (mapLength * entryBytes) > data.Length)
					throw new InvalidDataException("The color map is impossible.");

				map = new Byte[(mapStart + mapLength) * 4];
				for (Int32 i = 0; i < mapLength; i++)
				{
					DecodeColor(data, position + (i * entryBytes), mapBits, map, (mapStart + i) * 4);
				}

				position += mapLength * entryBytes;
			}

			if (indexed && map == null)
				throw new InvalidDataException("The picture has no color map.");

			// The pixels as they are stored, decompressed.
			Int32 total = width * height;
			Byte[] raw = new Byte[(Int64)total * pixelBytes > Int32.MaxValue ? throw new InvalidDataException("The picture is too large.") : total * pixelBytes];
			if (!compressed)
			{
				if (data.Length - position < raw.Length)
					throw new InvalidDataException("The picture is incomplete.");

				Array.Copy(data, position, raw, 0, raw.Length);
			}
			else
			{
				Int32 written = 0;
				while (written < raw.Length)
				{
					if (position >= data.Length)
						throw new InvalidDataException("The picture is incomplete.");

					Byte packet = data[position++];
					Int32 count = (packet & 0x7F) + 1;
					if ((packet & 0x80) != 0)
					{
						if (position + pixelBytes > data.Length)
							throw new InvalidDataException("The picture is incomplete.");

						for (Int32 i = 0; i < count && written < raw.Length; i++)
						{
							Array.Copy(data, position, raw, written, pixelBytes);
							written += pixelBytes;
						}

						position += pixelBytes;
					}
					else
					{
						Int32 length = Math.Min(count * pixelBytes, raw.Length - written);
						if (position + length > data.Length)
							throw new InvalidDataException("The picture is incomplete.");

						Array.Copy(data, position, raw, written, length);
						written += length;
						position += count * pixelBytes;
					}
				}
			}

			Boolean topToBottom = (descriptor & 0x20) != 0;
			Boolean rightToLeft = (descriptor & 0x10) != 0;
			Boolean hasAlpha = bits == 32 && (descriptor & 0x0F) != 0;
			Byte[] pixels = new Byte[total * 4];
			Byte[] color = new Byte[4];
			for (Int32 y = 0; y < height; y++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				Int32 targetY = topToBottom ? y : height - 1 - y;
				for (Int32 x = 0; x < width; x++)
				{
					Int32 source = ((y * width) + x) * pixelBytes;
					if (indexed)
					{
						Int32 index = raw[source];
						if (index * 4 + 3 < map!.Length)
							Array.Copy(map, index * 4, color, 0, 4);
						else
							Array.Clear(color);
					}
					else if (gray)
					{
						color[0] = color[1] = color[2] = raw[source];
						color[3] = pixelBytes == 2 ? raw[source + 1] : (Byte)255;
					}
					else
					{
						DecodeColor(raw, source, bits, color, 0);
					}

					Int32 targetX = rightToLeft ? width - 1 - x : x;
					Int32 offset = ((targetY * width) + targetX) * 4;
					pixels[offset] = color[0];
					pixels[offset + 1] = color[1];
					pixels[offset + 2] = color[2];
					// Many files of 32 bits do not say they hold an alpha channel, and keep it at 0: they are then drawn opaque.
					pixels[offset + 3] = bits == 32 && !hasAlpha ? (Byte)255 : color[3];
				}
			}

			return new PixelImage(width, height, pixels);
		}

		/// <summary>Reads a color of 15, 16, 24 or 32 bits and writes it as BGRA.</summary>
		private static void DecodeColor(Byte[] source, Int32 offset, Int32 bits, Byte[] target, Int32 targetOffset)
		{
			switch (bits)
			{
				case 15:
				case 16:
					Int32 value = source[offset] | (source[offset + 1] << 8);
					target[targetOffset] = Expand(value & 0x1F);
					target[targetOffset + 1] = Expand((value >> 5) & 0x1F);
					target[targetOffset + 2] = Expand((value >> 10) & 0x1F);
					target[targetOffset + 3] = 255;
					break;
				case 24:
					target[targetOffset] = source[offset];
					target[targetOffset + 1] = source[offset + 1];
					target[targetOffset + 2] = source[offset + 2];
					target[targetOffset + 3] = 255;
					break;
				default:
					target[targetOffset] = source[offset];
					target[targetOffset + 1] = source[offset + 1];
					target[targetOffset + 2] = source[offset + 2];
					target[targetOffset + 3] = source[offset + 3];
					break;
			}
		}

		private static Byte Expand(Int32 fiveBits)
		{
			return (Byte)((fiveBits << 3) | (fiveBits >> 2));
		}
	}
}
