namespace DatExplorerIII.Tests
{
	using System;
	using System.Buffers.Binary;
	using System.IO;
	using DatExplorerIII.Formats.Graphics;
	using DatExplorerIII.Models.Graphics;
	using DatExplorerIII.Models.Interface;
	using DatExplorerIII.Services.Platform;
	using Xunit;

	/// <summary>The pictures PCX and TGA, which the program reads itself.</summary>
	public sealed class PcxTgaTests
	{
		private static Byte[] Pcx(Int32 width, Int32 height, Byte bits, Byte planes, Byte[] body, Byte[]? palette = null)
		{
			Byte[] header = new Byte[128];
			header[0] = 0x0A;
			header[1] = 5;
			header[2] = 1;
			header[3] = bits;
			BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (UInt16)(width - 1));
			BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (UInt16)(height - 1));
			header[65] = planes;
			BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(66), (UInt16)((width * bits + 7) / 8));
			return [.. header, .. body, .. palette ?? []];
		}

		[Fact]
		public void Pcx_ReadsA256ColorPictureWithItsPalette()
		{
			Byte[] palette = new Byte[769];
			palette[0] = 0x0C;
			palette[1 + 3] = 10;
			palette[1 + 4] = 20;
			palette[1 + 5] = 30;
			// Two pixels: the index 1, then the index 0 as a run of one.
			PixelImage picture = PcxReader.Read(Pcx(2, 1, 8, 1, [0xC1, 1, 0xC1, 0], palette));
			Assert.Equal(2, picture.Width);
			Assert.Equal([30, 20, 10, 255, 0, 0, 0, 255], picture.Pixels);
		}

		[Fact]
		public void Pcx_ReadsATrueColorPicture()
		{
			// One pixel of 3 planes: red 1, green 2, blue 3.
			PixelImage picture = PcxReader.Read(Pcx(1, 1, 8, 3, [1, 2, 3]));
			Assert.Equal([3, 2, 1, 255], picture.Pixels);
		}

		[Fact]
		public void Pcx_RejectsWhatIsNotAPicture()
		{
			Assert.Throws<InvalidDataException>(() => PcxReader.Read([1, 2, 3]));
			Assert.Throws<InvalidDataException>(() => PcxReader.Read(Pcx(4, 4, 8, 3, [1, 2])));

			// Tiny file declaring huge lineBytes * planes * height must be rejected without allocating gigabytes.
			Byte[] crafted = new Byte[129];
			crafted[0] = 0x0A;
			crafted[1] = 5;
			crafted[2] = 1;
			crafted[3] = 8;
			BinaryPrimitives.WriteUInt16LittleEndian(crafted.AsSpan(8), 0); // width = 1
			BinaryPrimitives.WriteUInt16LittleEndian(crafted.AsSpan(10), 8191); // height = 8192
			crafted[65] = 4; // planes
			BinaryPrimitives.WriteUInt16LittleEndian(crafted.AsSpan(66), 65535); // lineBytes
			Assert.Throws<InvalidDataException>(() => PcxReader.Read(crafted));
		}

		private static Byte[] Tga(Byte type, Byte bits, Byte descriptor, Int32 width, Int32 height, params Byte[] body)
		{
			Byte[] header = new Byte[18];
			header[2] = type;
			BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (UInt16)width);
			BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (UInt16)height);
			header[16] = bits;
			header[17] = descriptor;
			return [.. header, .. body];
		}

		[Fact]
		public void Tga_ReadsATrueColorPictureBottomUp()
		{
			// Two lines of one pixel, stored from the bottom: blue then red (BGR).
			PixelImage picture = Tga(2, 24, 0, 1, 2, [255, 0, 0, 0, 0, 255]) is { } data ? TgaReader.Read(data) : throw new InvalidOperationException();
			Assert.Equal([0, 0, 255, 255, 255, 0, 0, 255], picture.Pixels);
		}

		[Fact]
		public void Tga_ReadsARunLengthPicture()
		{
			// A run of 3 gray pixels.
			PixelImage picture = TgaReader.Read(Tga(11, 8, 0x20, 3, 1, 0x82, 77));
			Assert.Equal([77, 77, 77, 255, 77, 77, 77, 255, 77, 77, 77, 255], picture.Pixels);
		}

		[Fact]
		public void Tga_RejectsWhatIsNotAPicture()
		{
			Assert.Throws<InvalidDataException>(() => TgaReader.Read([1, 2, 3]));
			Assert.Throws<InvalidDataException>(() => TgaReader.Read(Tga(2, 24, 0, 4, 4, [1, 2])));

			// Color map with invalid bit depth (e.g. 12 bits) must throw InvalidDataException, not IndexOutOfRangeException.
			Byte[] badColorMap = new Byte[18 + 2 + 1];
			badColorMap[1] = 1; // has color map
			badColorMap[2] = 1; // indexed
			BinaryPrimitives.WriteUInt16LittleEndian(badColorMap.AsSpan(5), 1); // mapLength = 1
			badColorMap[7] = 12; // mapBits = 12 (invalid)
			BinaryPrimitives.WriteUInt16LittleEndian(badColorMap.AsSpan(12), 1); // width
			BinaryPrimitives.WriteUInt16LittleEndian(badColorMap.AsSpan(14), 1); // height
			badColorMap[16] = 8; // pixel bits
			Assert.Throws<InvalidDataException>(() => TgaReader.Read(badColorMap));
		}

		[Theory]
		[InlineData("a.pcx")]
		[InlineData("a.tga")]
		[InlineData("a.tif")]
		[InlineData("a.ico")]
		public void NewPictureExtensions_AreShown(String name)
		{
			Assert.True(FileViewers.TryGetKind(name, out FileViewerKind kind));
			Assert.Equal(FileViewerKind.Image, kind);
		}
	}
}
