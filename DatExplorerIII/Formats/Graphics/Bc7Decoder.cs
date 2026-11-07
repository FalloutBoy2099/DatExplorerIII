namespace DatExplorerIII.Formats.Graphics
{
	using System;

	/// <summary>
	/// Decodes a block of the BC7 texture format (16 bytes, 4 by 4 pixels): one of 8 modes, with 1 to 3 subsets of pixels that each have
	/// two end points (the colors are interpolated between them), p-bits, an optional rotation of the channels and separate indices for
	/// the alpha. The decoding follows the reference decoder of DirectXTex (MIT license, Copyright Microsoft Corporation).
	/// </summary>
	internal static class Bc7Decoder
	{
		/// <summary>The way a mode stores its blocks.</summary>
		private readonly record struct Mode(
			Int32 Partitions,
			Int32 PartitionBits,
			Int32 PBits,
			Int32 RotationBits,
			Int32 IndexModeBits,
			Int32 IndexPrecision,
			Int32 IndexPrecision2,
			Int32[] Precision,
			Int32[] PrecisionWithP);

		private static readonly Mode[] Modes =
		[
			new(2, 4, 6, 0, 0, 3, 0, [4, 4, 4, 0], [5, 5, 5, 0]),
			new(1, 6, 2, 0, 0, 3, 0, [6, 6, 6, 0], [7, 7, 7, 0]),
			new(2, 6, 0, 0, 0, 2, 0, [5, 5, 5, 0], [5, 5, 5, 0]),
			new(1, 6, 4, 0, 0, 2, 0, [7, 7, 7, 0], [8, 8, 8, 0]),
			new(0, 0, 0, 2, 1, 2, 3, [5, 5, 5, 6], [5, 5, 5, 6]),
			new(0, 0, 0, 2, 0, 2, 2, [7, 7, 7, 8], [7, 7, 7, 8]),
			new(0, 0, 2, 0, 0, 4, 0, [7, 7, 7, 7], [8, 8, 8, 8]),
			new(1, 6, 4, 0, 0, 2, 0, [5, 5, 5, 5], [6, 6, 6, 6]),
		];

		private static readonly Int32[] Weights2 = [0, 21, 43, 64];
		private static readonly Int32[] Weights3 = [0, 9, 18, 27, 37, 46, 55, 64];
		private static readonly Int32[] Weights4 = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

		private static Int32 GetBits(ReadOnlySpan<Byte> block, ref Int32 start, Int32 count)
		{
			Int32 value = 0;
			for (Int32 i = 0; i < count; i++)
			{
				Int32 bit = start + i;
				if (bit < 128)
					value |= ((block[bit >> 3] >> (bit & 7)) & 1) << i;
			}

			start += count;
			return value;
		}

		private static Int32 Unquantize(Int32 value, Int32 precision)
		{
			value <<= 8 - precision;
			value &= 0xFF;
			return value | (value >> precision);
		}

		private static Int32[] WeightsFor(Int32 precision) => precision switch
		{
			2 => Weights2,
			3 => Weights3,
			_ => Weights4,
		};

		private static Boolean IsFixUp(Int32 partitions, Int32 shape, Int32 pixel)
		{
			for (Int32 p = 0; p <= partitions; p++)
			{
				if (pixel == Bc7Tables.FixUp[(((partitions * 64) + shape) * 3) + p])
					return true;
			}

			return false;
		}

		/// <summary>Decodes a block into 16 pixels BGRA.</summary>
		public static void DecodeBlock(ReadOnlySpan<Byte> block, Span<Byte> output)
		{
			Int32 modeNumber = 0;
			while (modeNumber < 8 && ((block[0] >> modeNumber) & 1) == 0)
			{
				modeNumber++;
			}

			if (modeNumber >= 8)
			{
				// A reserved mode: transparent black.
				output[..64].Clear();
				return;
			}

			Mode mode = Modes[modeNumber];
			Int32 endPoints = (mode.Partitions + 1) << 1;
			Int32 start = modeNumber + 1;
			Int32 shape = GetBits(block, ref start, mode.PartitionBits);
			Int32 rotation = GetBits(block, ref start, mode.RotationBits);
			Int32 indexMode = GetBits(block, ref start, mode.IndexModeBits);

			Span<Int32> colors = stackalloc Int32[6 * 4];
			for (Int32 channel = 0; channel < 4; channel++)
			{
				for (Int32 i = 0; i < endPoints; i++)
				{
					colors[(i * 4) + channel] = mode.Precision[channel] > 0 ? GetBits(block, ref start, mode.Precision[channel]) : 255;
				}
			}

			Span<Int32> pBits = stackalloc Int32[6];
			for (Int32 i = 0; i < mode.PBits; i++)
			{
				pBits[i] = GetBits(block, ref start, 1);
			}

			if (mode.PBits > 0)
			{
				for (Int32 i = 0; i < endPoints; i++)
				{
					Int32 p = i * mode.PBits / endPoints;
					for (Int32 channel = 0; channel < 4; channel++)
					{
						if (mode.Precision[channel] != mode.PrecisionWithP[channel])
							colors[(i * 4) + channel] = (colors[(i * 4) + channel] << 1) | pBits[p];
					}
				}
			}

			for (Int32 i = 0; i < endPoints; i++)
			{
				for (Int32 channel = 0; channel < 4; channel++)
				{
					Int32 precision = mode.PrecisionWithP[channel];
					colors[(i * 4) + channel] = precision > 0 ? Unquantize(colors[(i * 4) + channel], precision) : 255;
				}
			}

			Span<Int32> colorIndices = stackalloc Int32[16];
			Span<Int32> alphaIndices = stackalloc Int32[16];
			for (Int32 i = 0; i < 16; i++)
			{
				Int32 bits = IsFixUp(mode.Partitions, shape, i) ? mode.IndexPrecision - 1 : mode.IndexPrecision;
				colorIndices[i] = GetBits(block, ref start, bits);
			}

			if (mode.IndexPrecision2 > 0)
			{
				for (Int32 i = 0; i < 16; i++)
				{
					alphaIndices[i] = GetBits(block, ref start, i > 0 ? mode.IndexPrecision2 : mode.IndexPrecision2 - 1);
				}
			}

			for (Int32 i = 0; i < 16; i++)
			{
				Int32 region = Bc7Tables.Partition[(((mode.Partitions * 64) + shape) * 16) + i];
				Int32 first = region << 1;
				Int32 second = first + 1;

				Int32 colorIndex, colorPrecision, alphaIndex, alphaPrecision;
				if (mode.IndexPrecision2 == 0)
				{
					colorIndex = alphaIndex = colorIndices[i];
					colorPrecision = alphaPrecision = mode.IndexPrecision;
				}
				else if (indexMode == 0)
				{
					colorIndex = colorIndices[i];
					colorPrecision = mode.IndexPrecision;
					alphaIndex = alphaIndices[i];
					alphaPrecision = mode.IndexPrecision2;
				}
				else
				{
					colorIndex = alphaIndices[i];
					colorPrecision = mode.IndexPrecision2;
					alphaIndex = colorIndices[i];
					alphaPrecision = mode.IndexPrecision;
				}

				Int32 colorWeight = WeightsFor(colorPrecision)[colorIndex];
				Int32 alphaWeight = WeightsFor(alphaPrecision)[alphaIndex];
				Int32 red = Interpolate(colors[(first * 4) + 0], colors[(second * 4) + 0], colorWeight);
				Int32 green = Interpolate(colors[(first * 4) + 1], colors[(second * 4) + 1], colorWeight);
				Int32 blue = Interpolate(colors[(first * 4) + 2], colors[(second * 4) + 2], colorWeight);
				Int32 alpha = Interpolate(colors[(first * 4) + 3], colors[(second * 4) + 3], alphaWeight);

				switch (rotation)
				{
					case 1: (red, alpha) = (alpha, red); break;
					case 2: (green, alpha) = (alpha, green); break;
					case 3: (blue, alpha) = (alpha, blue); break;
					default: break;
				}

				output[i * 4] = (Byte)blue;
				output[(i * 4) + 1] = (Byte)green;
				output[(i * 4) + 2] = (Byte)red;
				output[(i * 4) + 3] = (Byte)alpha;
			}
		}

		private static Int32 Interpolate(Int32 first, Int32 second, Int32 weight)
		{
			return ((first * (64 - weight)) + (second * weight) + 32) >> 6;
		}
	}
}
