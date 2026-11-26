namespace DatExplorerIII.Formats.Graphics.WebP
{
	using System;
	using System.Collections.Generic;
	using System.IO;
	using System.Threading;

	/// <summary>
	/// Decodes the lossless pictures of WebP (VP8L): a header, transforms (predictor, color, green, palette), then pixels coded with
	/// prefix codes, back references and a cache of colors. The format is specified by RFC 9649.
	/// The decoding is a port of libwebp (BSD license, Copyright Google Inc.).
	/// </summary>
	internal sealed class Vp8lDecoder
	{
		private const Int32 NumLiteralCodes = 256;
		private const Int32 NumLengthCodes = 24;
		private const Int32 NumDistanceCodes = 40;
		private const Int32 MaxCodeLength = 15;
		private const Int32 MaxCacheBits = 11;

		private static readonly Byte[] CodeLengthCodeOrder = [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

		private readonly BitReader _bits;
		private readonly CancellationToken _token;

		private Vp8lDecoder(Byte[] data, Int32 start, Int32 length, CancellationToken token)
		{
			_bits = new BitReader(data, start, length);
			_token = token;
		}

		/// <summary>Reads the size of a picture of a VP8L chunk.</summary>
		/// <exception cref="InvalidDataException">The chunk is not a lossless picture.</exception>
		public static (Int32 Width, Int32 Height, Boolean HasAlpha) ReadHeader(Byte[] data, Int32 start, Int32 length)
		{
			if (length < 5 || data[start] != 0x2F)
				throw new InvalidDataException("This is not a lossless WebP picture.");

			UInt32 bits = BitConverter.ToUInt32(data, start + 1);
			Int32 width = (Int32)(bits & 0x3FFF) + 1;
			Int32 height = (Int32)((bits >> 14) & 0x3FFF) + 1;
			Boolean alpha = ((bits >> 28) & 1) != 0;
			if ((bits >> 29) != 0)
				throw new InvalidDataException("The version of the lossless picture is not read.");

			return (width, height, alpha);
		}

		/// <summary>Decodes a lossless picture (a VP8L chunk with its header) into pixels ARGB.</summary>
		/// <exception cref="InvalidDataException">The data is not a valid lossless picture.</exception>
		public static UInt32[] Decode(Byte[] data, Int32 start, Int32 length, out Int32 width, out Int32 height, CancellationToken cancellationToken = default)
		{
			(width, height, _) = ReadHeader(data, start, length);
			Vp8lDecoder decoder = new(data, start + 5, length - 5, cancellationToken);
			return decoder.DecodeMainImage(width, height);
		}

		/// <summary>Decodes the lossless stream that holds the alpha plane of a picture (it has no header: the size comes from the picture).</summary>
		public static UInt32[] DecodeHeaderless(Byte[] data, Int32 start, Int32 length, Int32 width, Int32 height, CancellationToken cancellationToken = default)
		{
			Vp8lDecoder decoder = new(data, start, length, cancellationToken);
			return decoder.DecodeMainImage(width, height);
		}

		private UInt32[] DecodeMainImage(Int32 width, Int32 height)
		{
			if ((Int64)width * height > 100L * 1024 * 1024)
				throw new InvalidDataException("The picture is too large.");

			return DecodeStream(width, height, true);
		}

		private enum TransformType
		{
			Predictor = 0,
			CrossColor = 1,
			SubtractGreen = 2,
			ColorIndexing = 3,
		}

		private sealed class Transform
		{
			public TransformType Type;
			public Int32 Bits;
			public Int32 Width;
			public UInt32[] Data = [];
		}

		private static Int32 SubSampleSize(Int32 size, Int32 bits) => (size + (1 << bits) - 1) >> bits;

		/// <summary>Decodes an image: the main one (with transforms) or a small one that serves as data (palette, predictors, groups of codes).</summary>
		private UInt32[] DecodeStream(Int32 xsize, Int32 ysize, Boolean isLevel0)
		{
			List<Transform> transforms = [];
			Int32 transformMask = 0;
			Int32 width = xsize;
			if (isLevel0)
			{
				while (_bits.ReadBits(1) != 0)
				{
					Transform transform = ReadTransform(ref width, ysize);
					Int32 flag = 1 << (Int32)transform.Type;
					if ((transformMask & flag) != 0)
						throw new InvalidDataException("A transform is used twice.");

					transformMask |= flag;
					transforms.Add(transform);
				}
			}

			Int32 cacheBits = 0;
			if (_bits.ReadBits(1) != 0)
			{
				cacheBits = (Int32)_bits.ReadBits(4);
				if (cacheBits is < 1 or > MaxCacheBits)
					throw new InvalidDataException("The cache of colors is impossible.");
			}

			Group[] groups = ReadGroups(width, ysize, cacheBits, isLevel0, out UInt32[]? groupImage, out Int32 groupBits);
			UInt32[] pixels = DecodePixels(width, ysize, cacheBits, groups, groupImage, groupBits);
			if (_bits.IsEnd && _bits.Overrun)
				throw new InvalidDataException("The picture is incomplete.");

			for (Int32 i = transforms.Count - 1; i >= 0; i--)
			{
				pixels = ApplyInverse(transforms[i], pixels, ysize, _token);
			}

			return pixels;
		}

		private Transform ReadTransform(ref Int32 xsize, Int32 ysize)
		{
			Transform transform = new() { Type = (TransformType)_bits.ReadBits(2), Width = xsize };
			switch (transform.Type)
			{
				case TransformType.Predictor:
				case TransformType.CrossColor:
					transform.Bits = (Int32)_bits.ReadBits(3) + 2;
					transform.Data = DecodeStream(SubSampleSize(xsize, transform.Bits), SubSampleSize(ysize, transform.Bits), false);
					break;
				case TransformType.ColorIndexing:
					Int32 colors = (Int32)_bits.ReadBits(8) + 1;
					Int32 bits = colors > 16 ? 0 : colors > 4 ? 1 : colors > 2 ? 2 : 3;
					xsize = SubSampleSize(xsize, bits);
					transform.Bits = bits;
					UInt32[] table = DecodeStream(colors, 1, false);
					// The colors are stored as differences from the previous one.
					UInt32[] map = new UInt32[1 << (8 >> bits)];
					if (map.Length < colors)
						map = new UInt32[colors];

					map[0] = table[0];
					for (Int32 i = 1; i < colors; i++)
					{
						map[i] = AddPixels(table[i], map[i - 1]);
					}

					transform.Data = map;
					break;
				default:
					break;
			}

			return transform;
		}

		private static UInt32 AddPixels(UInt32 a, UInt32 b)
		{
			UInt32 alphaGreen = (a & 0xFF00FF00u) + (b & 0xFF00FF00u);
			UInt32 redBlue = (a & 0x00FF00FFu) + (b & 0x00FF00FFu);
			return (alphaGreen & 0xFF00FF00u) | (redBlue & 0x00FF00FFu);
		}

		// ---- Prefix codes ----------------------------------------------------------------------------------------------------

		/// <summary>The five codes used to decode a pixel: green (with the lengths and the colors of the cache), red, blue, alpha and distance.</summary>
		private sealed class Group
		{
			public Prefix Green = null!;
			public Prefix Red = null!;
			public Prefix Blue = null!;
			public Prefix Alpha = null!;
			public Prefix Distance = null!;
		}

		private Group[] ReadGroups(Int32 xsize, Int32 ysize, Int32 cacheBits, Boolean allowImage, out UInt32[]? groupImage, out Int32 groupBits)
		{
			groupImage = null;
			groupBits = 0;
			Int32 groupCount = 1;
			Int32[]? mapping = null;
			if (allowImage && _bits.ReadBits(1) != 0)
			{
				groupBits = (Int32)_bits.ReadBits(3) + 2;
				Int32 imageWidth = SubSampleSize(xsize, groupBits);
				Int32 imageHeight = SubSampleSize(ysize, groupBits);
				UInt32[] image = DecodeStream(imageWidth, imageHeight, false);
				Int32 maximum = 0;
				for (Int32 i = 0; i < image.Length; i++)
				{
					image[i] = (image[i] >> 8) & 0xFFFF;
					maximum = Math.Max(maximum, (Int32)image[i] + 1);
				}

				// The groups that no block uses are read, but not kept.
				mapping = new Int32[maximum];
				Array.Fill(mapping, -1);
				groupCount = 0;
				for (Int32 i = 0; i < image.Length; i++)
				{
					Int32 group = (Int32)image[i];
					if (mapping[group] < 0)
						mapping[group] = groupCount++;

					image[i] = (UInt32)mapping[group];
				}

				groupImage = groupCount == 1 ? null : image;
				if (groupCount == 1)
					groupBits = 0;
			}

			Int32 totalGroups = mapping?.Length ?? 1;
			if ((Int64)totalGroups * 20 > ((Int64)_bits.BytesLeft * 8) + 64)
				throw new InvalidDataException("The groups of codes are impossible.");

			Group[] groups = new Group[groupCount];
			Int32[] lengths = new Int32[NumLiteralCodes + NumLengthCodes + (1 << MaxCacheBits)];
			for (Int32 i = 0; i < totalGroups; i++)
			{
				Int32 slot = mapping == null ? i : mapping[i];
				Group? group = slot < 0 ? null : new Group();
				for (Int32 j = 0; j < 5; j++)
				{
					Int32 alphabet = j switch
					{
						0 => NumLiteralCodes + NumLengthCodes + (cacheBits > 0 ? 1 << cacheBits : 0),
						4 => NumDistanceCodes,
						_ => NumLiteralCodes,
					};
					Prefix code = ReadPrefix(alphabet, lengths);
					if (group != null)
					{
						switch (j)
						{
							case 0: group.Green = code; break;
							case 1: group.Red = code; break;
							case 2: group.Blue = code; break;
							case 3: group.Alpha = code; break;
							default: group.Distance = code; break;
						}
					}
				}

				if (group != null)
					groups[slot] = group;
			}

			return groups;
		}

		private Prefix ReadPrefix(Int32 alphabetSize, Int32[] lengths)
		{
			Array.Clear(lengths);
			if (_bits.ReadBits(1) != 0)
			{
				// A code of one or two symbols, given directly.
				Int32 count = (Int32)_bits.ReadBits(1) + 1;
				Boolean eightBits = _bits.ReadBits(1) != 0;
				Int32 symbol = (Int32)_bits.ReadBits(eightBits ? 8 : 1);
				if (symbol >= alphabetSize)
					throw new InvalidDataException("The prefix code names an impossible symbol.");

				if (count == 1)
					return new Prefix(symbol);

				Int32 second = (Int32)_bits.ReadBits(8);
				if (second >= alphabetSize || second == symbol)
					throw new InvalidDataException("The prefix code names an impossible symbol.");

				return new Prefix(symbol, second);
			}
			else
			{
				Int32[] codeLengthLengths = new Int32[19];
				Int32 codes = (Int32)_bits.ReadBits(4) + 4;
				for (Int32 i = 0; i < codes; i++)
				{
					codeLengthLengths[CodeLengthCodeOrder[i]] = (Int32)_bits.ReadBits(3);
				}

				ReadCodeLengths(codeLengthLengths, alphabetSize, lengths);
			}

			if (_bits.Overrun)
				throw new InvalidDataException("The picture is incomplete.");

			return new Prefix(lengths, alphabetSize);
		}

		private void ReadCodeLengths(Int32[] codeLengthLengths, Int32 symbols, Int32[] lengths)
		{
			Prefix lengthCode = new(codeLengthLengths, 19);
			Int32 maxSymbol;
			if (_bits.ReadBits(1) != 0)
			{
				Int32 lengthBits = 2 + (2 * (Int32)_bits.ReadBits(3));
				maxSymbol = 2 + (Int32)_bits.ReadBits(lengthBits);
				if (maxSymbol > symbols)
					throw new InvalidDataException("The lengths of the codes are impossible.");
			}
			else
			{
				maxSymbol = symbols;
			}

			Int32 symbol = 0;
			Int32 previous = 8;
			while (symbol < symbols)
			{
				if (maxSymbol-- == 0)
					break;

				Int32 length = lengthCode.Decode(_bits);
				if (length < 16)
				{
					lengths[symbol++] = length;
					if (length != 0)
						previous = length;
				}
				else
				{
					Int32 slot = length - 16;
					Int32 repeat = (Int32)_bits.ReadBits(slot switch { 0 => 2, 1 => 3, _ => 7 }) + (slot switch { 0 => 3, 1 => 3, _ => 11 });
					if (symbol + repeat > symbols)
						throw new InvalidDataException("The lengths of the codes are impossible.");

					Int32 value = length == 16 ? previous : 0;
					while (repeat-- > 0)
					{
						lengths[symbol++] = value;
					}
				}

				if (_bits.Overrun)
					throw new InvalidDataException("The picture is incomplete.");
			}
		}

		/// <summary>
		/// A prefix code, read through two tables: the first one is indexed by the next 8 bits and gives the symbol of a short code at once,
		/// or tells which table of the second level to look in, indexed by the bits that follow, for a longer one. The codes are canonical:
		/// numbered in the order of their lengths, then of their symbols.
		/// </summary>
		private sealed class Prefix
		{
			private const Int32 RootBits = 8;

			/// <summary>A value of the table: the symbol and the length of its code ((symbol << 4) | length). Its size is the one the longest code needs, up to 8 bits.</summary>
			private readonly Int32[] _root = [];
			private readonly Int32 _rootBits;
			private readonly Int32[] _second = [];
			private readonly Int32 _secondBits;
			private readonly Int32 _single = -1;

			public Prefix(Int32 single)
			{
				_single = single;
			}

			public Prefix(Int32 first, Int32 second)
			{
				_rootBits = 1;
				_root = [(first << 4) | 1, (second << 4) | 1];
			}

			public Prefix(Int32[] lengths, Int32 size)
			{
				Int32[] count = new Int32[MaxCodeLength + 1];
				Int32 used = 0;
				Int32 last = 0;
				Int32 longest = 0;
				for (Int32 i = 0; i < size; i++)
				{
					if (lengths[i] > 0)
					{
						count[lengths[i]]++;
						used++;
						last = i;
						longest = Math.Max(longest, lengths[i]);
					}
				}

				if (used == 0)
					throw new InvalidDataException("A code has no symbol.");

				if (used == 1)
				{
					// One symbol: it takes no bit.
					_single = last;
					return;
				}

				Int32[] offsets = new Int32[MaxCodeLength + 2];
				Int32 left = 1;
				for (Int32 length = 1; length <= MaxCodeLength; length++)
				{
					left = (left << 1) - count[length];
					if (left < 0)
						throw new InvalidDataException("A code is over-subscribed.");

					offsets[length + 1] = offsets[length] + count[length];
				}

				if (left != 0)
					throw new InvalidDataException("A code is incomplete.");

				Int32[] symbols = new Int32[used];
				for (Int32 i = 0; i < size; i++)
				{
					if (lengths[i] > 0)
						symbols[offsets[lengths[i]]++] = i;
				}

				// A code of one symbol (above) has no table, and a code of short symbols a small one: a file that has thousands of groups of
				// codes does not take a table of 256 values for each of the five codes of each group.
				_rootBits = Math.Min(longest, RootBits);
				_root = new Int32[1 << _rootBits];
				_secondBits = Math.Max(0, longest - RootBits);
				Int32 secondSize = 1 << _secondBits;
				if (_secondBits > 0)
				{
					// A table of the second level for each group of long codes that start with the same 8 bits: at most one for each long code.
					Int32 longCodes = 0;
					for (Int32 length = RootBits + 1; length <= MaxCodeLength; length++)
					{
						longCodes += count[length];
					}

					_second = new Int32[Math.Min(1 << RootBits, longCodes) * secondSize];
				}

				Array.Fill(_root, -1);
				Int32 nextTable = 0;
				Int32 code = 0;
				Int32 index = 0;
				for (Int32 length = 1; length <= MaxCodeLength; length++)
				{
					for (Int32 k = 0; k < count[length]; k++)
					{
						Int32 reversed = Reverse(code, length);
						Int32 value = (symbols[index] << 4) | length;
						if (length <= RootBits)
						{
							for (Int32 fill = reversed; fill < 1 << _rootBits; fill += 1 << length)
						{
								_root[fill] = value;
							}
						}
						else
						{
							Int32 slot = reversed & ((1 << RootBits) - 1);
							if (_root[slot] == -1)
								_root[slot] = -(nextTable++) - 2;

							Int32 table = -_root[slot] - 2;
							for (Int32 fill = reversed >> RootBits; fill < secondSize; fill += 1 << (length - RootBits))
							{
								_second[(table * secondSize) + fill] = value;
							}
						}

						code++;
						index++;
					}

					code <<= 1;
				}
			}

			private static Int32 Reverse(Int32 code, Int32 length)
			{
				Int32 result = 0;
				for (Int32 i = 0; i < length; i++)
				{
					result = (result << 1) | ((code >> i) & 1);
				}

				return result;
			}

			public Int32 Decode(BitReader bits)
			{
				if (_single >= 0)
					return _single;

				UInt32 peek = bits.Peek(MaxCodeLength);
				Int32 entry = _root[peek & ((1 << _rootBits) - 1)];
				if (entry < -1)
					entry = _second[((-entry - 2) << _secondBits) + (Int32)((peek >> RootBits) & ((1u << _secondBits) - 1))];

				bits.Skip(entry & 15);
				return entry >> 4;
			}
		}

		// ---- Pixels ----------------------------------------------------------------------------------------------------------

		private UInt32[] DecodePixels(Int32 width, Int32 height, Int32 cacheBits, Group[] groups, UInt32[]? groupImage, Int32 groupBits)
		{
			Int32 total = width * height;
			UInt32[] data = new UInt32[total];
			UInt32[]? cache = cacheBits > 0 ? new UInt32[1 << cacheBits] : null;
			Int32 cacheShift = 32 - cacheBits;
			Int32 groupWidth = groupImage == null ? 0 : SubSampleSize(width, groupBits);
			Int32 position = 0;
			Int32 col = 0;
			Int32 row = 0;
			Group group = groups[0];

			_token.ThrowIfCancellationRequested();
			Int32 steps = 0;
			while (position < total)
			{
				if ((++steps & 0x3FFF) == 0)
					_token.ThrowIfCancellationRequested();

				if (groupImage != null)
					group = groups[groupImage[((row >> groupBits) * groupWidth) + (col >> groupBits)]];

				Int32 code = group.Green.Decode(_bits);
				if (code < NumLiteralCodes)
				{
					UInt32 red = (UInt32)group.Red.Decode(_bits);
					UInt32 blue = (UInt32)group.Blue.Decode(_bits);
					UInt32 alpha = (UInt32)group.Alpha.Decode(_bits);
					UInt32 argb = (alpha << 24) | (red << 16) | ((UInt32)code << 8) | blue;
					data[position++] = argb;
					if (cache != null)
						cache[(UInt32)(0x1E35A7BDu * argb) >> cacheShift] = argb;

					if (++col >= width)
					{
						col = 0;
						row++;
					}
				}
				else if (code < NumLiteralCodes + NumLengthCodes)
				{
					Int32 length = CopyValue(code - NumLiteralCodes);
					Int32 distanceSymbol = group.Distance.Decode(_bits);
					Int32 distance = PlaneCodeToDistance(width, CopyValue(distanceSymbol));
					if (position < distance || total - position < length)
						throw new InvalidDataException("A back reference of the picture is not valid.");

					for (Int32 i = 0; i < length; i++)
					{
						UInt32 argb = data[position - distance];
						data[position++] = argb;
						if (cache != null)
							cache[(UInt32)(0x1E35A7BDu * argb) >> cacheShift] = argb;
					}

					col += length;
					while (col >= width)
					{
						col -= width;
						row++;
					}

				}
				else
				{
					Int32 key = code - (NumLiteralCodes + NumLengthCodes);
					if (cache == null || key >= cache.Length)
						throw new InvalidDataException("The cache of colors is not valid.");

					UInt32 argb = cache[key];
					data[position++] = argb;
					cache[(UInt32)(0x1E35A7BDu * argb) >> cacheShift] = argb;
					if (++col >= width)
					{
						col = 0;
						row++;
					}
				}

				if (_bits.Overrun)
					throw new InvalidDataException("The picture is incomplete.");

			}

			return data;
		}

		/// <summary>The value of a prefix coded length or distance: the first symbols are the values, the others have extra bits.</summary>
		private Int32 CopyValue(Int32 symbol)
		{
			if (symbol < 4)
				return symbol + 1;

			Int32 extraBits = (symbol - 2) >> 1;
			Int32 offset = (2 + (symbol & 1)) << extraBits;
			return offset + (Int32)_bits.ReadBits(extraBits) + 1;
		}

		private static Int32 PlaneCodeToDistance(Int32 width, Int32 planeCode)
		{
			if (planeCode > 120)
				return planeCode - 120;

			Int32 code = WebPTables.CodeToPlane[planeCode - 1];
			Int32 distance = ((code >> 4) * width) + (8 - (code & 15));
			return distance >= 1 ? distance : 1;
		}

		// ---- Inverse transforms ----------------------------------------------------------------------------------------------

		private static UInt32[] ApplyInverse(Transform transform, UInt32[] pixels, Int32 height, CancellationToken token)
		{
			Int32 width = transform.Width;
			switch (transform.Type)
			{
				case TransformType.SubtractGreen:
					for (Int32 i = 0; i < pixels.Length; i++)
					{
						UInt32 argb = pixels[i];
						UInt32 green = (argb >> 8) & 0xFF;
						UInt32 redBlue = (((argb & 0x00FF00FFu) + ((green << 16) | green)) & 0x00FF00FFu);
						pixels[i] = (argb & 0xFF00FF00u) | redBlue;
					}

					return pixels;
				case TransformType.Predictor:
					InversePredictor(transform, pixels, width, height, token);
					return pixels;
				case TransformType.CrossColor:
					InverseCrossColor(transform, pixels, width, height, token);
					return pixels;
				default:
					return InverseColorIndexing(transform, pixels, width, height, token);
			}
		}

		private static UInt32[] InverseColorIndexing(Transform transform, UInt32[] packed, Int32 width, Int32 height, CancellationToken token)
		{
			UInt32[] output = new UInt32[width * height];
			Int32 bits = transform.Bits;
			Int32 packedWidth = SubSampleSize(width, bits);
			Int32 bitsPerPixel = 8 >> bits;
			Int32 mask = (1 << bitsPerPixel) - 1;
			UInt32[] map = transform.Data;
			for (Int32 y = 0; y < height; y++)
			{
				token.ThrowIfCancellationRequested();
				for (Int32 x = 0; x < width; x++)
				{
					UInt32 value = (packed[(y * packedWidth) + (x >> bits)] >> 8) & 0xFF;
					Int32 index = (Int32)(value >> ((x & ((1 << bits) - 1)) * bitsPerPixel)) & mask;
					output[(y * width) + x] = index < map.Length ? map[index] : 0;
				}
			}

			return output;
		}

		private static UInt32 Average2(UInt32 a, UInt32 b)
		{
			return (((a ^ b) & 0xFEFEFEFEu) >> 1) + (a & b);
		}

		private static Int32 Clip255(Int32 value) => value < 0 ? 0 : value > 255 ? 255 : value;

		private static UInt32 Select(UInt32 top, UInt32 left, UInt32 topLeft)
		{
			Int32 sum = 0;
			for (Int32 shift = 0; shift < 32; shift += 8)
			{
				Int32 a = (Int32)((top >> shift) & 0xFF);
				Int32 b = (Int32)((left >> shift) & 0xFF);
				Int32 c = (Int32)((topLeft >> shift) & 0xFF);
				sum += Math.Abs(b - c) - Math.Abs(a - c);
			}

			return sum <= 0 ? top : left;
		}

		private static UInt32 ClampedAddSubtractFull(UInt32 a, UInt32 b, UInt32 c)
		{
			UInt32 result = 0;
			for (Int32 shift = 0; shift < 32; shift += 8)
			{
				Int32 value = Clip255((Int32)((a >> shift) & 0xFF) + (Int32)((b >> shift) & 0xFF) - (Int32)((c >> shift) & 0xFF));
				result |= (UInt32)value << shift;
			}

			return result;
		}

		private static UInt32 ClampedAddSubtractHalf(UInt32 left, UInt32 top, UInt32 topLeft)
		{
			UInt32 average = Average2(left, top);
			UInt32 result = 0;
			for (Int32 shift = 0; shift < 32; shift += 8)
			{
				Int32 a = (Int32)((average >> shift) & 0xFF);
				Int32 b = (Int32)((topLeft >> shift) & 0xFF);
				result |= (UInt32)Clip255(a + ((a - b) / 2)) << shift;
			}

			return result;
		}

		private static UInt32 Predict(Int32 mode, UInt32 left, UInt32 top, UInt32 topLeft, UInt32 topRight)
		{
			return mode switch
			{
				1 => left,
				2 => top,
				3 => topRight,
				4 => topLeft,
				5 => Average2(Average2(left, topRight), top),
				6 => Average2(left, topLeft),
				7 => Average2(left, top),
				8 => Average2(topLeft, top),
				9 => Average2(top, topRight),
				10 => Average2(Average2(left, topLeft), Average2(top, topRight)),
				11 => Select(top, left, topLeft),
				12 => ClampedAddSubtractFull(left, top, topLeft),
				13 => ClampedAddSubtractHalf(left, top, topLeft),
				_ => 0xFF000000u,
			};
		}

		private static void InversePredictor(Transform transform, UInt32[] data, Int32 width, Int32 height, CancellationToken token)
		{
			Int32 bits = transform.Bits;
			Int32 modesWidth = SubSampleSize(width, bits);
			UInt32[] modes = transform.Data;

			data[0] = AddPixels(data[0], 0xFF000000u);
			for (Int32 x = 1; x < width; x++)
			{
				data[x] = AddPixels(data[x], data[x - 1]);
			}

			for (Int32 y = 1; y < height; y++)
			{
				token.ThrowIfCancellationRequested();
				Int32 row = y * width;
				data[row] = AddPixels(data[row], data[row - width]);
				for (Int32 x = 1; x < width; x++)
				{
					Int32 mode = (Int32)((modes[((y >> bits) * modesWidth) + (x >> bits)] >> 8) & 0xF);
					Int32 i = row + x;
					data[i] = AddPixels(data[i], Predict(mode, data[i - 1], data[i - width], data[i - width - 1], data[i - width + 1]));
				}
			}
		}

		private static Int32 ColorTransformDelta(SByte transformValue, SByte color) => (transformValue * color) >> 5;

		private static void InverseCrossColor(Transform transform, UInt32[] data, Int32 width, Int32 height, CancellationToken token)
		{
			Int32 bits = transform.Bits;
			Int32 blocksWidth = SubSampleSize(width, bits);
			UInt32[] elements = transform.Data;
			for (Int32 y = 0; y < height; y++)
			{
				token.ThrowIfCancellationRequested();
				for (Int32 x = 0; x < width; x++)
				{
					UInt32 element = elements[((y >> bits) * blocksWidth) + (x >> bits)];
					SByte greenToRed = (SByte)(element & 0xFF);
					SByte greenToBlue = (SByte)((element >> 8) & 0xFF);
					SByte redToBlue = (SByte)((element >> 16) & 0xFF);

					Int32 i = (y * width) + x;
					UInt32 argb = data[i];
					SByte green = (SByte)((argb >> 8) & 0xFF);
					Int32 red = (Int32)((argb >> 16) & 0xFF);
					Int32 blue = (Int32)(argb & 0xFF);
					red += ColorTransformDelta(greenToRed, green);
					red &= 0xFF;
					blue += ColorTransformDelta(greenToBlue, green);
					blue += ColorTransformDelta(redToBlue, (SByte)red);
					blue &= 0xFF;
					data[i] = (argb & 0xFF00FF00u) | ((UInt32)red << 16) | (UInt32)blue;
				}
			}
		}

		// ---- Bits ------------------------------------------------------------------------------------------------------------

		/// <summary>Reads the bits of a stream from the least significant bit of each byte.</summary>
		private sealed class BitReader
		{
			private readonly Byte[] _data;
			private readonly Int32 _end;
			private Int32 _position;
			private UInt64 _value;
			private Int32 _count;
			private Int32 _overrun;

			public BitReader(Byte[] data, Int32 start, Int32 length)
			{
				_data = data;
				_position = start;
				_end = start + length;
			}

			/// <summary>True when more bits were asked for than the stream holds.</summary>
			public Boolean Overrun => _overrun > 0;

			public Boolean IsEnd => _position >= _end && _count <= 0;

			public Int32 BytesLeft => (_end - _position) + (_count / 8);

			private void Fill()
			{
				while (_count <= 56 && _position < _end)
				{
					_value |= (UInt64)_data[_position++] << _count;
					_count += 8;
				}
			}

			/// <summary>The next bits, without taking them; the bits past the end of the stream are zeros.</summary>
			public UInt32 Peek(Int32 bits)
			{
				if (_count < bits)
					Fill();

				return (UInt32)(_value & ((1UL << bits) - 1));
			}

			public void Skip(Int32 bits)
			{
				if (_count < bits)
					Fill();

				if (_count < bits)
				{
					_overrun++;
					_value = 0;
					_count = 0;
					return;
				}

				_value >>= bits;
				_count -= bits;
			}

			public UInt32 ReadBits(Int32 bits)
			{
				if (bits == 0)
					return 0;

				UInt32 value = Peek(bits);
				Skip(bits);
				return value;
			}
		}
	}
}
