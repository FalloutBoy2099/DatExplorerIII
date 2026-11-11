namespace DatExplorerIII.Services.Media
{
	using System;
	using System.Collections.Generic;
	using System.IO;
	using System.Linq;
	using Models.Graphics;

	/// <summary>
	/// Writes an animation as a GIF file (version 89a): one palette of at most 255 colors for all the pictures (exact when the pictures
	/// have no more colors than that, else reduced by median cut over a histogram of 5 bits per channel), one more index for the
	/// transparent pixels, the pictures as whole canvases each time. It does not use the encoders of Windows, so any thread can do it.
	/// </summary>
	public static class GifEncoder
	{
		/// <summary>The number of colors of the palette, without the transparent one.</summary>
		private const Int32 MaxColors = 255;

		/// <summary>The pixels that are less opaque than this are transparent (a GIF has no half transparency).</summary>
		private const Int32 AlphaThreshold = 128;

		/// <summary>The bits of each channel that the reduction of the colors looks at.</summary>
		private const Int32 BinBits = 5;

		/// <param name="frames">The pictures, all of the same size.</param>
		/// <param name="durations">How long each picture stays, in milliseconds.</param>
		/// <param name="playCount">How many times the animation plays: 0 for ever, 1 for once.</param>
		/// <exception cref="ArgumentException">There is no picture, or the pictures do not have the same size.</exception>
		public static Byte[] Encode(IReadOnlyList<PixelImage> frames, IReadOnlyList<Int32> durations, Int32 playCount = 0)
		{
			if (frames.Count == 0 || durations.Count < frames.Count)
				throw new ArgumentException("An animation needs pictures and their durations.", nameof(frames));

			Int32 width = frames[0].Width;
			Int32 height = frames[0].Height;
			if (width > UInt16.MaxValue || height > UInt16.MaxValue || frames.Any(frame => frame.Width != width || frame.Height != height))
				throw new ArgumentException("The pictures of an animation have the same size.", nameof(frames));

			Boolean transparent = frames.Any(frame => HasTransparency(frame));
			(Color[] palette, Boolean exact) = BuildPalette(frames);
			Int32 transparentIndex = transparent ? palette.Length : -1;
			Int32 colorCount = palette.Length + (transparent ? 1 : 0);
			Int32 tableBits = 1;
			while ((1 << tableBits) < Math.Max(2, colorCount))
			{
				tableBits++;
			}

			using MemoryStream output = new();
			output.Write("GIF89a"u8);
			WriteUInt16(output, width);
			WriteUInt16(output, height);
			output.WriteByte((Byte)(0x80 | ((tableBits - 1) << 4) | (tableBits - 1)));
			output.WriteByte(0); // background color
			output.WriteByte(0); // pixel aspect ratio
			for (Int32 i = 0; i < 1 << tableBits; i++)
			{
				Color color = i < palette.Length ? palette[i] : default;
				output.WriteByte(color.R);
				output.WriteByte(color.G);
				output.WriteByte(color.B);
			}

			// A GIF plays once unless the extension of Netscape says to repeat it, and that count is the number of repeats after the
			// first play (0: for ever): an animation to play three times says 2.
			if (frames.Count > 1 && playCount != 1)
			{
				output.Write([0x21, 0xFF, 0x0B]);
				output.Write("NETSCAPE2.0"u8);
				output.Write([0x03, 0x01]);
				WriteUInt16(output, playCount <= 0 ? 0 : Math.Min(playCount - 1, UInt16.MaxValue));
				output.WriteByte(0);
			}

			Func<Byte[], Int32, Int32> indexOf = MakeIndexer(palette, exact);
			for (Int32 n = 0; n < frames.Count; n++)
			{
				PixelImage frame = frames[n];

				// The control of the picture: its time (in hundredths of a second) and its transparent color. A picture with
				// transparency is cleared before the next one, so that the pictures do not pile up.
				output.Write([0x21, 0xF9, 0x04]);
				output.WriteByte((Byte)(transparent ? 0x09 : 0x04));
				WriteUInt16(output, Math.Clamp((Int32)Math.Round(durations[n] / 10.0), 2, UInt16.MaxValue));
				output.WriteByte((Byte)Math.Max(0, transparentIndex));
				output.WriteByte(0);

				output.WriteByte(0x2C);
				WriteUInt16(output, 0);
				WriteUInt16(output, 0);
				WriteUInt16(output, width);
				WriteUInt16(output, height);
				output.WriteByte(0);

				Byte[] indices = new Byte[width * height];
				for (Int32 i = 0; i < indices.Length; i++)
				{
					Int32 offset = i * 4;
					indices[i] = frame.Pixels[offset + 3] < AlphaThreshold ? (Byte)transparentIndex : (Byte)indexOf(frame.Pixels, offset);
				}

				Int32 minimumCodeSize = Math.Max(2, tableBits);
				output.WriteByte((Byte)minimumCodeSize);
				WriteBlocks(output, Lzw(indices, minimumCodeSize));
			}

			output.WriteByte(0x3B);
			return output.ToArray();
		}

		private readonly record struct Color(Byte R, Byte G, Byte B);

		private static Boolean HasTransparency(PixelImage frame)
		{
			for (Int32 i = 3; i < frame.Pixels.Length; i += 4)
			{
				if (frame.Pixels[i] < AlphaThreshold)
					return true;
			}

			return false;
		}

		private static void WriteUInt16(Stream output, Int32 value)
		{
			output.WriteByte((Byte)(value & 0xFF));
			output.WriteByte((Byte)(value >> 8));
		}

		/// <summary>The key of a color in the histogram: its first <see cref="BinBits"/> bits of each channel.</summary>
		private static Int32 BinOf(Int32 red, Int32 green, Int32 blue)
		{
			const Int32 shift = 8 - BinBits;
			return ((red >> shift) << (2 * BinBits)) | ((green >> shift) << BinBits) | (blue >> shift);
		}

		/// <summary>The function that gives the index of the color of the pixel at an offset: exact for an exact palette, else the nearest color, found once for each bin.</summary>
		private static Func<Byte[], Int32, Int32> MakeIndexer(Color[] palette, Boolean exact)
		{
			if (exact)
			{
				Dictionary<Int32, Int32> exactIndex = [];
				for (Int32 i = 0; i < palette.Length; i++)
				{
					exactIndex[(palette[i].R << 16) | (palette[i].G << 8) | palette[i].B] = i;
				}

				return (pixels, offset) => exactIndex[(pixels[offset + 2] << 16) | (pixels[offset + 1] << 8) | pixels[offset]];
			}

			// Colors of the same bin go to the same index: the nearest color is looked for once for each of the 32768 bins, not for each pixel.
			Int32[] byBin = new Int32[1 << (3 * BinBits)];
			Array.Fill(byBin, -1);
			return (pixels, offset) =>
			{
				Int32 red = pixels[offset + 2];
				Int32 green = pixels[offset + 1];
				Int32 blue = pixels[offset];
				Int32 bin = BinOf(red, green, blue);
				if (byBin[bin] < 0)
					byBin[bin] = Nearest(palette, red, green, blue);

				return byBin[bin];
			};
		}

		private static Int32 Nearest(Color[] palette, Int32 red, Int32 green, Int32 blue)
		{
			Int32 best = 0;
			Int32 bestDistance = Int32.MaxValue;
			for (Int32 i = 0; i < palette.Length; i++)
			{
				Int32 dr = palette[i].R - red;
				Int32 dg = palette[i].G - green;
				Int32 db = palette[i].B - blue;
				Int32 distance = (dr * dr * 3) + (dg * dg * 4) + (db * db * 2);
				if (distance < bestDistance)
				{
					bestDistance = distance;
					best = i;
				}
			}

			return best;
		}

		/// <summary>The sum of the colors that fall in a bin of the histogram, and how many pixels they are.</summary>
		private struct Bin
		{
			public Int64 Red;
			public Int64 Green;
			public Int64 Blue;
			public Int64 Count;

			public readonly Int32 Channel(Int32 index) => (Int32)((index == 0 ? Red : index == 1 ? Green : Blue) / Count);
		}

		/// <summary>A group of bins that the median cut may cut again: its widest channel is known once, not each time.</summary>
		private sealed class Box
		{
			public Box(List<Bin> bins)
			{
				Bins = bins;
				for (Int32 channel = 0; channel < 3; channel++)
				{
					Int32 min = 255;
					Int32 max = 0;
					foreach (Bin bin in bins)
					{
						Int32 value = bin.Channel(channel);
						min = Math.Min(min, value);
						max = Math.Max(max, value);
					}

					if (max - min > Range)
					{
						Range = max - min;
						Channel = channel;
					}
				}
			}

			public List<Bin> Bins { get; }

			/// <summary>The widest range of one channel, and the channel (0 red, 1 green, 2 blue).</summary>
			public Int32 Range { get; }

			public Int32 Channel { get; }
		}

		/// <summary>
		/// The colors of the pictures when there are few enough (the palette is then exact), else the colors that stand for the most pixels:
		/// the pixels are counted in a histogram of 32768 bins and the box of bins with the widest range is cut at its median, over and over.
		/// </summary>
		private static (Color[] Palette, Boolean Exact) BuildPalette(IReadOnlyList<PixelImage> frames)
		{
			HashSet<Int32> exactColors = [];
			Bin[] bins = new Bin[1 << (3 * BinBits)];
			foreach (PixelImage frame in frames)
			{
				for (Int32 i = 0; i < frame.Pixels.Length; i += 4)
				{
					if (frame.Pixels[i + 3] < AlphaThreshold)
						continue;

					Int32 red = frame.Pixels[i + 2];
					Int32 green = frame.Pixels[i + 1];
					Int32 blue = frame.Pixels[i];
					if (exactColors.Count <= MaxColors)
						exactColors.Add((red << 16) | (green << 8) | blue);

					ref Bin bin = ref bins[BinOf(red, green, blue)];
					bin.Red += red;
					bin.Green += green;
					bin.Blue += blue;
					bin.Count++;
				}
			}

			if (exactColors.Count <= MaxColors)
				return (exactColors.Select(key => new Color((Byte)(key >> 16), (Byte)(key >> 8), (Byte)key)).ToArray(), true);

			List<Box> boxes = [new Box(bins.Where(bin => bin.Count > 0).ToList())];
			while (boxes.Count < MaxColors)
			{
				Box? widest = null;
				foreach (Box box in boxes)
				{
					if (box.Bins.Count >= 2 && (widest == null || box.Range > widest.Range))
						widest = box;
				}

				if (widest == null || widest.Range == 0)
					break;

				// Cut at the median: half of the pixels on each side, the bins being in the order of their color on the widest channel.
				List<Bin> ordered = widest.Bins.OrderBy(bin => bin.Channel(widest.Channel)).ToList();
				Int64 total = ordered.Sum(bin => bin.Count);
				Int64 seen = 0;
				Int32 cut = 1;
				for (Int32 i = 0; i < ordered.Count - 1; i++)
				{
					seen += ordered[i].Count;
					cut = i + 1;
					if (seen * 2 >= total)
						break;
				}

				boxes.Remove(widest);
				boxes.Add(new Box(ordered.GetRange(0, cut)));
				boxes.Add(new Box(ordered.GetRange(cut, ordered.Count - cut)));
			}

			Color[] palette = boxes.Select(box =>
			{
				Int64 count = box.Bins.Sum(bin => bin.Count);
				Int64 red = box.Bins.Sum(bin => bin.Red);
				Int64 green = box.Bins.Sum(bin => bin.Green);
				Int64 blue = box.Bins.Sum(bin => bin.Blue);
				return new Color((Byte)((red + (count / 2)) / count), (Byte)((green + (count / 2)) / count), (Byte)((blue + (count / 2)) / count));
			}).ToArray();
			return (palette, false);
		}

		/// <summary>
		/// The indices compressed by LZW as GIF does: codes that grow from one more than the size of the palette up to 12 bits, a code that
		/// says to start the table again, a code that says the end. The code gets one bit longer after the output that follows the moment the
		/// next free code reaches the limit of its size (the order of the reference encoders, which the decoders expect).
		/// </summary>
		private static Byte[] Lzw(Byte[] indices, Int32 minimumCodeSize)
		{
			Int32 clear = 1 << minimumCodeSize;
			Int32 end = clear + 1;
			List<Byte> output = [];
			UInt32 buffer = 0;
			Int32 bits = 0;
			Int32 runningCode = end + 1;
			Int32 runningBits = minimumCodeSize + 1;
			Int32 maxCode = 1 << runningBits;

			void Output(Int32 code)
			{
				buffer |= (UInt32)code << bits;
				bits += runningBits;
				while (bits >= 8)
				{
					output.Add((Byte)buffer);
					buffer >>= 8;
					bits -= 8;
				}

				if (runningCode >= maxCode && code <= 4095)
				{
					runningBits++;
					maxCode = 1 << runningBits;
				}
			}

			Dictionary<Int32, Int32> table = [];
			Output(clear);
			Int32 prefix = indices[0];
			for (Int32 i = 1; i < indices.Length; i++)
			{
				Int32 symbol = indices[i];
				Int32 key = (prefix << 8) | symbol;
				if (table.TryGetValue(key, out Int32 code))
				{
					prefix = code;
					continue;
				}

				Output(prefix);
				prefix = symbol;
				if (runningCode >= 4095)
				{
					// The table is full: it starts again.
					Output(clear);
					runningCode = end + 1;
					runningBits = minimumCodeSize + 1;
					maxCode = 1 << runningBits;
					table.Clear();
				}
				else
				{
					table[key] = runningCode++;
				}
			}

			Output(prefix);
			Output(end);
			if (bits > 0)
				output.Add((Byte)buffer);

			return output.ToArray();
		}

		private static void WriteBlocks(Stream output, Byte[] data)
		{
			for (Int32 position = 0; position < data.Length; position += 255)
			{
				Int32 length = Math.Min(255, data.Length - position);
				output.WriteByte((Byte)length);
				output.Write(data, position, length);
			}

			output.WriteByte(0);
		}
	}
}
