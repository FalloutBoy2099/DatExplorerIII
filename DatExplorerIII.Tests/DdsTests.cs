namespace DatExplorerIII.Tests
{
	using System;
	using System.IO;
	using DatExplorerIII.Formats.Graphics;
	using DatExplorerIII.Models.Graphics;
	using DatExplorerIII.Services.Media;
	using Xunit;

	/// <summary>The textures DDS (files and expected pixels made with Pillow, 8 by 8 pixels).</summary>
	public sealed class DdsTests
	{
		private const String Dxt1File = "444453207c0000000710080008000000080000002c000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000002000000004000000445854312000000000000000000000000000000000000000001000000000000000000000000000000000000005630000f5bdaf2b0de30080f5bfaf2a0d670004bdbdaf2b1ee70a84f5bdaf2b";
		private const String Dxt1Pixels = "000000ff000000ff21200dff21200dff840000ff840000ffa52023ffa52023ff000000ff21200dff21200dff42401bffa52023ffa52023ffa52023ffc64047ff21200dff21200dff42401bff42401bffa52023ffa52023ffc64047ffc64047ff21200dff42401bff42401bff636129ffc64047ffc64047ffc64047ffe7616bff008200ff21a223ff21a223ff42c247ff848252ff848252ffa5a289ffa5a289ff008200ff21a223ff21a223ff42c247ff848252ffa5a289ffa5a289ffc6c2c0ff21a223ff21a223ff42c247ff42c247ffa5a289ffa5a289ffc6c2c0ffc6c2c0ff21a223ff42c247ff42c247ff63e36bffa5a289ffc6c2c0ffc6c2c0ffe7e3f7ff";

		private const String Dxt3File = "444453207c0000000710080008000000080000002c0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000020000000040000004458543320000000000000000000000000000000000000000010000000000000000000000000000000000000ffdfffdfffdfffdf05630000f5bdaf2b97df97df97df97df0de30080f5bfaf2affdfffdfffdfffdf0d670004bdbdaf2b97df97df97df97df1ee70a84f5bdaf2b";
		private const String Dxt3Pixels = "000000ff000000ff21200dff21200ddd8400007784000099a52023ffa52023dd000000ff21200dff21200dff42401bdda5202377a5202399a52023ffc64047dd21200dff21200dff42401bff42401bdda5202377a5202399c64047ffc64047dd21200dff42401bff42401bff636129ddc6404777c6404799c64047ffe7616bdd008200ff21a223ff21a223ff42c247dd8482527784825299a5a289ffa5a289dd008200ff21a223ff21a223ff42c247dd84825277a5a28999a5a289ffc6c2c0dd21a223ff21a223ff42c247ff42c247dda5a28977a5a28999c6c2c0ffc6c2c0dd21a223ff42c247ff42c247ff63e36bdda5a28977c6c2c099c6c2c0ffe7e3f7dd";

		private const String Dxt5File = "444453207c0000000710080008000000080000002c0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000020000000040000004458543520000000000000000000000000000000000000000010000000000000000000000000000000000000a5ffe7744ee7744e05630000f5bdaf2b2d87e5544ee5544e0de30080f5bfaf2aa5ffe7744ee7744e0d670004bdbdaf2b2d87e5544ee5544e1ee70a84f5bdaf2b";
		private const String Dxt5Pixels = "000000ff000000db21200dc921200db78400007584000063a5202351a520233f000000ff21200ddb21200dc942401bb7a5202375a5202363a5202351c640473f21200dff21200ddb42401bc942401bb7a5202375a5202363c6404751c640473f21200dff42401bdb42401bc9636129b7c6404775c6404763c6404751e7616b3f008200ff21a223db21a223c942c247b78482527584825263a5a28951a5a2893f008200ff21a223db21a223c942c247b784825275a5a28963a5a28951c6c2c03f21a223ff21a223db42c247c942c247b7a5a28975a5a28963c6c2c051c6c2c03f21a223ff42c247db42c247c963e36bb7a5a28975c6c2c063c6c2c051e7e3f73f";

		private const String UncompressedFile = "444453207c0000000f10000008000000080000002000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000200000004100000000000000200000000000ff0000ff0000ff000000000000ff0010000000000000000000000000000000000000000000ff000020e1000040c3000060a5000080870000a0690000c04b0000e02d002000ff052020e10a2040c30f2060a5142080871920a0691e20c04b2320e02d004000ff0a4020e1144040c31e4060a5284080873240a0693c40c04b4640e02d006000ff0f6020e11e6040c32d6060a53c6080874b60a0695a60c04b6960e02d008000ff148020e1288040c33c8060a5508080876480a0697880c04b8c80e02d00a000ff19a020e132a040c34ba060a564a080877da0a06996a0c04bafa0e02d00c000ff1ec020e13cc040c35ac060a578c0808796c0a069b4c0c04bd2c0e02d00e000ff23e020e146e040c369e060a58ce08087afe0a069d2e0c04bf5e0e02d";
		private const String UncompressedPixels = "000000ff200000e1400000c3600000a580000087a0000069c000004be000002d002000ff202005e140200ac360200fa580201487a0201969c0201e4be020232d004000ff20400ae1404014c360401ea580402887a0403269c0403c4be040462d006000ff20600fe140601ec360602da580603c87a0604b69c0605a4be060692d008000ff208014e1408028c360803ca580805087a0806469c080784be0808c2d00a000ff20a019e140a032c360a04ba580a06487a0a07d69c0a0964be0a0af2d00c000ff20c01ee140c03cc360c05aa580c07887a0c09669c0c0b44be0c0d22d00e000ff20e023e140e046c360e069a580e08c87a0e0af69c0e0d24be0e0f52d";

		/// <summary>A texture BC7 of 64 by 64 pixels made of random blocks, 32 of each of the 8 modes; the hash is the one of the pixels Pillow decodes.</summary>
		private const String Bc7File =
			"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";

		private const String Bc7Hash = "ab62f40ad79a306966ab59d3e733a0e5564118c528f657d53f65733382c27aa8";

		private static void AssertDecodes(String file, String rgba, Int32 tolerance)
		{
			Byte[] data = Convert.FromHexString(file);
			PixelImage picture = DdsReader.Read(data);
			Assert.Equal(8, picture.Width);
			Assert.Equal(8, picture.Height);
			Byte[] expected = Convert.FromHexString(rgba);
			for (Int32 i = 0; i < 64; i++)
			{
				// The picture is BGRA, the expected pixels RGBA.
				Assert.InRange(Math.Abs(picture.Pixels[(i * 4) + 2] - expected[i * 4]), 0, tolerance);
				Assert.InRange(Math.Abs(picture.Pixels[(i * 4) + 1] - expected[(i * 4) + 1]), 0, tolerance);
				Assert.InRange(Math.Abs(picture.Pixels[i * 4] - expected[(i * 4) + 2]), 0, tolerance);
				Assert.InRange(Math.Abs(picture.Pixels[(i * 4) + 3] - expected[(i * 4) + 3]), 0, tolerance);
			}
		}

		[Fact]
		public void Dds_ReadsDxt1() => AssertDecodes(Dxt1File, Dxt1Pixels, 0);

		[Fact]
		public void Dds_ReadsDxt3() => AssertDecodes(Dxt3File, Dxt3Pixels, 0);

		[Fact]
		public void Dds_ReadsDxt5() => AssertDecodes(Dxt5File, Dxt5Pixels, 0);

		[Fact]
		public void Dds_ReadsAnUncompressedTexture() => AssertDecodes(UncompressedFile, UncompressedPixels, 0);

		[Fact]
		public void Dds_ReadsBc7InEveryMode()
		{
			PixelImage picture = DdsReader.Read(Convert.FromBase64String(Bc7File));
			Byte[] rgba = new Byte[picture.Pixels.Length];
			for (Int32 i = 0; i < rgba.Length; i += 4)
			{
				rgba[i] = picture.Pixels[i + 2];
				rgba[i + 1] = picture.Pixels[i + 1];
				rgba[i + 2] = picture.Pixels[i];
				rgba[i + 3] = picture.Pixels[i + 3];
			}

			Assert.Equal(Bc7Hash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(rgba)).ToLowerInvariant());
			Assert.Equal("DDS (BC7)", PictureDecoder.Detect(Convert.FromBase64String(Bc7File))?.ToString());
		}

		[Fact]
		public void Dds_IsRecognizedByItsContent()
		{
			Byte[] data = Convert.FromHexString(Dxt5File);
			Assert.Equal("DDS (DXT5 (BC3))", PictureDecoder.Detect(data)?.ToString());
			Assert.Equal(8, PictureDecoder.Decode(data, ".bmp").Width);
		}

		[Fact]
		public void Dds_DecodingStopsWhenItIsCancelled()
		{
			using System.Threading.CancellationTokenSource cancelled = new();
			cancelled.Cancel();
			Assert.Throws<OperationCanceledException>(() => DdsReader.Read(Convert.FromBase64String(Bc7File), cancelled.Token));
			Assert.Throws<OperationCanceledException>(() => DdsReader.Read(Convert.FromHexString(Dxt5File), cancelled.Token));
		}

		[Fact]
		public void Dds_RefusesAHeaderWithAnImpossibleNumber_AsAnInvalidFile()
		{
			// A size that does not fit a whole number, and a number of bits that does not: an invalid file, not an overflow.
			Byte[] wide = Convert.FromHexString(Dxt5File);
			BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(wide, 16);
			Assert.Throws<InvalidDataException>(() => DdsReader.Read(wide));

			Byte[] tall = Convert.FromHexString(UncompressedFile);
			BitConverter.GetBytes(0x80000000u).CopyTo(tall, 12);
			Assert.Throws<InvalidDataException>(() => DdsReader.Read(tall));

			Byte[] bits = Convert.FromHexString(UncompressedFile);
			BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(bits, 88);
			Assert.Throws<InvalidDataException>(() => DdsReader.Read(bits));
		}

		[Fact]
		public void Dds_RejectsWhatIsNotAPicture()
		{
			Assert.Throws<InvalidDataException>(() => DdsReader.Read([1, 2, 3]));
			Byte[] cut = Convert.FromHexString(Dxt5File)[..140];
			Assert.Throws<InvalidDataException>(() => DdsReader.Read(cut));
		}
	}
}
