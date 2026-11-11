namespace DatExplorerIII.Services.Media
{
	using System;
	using System.Buffers.Binary;
	using System.IO;
	using System.IO.Compression;
	using Models.Graphics;

	/// <summary>
	/// Writes a picture as a PNG file (8 bits per channel with transparency, no filter, compressed by zlib). It does not use the
	/// encoders of Windows, so any thread can do it.
	/// </summary>
	public static class PngEncoder
	{
		private static readonly UInt32[] CrcTable = MakeCrcTable();

		private static UInt32[] MakeCrcTable()
		{
			UInt32[] table = new UInt32[256];
			for (UInt32 n = 0; n < 256; n++)
			{
				UInt32 c = n;
				for (Int32 k = 0; k < 8; k++)
				{
					c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
				}

				table[n] = c;
			}

			return table;
		}

		public static Byte[] Encode(PixelImage picture)
		{
			using MemoryStream output = new();
			output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

			Byte[] header = new Byte[13];
			BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0), (UInt32)picture.Width);
			BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (UInt32)picture.Height);
			header[8] = 8; // bits per channel
			header[9] = 6; // red, green, blue and alpha
			WriteChunk(output, "IHDR", header);

			// Each line starts with its filter (0: none), then its pixels as red, green, blue, alpha.
			Int32 rowBytes = (picture.Width * 4) + 1;
			Byte[] raw = new Byte[rowBytes * picture.Height];
			for (Int32 y = 0; y < picture.Height; y++)
			{
				Int32 target = (y * rowBytes) + 1;
				Int32 source = y * picture.Width * 4;
				for (Int32 x = 0; x < picture.Width; x++)
				{
					raw[target] = picture.Pixels[source + 2];
					raw[target + 1] = picture.Pixels[source + 1];
					raw[target + 2] = picture.Pixels[source];
					raw[target + 3] = picture.Pixels[source + 3];
					target += 4;
					source += 4;
				}
			}

			using MemoryStream compressed = new();
			using (ZLibStream zlib = new(compressed, CompressionLevel.Optimal, true))
			{
				zlib.Write(raw);
			}

			WriteChunk(output, "IDAT", compressed.ToArray());
			WriteChunk(output, "IEND", []);
			return output.ToArray();
		}

		private static void WriteChunk(Stream output, String type, Byte[] data)
		{
			Byte[] length = new Byte[4];
			BinaryPrimitives.WriteUInt32BigEndian(length, (UInt32)data.Length);
			output.Write(length);

			Byte[] name = System.Text.Encoding.ASCII.GetBytes(type);
			output.Write(name);
			output.Write(data);

			UInt32 crc = 0xFFFFFFFFu;
			foreach (Byte b in name)
			{
				crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
			}

			foreach (Byte b in data)
			{
				crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
			}

			BinaryPrimitives.WriteUInt32BigEndian(length, crc ^ 0xFFFFFFFFu);
			output.Write(length);
		}
	}
}
