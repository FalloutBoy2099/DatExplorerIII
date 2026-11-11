namespace DatExplorerIII.Formats.Graphics.WebP
{
	using System;
	using System.IO;
	using System.Threading;

	/// <summary>
	/// Decodes the key frames of VP8 (the lossy pictures of WebP) into planes Y, U and V: a header, the modes of prediction of the
	/// macroblocks, the quantized coefficients (a bool-decoder with adaptive probabilities), the prediction and the inverse transforms,
	/// then the loop filter. The format is specified by RFC 6386; the order of the operations follows the reference decoder, so that the
	/// pixels are the same.
	/// The decoding is a port of libwebp (BSD license, Copyright Google Inc.).
	/// </summary>
	internal sealed class Vp8Decoder
	{
		private const Int32 Bps = 32;
		private const Int32 YOff = (Bps * 1) + 8;
		private const Int32 UOff = YOff + (Bps * 16) + Bps;
		private const Int32 VOff = UOff + 16;
		private const Int32 WorkSize = (Bps * 17) + (Bps * 9);

		// The modes of prediction: the modes of 4x4 blocks, and for the other blocks the same numbers.
		private const Int32 DcPred = 0;
		private const Int32 TmPred = 1;
		private const Int32 VPred = 2;
		private const Int32 HPred = 3;
		private const Int32 DcPredNoTop = 4;
		private const Int32 DcPredNoLeft = 5;
		private const Int32 DcPredNoTopLeft = 6;

		private static readonly Byte[] Bands = [0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0];
		private static readonly Byte[] Zigzag = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];
		private static readonly Int32[] Scan =
		[
			0 + (0 * Bps), 4 + (0 * Bps), 8 + (0 * Bps), 12 + (0 * Bps),
			0 + (4 * Bps), 4 + (4 * Bps), 8 + (4 * Bps), 12 + (4 * Bps),
			0 + (8 * Bps), 4 + (8 * Bps), 8 + (8 * Bps), 12 + (8 * Bps),
			0 + (12 * Bps), 4 + (12 * Bps), 8 + (12 * Bps), 12 + (12 * Bps),
		];

		private static readonly Byte[][] Cat3456 =
		[
			[173, 148, 140],
			[176, 155, 140, 135],
			[180, 157, 141, 134, 130],
			[254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129],
		];

		/// <summary>The decoded planes of a picture. The planes are as wide as whole macroblocks.</summary>
		public sealed class Frame
		{
			public Int32 Width;
			public Int32 Height;
			public Int32 YStride;
			public Int32 UvStride;
			public Byte[] Y = [];
			public Byte[] U = [];
			public Byte[] V = [];
		}

		private sealed class BoolReader
		{
			private readonly Byte[] _data;
			private readonly Int32 _end;
			private Int32 _position;
			private UInt64 _value;
			private UInt32 _range = 255 - 1;
			private Int32 _bits = -8;

			public BoolReader(Byte[] data, Int32 start, Int32 size)
			{
				_data = data;
				_position = start;
				_end = start + size;
				LoadNewBytes();
			}

			public Boolean Eof { get; private set; }

			private void LoadNewBytes()
			{
				if (_position < _end)
				{
					_bits += 8;
					_value = _data[_position++] | (_value << 8);
				}
				else if (!Eof)
				{
					_value <<= 8;
					_bits += 8;
					Eof = true;
				}
				else
				{
					_bits = 0;
				}
			}

			public Int32 GetBit(Int32 probability)
			{
				UInt32 range = _range;
				if (_bits < 0)
					LoadNewBytes();

				Int32 position = _bits;
				UInt32 split = (range * (UInt32)probability) >> 8;
				UInt32 value = (UInt32)(_value >> position);
				Int32 bit;
				if (value > split)
				{
					range -= split;
					_value -= (UInt64)(split + 1) << position;
					bit = 1;
				}
				else
				{
					range = split + 1;
					bit = 0;
				}

				Int32 shift = 7 ^ (31 - System.Numerics.BitOperations.LeadingZeroCount(range));
				range <<= shift;
				_bits -= shift;
				_range = range - 1;
				return bit;
			}

			public Int32 GetSigned(Int32 v)
			{
				if (_bits < 0)
					LoadNewBytes();

				Int32 position = _bits;
				UInt32 split = _range >> 1;
				UInt32 value = (UInt32)(_value >> position);
				Int32 mask = unchecked((Int32)(split - value)) >> 31;
				_bits -= 1;
				_range += unchecked((UInt32)mask);
				_range |= 1;
				_value -= (UInt64)((split + 1) & unchecked((UInt32)mask)) << position;
				return (v ^ mask) - mask;
			}

			public Int32 GetValue(Int32 bits)
			{
				Int32 value = 0;
				while (bits-- > 0)
				{
					value |= GetBit(0x80) << bits;
				}

				return value;
			}

			public Int32 GetSignedValue(Int32 bits)
			{
				Int32 value = GetValue(bits);
				return GetValue(1) != 0 ? -value : value;
			}
		}

		private sealed class QuantMatrix
		{
			public readonly Int32[] Y1 = new Int32[2];
			public readonly Int32[] Y2 = new Int32[2];
			public readonly Int32[] Uv = new Int32[2];
		}

		private struct FilterInfo
		{
			public Int32 Limit;
			public Int32 InnerLevel;
			public Int32 HevThreshold;
			public Boolean Inner;
		}

		private struct MacroblockData
		{
			public Boolean IsI4x4;
			public Int32 Segment;
			public Boolean Skip;
			public Int32 UvMode;
			public Boolean HasCoefficients;
		}

		private readonly Byte[] _data;
		private readonly CancellationToken _token;
		private BoolReader _br = null!;
		private readonly BoolReader[] _parts = new BoolReader[8];
		private Int32 _partsMinusOne;
		private Int32 _mbW;
		private Int32 _mbH;

		private Boolean _useSegment;
		private Boolean _updateMap;
		private Boolean _absoluteDelta = true;
		private readonly Int32[] _segmentQuantizer = new Int32[4];
		private readonly Int32[] _segmentFilter = new Int32[4];
		private readonly Byte[] _segmentProbs = [255, 255, 255];

		private Boolean _filterSimple;
		private Int32 _filterLevel;
		private Int32 _filterSharpness;
		private Boolean _useLfDelta;
		private readonly Int32[] _refLfDelta = new Int32[4];
		private readonly Int32[] _modeLfDelta = new Int32[4];
		private Int32 _filterType;

		private readonly QuantMatrix[] _quant = [new(), new(), new(), new()];
		private readonly Byte[] _proba = new Byte[4 * 8 * 3 * 11];
		private Boolean _useSkipProba;
		private Int32 _skipProba;
		private readonly FilterInfo[,] _filterStrengths = new FilterInfo[4, 2];

		private Vp8Decoder(Byte[] data, CancellationToken token)
		{
			_data = data;
			_token = token;
		}

		/// <summary>Decodes a VP8 frame (the content of a VP8 chunk).</summary>
		/// <exception cref="InvalidDataException">The data is not a valid frame, or not a key frame that is shown.</exception>
		public static Frame Decode(Byte[] data, Int32 start, Int32 size, CancellationToken cancellationToken = default)
		{
			Vp8Decoder decoder = new(data, cancellationToken);
			return decoder.Run(start, size);
		}

		/// <summary>Reads the size of a picture from the header of a VP8 frame.</summary>
		public static (Int32 Width, Int32 Height) ReadSize(Byte[] data, Int32 start, Int32 size)
		{
			if (size < 10 || data[start + 3] != 0x9D || data[start + 4] != 0x01 || data[start + 5] != 0x2A)
				throw new InvalidDataException("This is not a lossy WebP picture.");

			UInt32 bits = (UInt32)(data[start] | (data[start + 1] << 8) | (data[start + 2] << 16));
			if ((bits & 1) != 0)
				throw new InvalidDataException("The frame is not a key frame.");

			Int32 width = (data[start + 6] | (data[start + 7] << 8)) & 0x3FFF;
			Int32 height = (data[start + 8] | (data[start + 9] << 8)) & 0x3FFF;
			if (width == 0 || height == 0)
				throw new InvalidDataException("The size of the picture is impossible.");

			return (width, height);
		}

		private Frame Run(Int32 start, Int32 size)
		{
			(Int32 width, Int32 height) = ReadSize(_data, start, size);
			UInt32 bits = (UInt32)(_data[start] | (_data[start + 1] << 8) | (_data[start + 2] << 16));
			Int32 profile = (Int32)((bits >> 1) & 7);
			Boolean show = ((bits >> 4) & 1) != 0;
			Int32 partitionLength = (Int32)(bits >> 5);
			if (profile > 3 || !show)
				throw new InvalidDataException("The frame cannot be shown.");

			Int32 position = start + 10;
			Int32 left = size - 10;
			if (partitionLength > left)
				throw new InvalidDataException("The partition is too long.");

			_mbW = (width + 15) >> 4;
			_mbH = (height + 15) >> 4;
			_br = new BoolReader(_data, position, partitionLength);
			position += partitionLength;
			left -= partitionLength;

			_br.GetValue(1); // color space
			_br.GetValue(1); // clamping type
			ParseSegmentHeader();
			ParseFilterHeader();
			ParsePartitions(position, left);
			ParseQuant();
			_br.GetValue(1); // update of the probabilities: ignored
			ParseProba();
			PrecomputeFilterStrengths();

			Frame frame = new()
			{
				Width = width,
				Height = height,
				YStride = _mbW * 16,
				UvStride = _mbW * 8,
			};
			frame.Y = new Byte[frame.YStride * _mbH * 16];
			frame.U = new Byte[frame.UvStride * _mbH * 8];
			frame.V = new Byte[frame.UvStride * _mbH * 8];

			DecodeFrame(frame);
			if (_filterType > 0)
				Filter(frame);

			return frame;
		}

		private void ParseSegmentHeader()
		{
			_useSegment = _br.GetValue(1) != 0;
			if (_useSegment)
			{
				_updateMap = _br.GetValue(1) != 0;
				if (_br.GetValue(1) != 0)
				{
					_absoluteDelta = _br.GetValue(1) != 0;
					for (Int32 s = 0; s < 4; s++)
					{
						_segmentQuantizer[s] = _br.GetValue(1) != 0 ? _br.GetSignedValue(7) : 0;
					}

					for (Int32 s = 0; s < 4; s++)
					{
						_segmentFilter[s] = _br.GetValue(1) != 0 ? _br.GetSignedValue(6) : 0;
					}
				}

				if (_updateMap)
				{
					for (Int32 s = 0; s < 3; s++)
					{
						_segmentProbs[s] = _br.GetValue(1) != 0 ? (Byte)_br.GetValue(8) : (Byte)255;
					}
				}
			}
			else
			{
				_updateMap = false;
			}

			if (_br.Eof)
				throw new InvalidDataException("The header of the segments is incomplete.");
		}

		private void ParseFilterHeader()
		{
			_filterSimple = _br.GetValue(1) != 0;
			_filterLevel = _br.GetValue(6);
			_filterSharpness = _br.GetValue(3);
			_useLfDelta = _br.GetValue(1) != 0;
			if (_useLfDelta && _br.GetValue(1) != 0)
			{
				for (Int32 i = 0; i < 4; i++)
				{
					if (_br.GetValue(1) != 0)
						_refLfDelta[i] = _br.GetSignedValue(6);
				}

				for (Int32 i = 0; i < 4; i++)
				{
					if (_br.GetValue(1) != 0)
						_modeLfDelta[i] = _br.GetSignedValue(6);
				}
			}

			_filterType = _filterLevel == 0 ? 0 : _filterSimple ? 1 : 2;
			if (_br.Eof)
				throw new InvalidDataException("The header of the filter is incomplete.");
		}

		private void ParsePartitions(Int32 start, Int32 size)
		{
			_partsMinusOne = (1 << _br.GetValue(2)) - 1;
			Int32 last = _partsMinusOne;
			if (size < 3 * last)
				throw new InvalidDataException("The partitions are incomplete.");

			Int32 partStart = start + (last * 3);
			Int32 sizeLeft = size - (last * 3);
			for (Int32 p = 0; p < last; p++)
			{
				Int32 partSize = _data[start + (p * 3)] | (_data[start + (p * 3) + 1] << 8) | (_data[start + (p * 3) + 2] << 16);
				if (partSize > sizeLeft)
					partSize = sizeLeft;

				_parts[p] = new BoolReader(_data, partStart, partSize);
				partStart += partSize;
				sizeLeft -= partSize;
			}

			_parts[last] = new BoolReader(_data, partStart, sizeLeft);
			if (partStart >= start + size)
				throw new InvalidDataException("The partitions are incomplete.");
		}

		private static Int32 Clip(Int32 value, Int32 max) => value < 0 ? 0 : value > max ? max : value;

		private void ParseQuant()
		{
			Int32 baseQ0 = _br.GetValue(7);
			Int32 dqy1Dc = _br.GetValue(1) != 0 ? _br.GetSignedValue(4) : 0;
			Int32 dqy2Dc = _br.GetValue(1) != 0 ? _br.GetSignedValue(4) : 0;
			Int32 dqy2Ac = _br.GetValue(1) != 0 ? _br.GetSignedValue(4) : 0;
			Int32 dquvDc = _br.GetValue(1) != 0 ? _br.GetSignedValue(4) : 0;
			Int32 dquvAc = _br.GetValue(1) != 0 ? _br.GetSignedValue(4) : 0;

			for (Int32 i = 0; i < 4; i++)
			{
				Int32 q;
				if (_useSegment)
				{
					q = _segmentQuantizer[i];
					if (!_absoluteDelta)
						q += baseQ0;
				}
				else if (i > 0)
				{
					Array.Copy(_quant[0].Y1, _quant[i].Y1, 2);
					Array.Copy(_quant[0].Y2, _quant[i].Y2, 2);
					Array.Copy(_quant[0].Uv, _quant[i].Uv, 2);
					continue;
				}
				else
				{
					q = baseQ0;
				}

				QuantMatrix m = _quant[i];
				m.Y1[0] = WebPTables.DcTable[Clip(q + dqy1Dc, 127)];
				m.Y1[1] = WebPTables.AcTable[Clip(q + 0, 127)];
				m.Y2[0] = WebPTables.DcTable[Clip(q + dqy2Dc, 127)] * 2;
				m.Y2[1] = (WebPTables.AcTable[Clip(q + dqy2Ac, 127)] * 101581) >> 16;
				if (m.Y2[1] < 8)
					m.Y2[1] = 8;

				m.Uv[0] = WebPTables.DcTable[Clip(q + dquvDc, 117)];
				m.Uv[1] = WebPTables.AcTable[Clip(q + dquvAc, 127)];
			}
		}

		private void ParseProba()
		{
			ReadOnlySpan<Byte> update = WebPTables.CoeffsUpdateProba;
			ReadOnlySpan<Byte> defaults = WebPTables.CoeffsProba0;
			for (Int32 i = 0; i < _proba.Length; i++)
			{
				_proba[i] = _br.GetBit(update[i]) != 0 ? (Byte)_br.GetValue(8) : defaults[i];
			}

			_useSkipProba = _br.GetValue(1) != 0;
			if (_useSkipProba)
				_skipProba = _br.GetValue(8);
		}

		private void PrecomputeFilterStrengths()
		{
			if (_filterType == 0)
				return;

			for (Int32 s = 0; s < 4; s++)
			{
				Int32 baseLevel;
				if (_useSegment)
				{
					baseLevel = _segmentFilter[s];
					if (!_absoluteDelta)
						baseLevel += _filterLevel;
				}
				else
				{
					baseLevel = _filterLevel;
				}

				for (Int32 i4x4 = 0; i4x4 <= 1; i4x4++)
				{
					Int32 level = baseLevel;
					if (_useLfDelta)
					{
						level += _refLfDelta[0];
						if (i4x4 != 0)
							level += _modeLfDelta[0];
					}

					level = level < 0 ? 0 : level > 63 ? 63 : level;
					FilterInfo info = default;
					if (level > 0)
					{
						Int32 ilevel = level;
						if (_filterSharpness > 0)
						{
							ilevel >>= _filterSharpness > 4 ? 2 : 1;
							if (ilevel > 9 - _filterSharpness)
								ilevel = 9 - _filterSharpness;
						}

						if (ilevel < 1)
							ilevel = 1;

						info.InnerLevel = ilevel;
						info.Limit = (2 * level) + ilevel;
						info.HevThreshold = level >= 40 ? 2 : level >= 15 ? 1 : 0;
					}

					info.Inner = i4x4 != 0;
					_filterStrengths[s, i4x4] = info;
				}
			}
		}

		// ---- Macroblocks -----------------------------------------------------------------------------------------------------

		private Byte[] _intraTop = [];
		private readonly Byte[] _intraLeft = new Byte[4];
		private Byte[] _topNz = [];
		private Byte[] _topNzDc = [];
		private Int32 _leftNz;
		private Int32 _leftNzDc;
		private MacroblockData[] _blocks = [];
		private Byte[][] _modes = [];
		private Int16[][] _coeffs = [];
		private FilterInfo[] _filterInfo = [];

		private void DecodeFrame(Frame frame)
		{
			_intraTop = new Byte[4 * _mbW];
			_topNz = new Byte[_mbW];
			_topNzDc = new Byte[_mbW];
			_blocks = new MacroblockData[_mbW];
			_modes = new Byte[_mbW][];
			_coeffs = new Int16[_mbW][];
			for (Int32 i = 0; i < _mbW; i++)
			{
				_modes[i] = new Byte[16];
				_coeffs[i] = new Int16[384];
			}

			_filterInfo = new FilterInfo[_mbW * _mbH];
			Byte[] topY = new Byte[_mbW * 16];
			Byte[] topU = new Byte[_mbW * 8];
			Byte[] topV = new Byte[_mbW * 8];
			Byte[] work = new Byte[WorkSize];

			for (Int32 mbY = 0; mbY < _mbH; mbY++)
			{
				_token.ThrowIfCancellationRequested();
				BoolReader tokens = _parts[mbY & _partsMinusOne];
				Array.Clear(_intraLeft);
				for (Int32 mbX = 0; mbX < _mbW; mbX++)
				{
					ParseIntraMode(mbX);
				}

				if (_br.Eof)
					throw new InvalidDataException("The first partition is incomplete.");

				_leftNz = 0;
				_leftNzDc = 0;
				for (Int32 mbX = 0; mbX < _mbW; mbX++)
				{
					DecodeMacroblock(mbX, tokens);
					if (tokens.Eof)
						throw new InvalidDataException("The picture is incomplete.");

					if (_filterType > 0)
					{
						FilterInfo info = _filterStrengths[_blocks[mbX].Segment, _blocks[mbX].IsI4x4 ? 1 : 0];
						info.Inner |= _blocks[mbX].HasCoefficients;
						_filterInfo[(mbY * _mbW) + mbX] = info;
					}
				}

				ReconstructRow(frame, mbY, work, topY, topU, topV);
			}
		}

		private void ParseIntraMode(Int32 mbX)
		{
			ref MacroblockData block = ref _blocks[mbX];
			Int32 top = 4 * mbX;
			if (_updateMap)
			{
				block.Segment = _br.GetBit(_segmentProbs[0]) == 0 ? _br.GetBit(_segmentProbs[1]) : _br.GetBit(_segmentProbs[2]) + 2;
			}
			else
			{
				block.Segment = 0;
			}

			if (_useSkipProba)
				block.Skip = _br.GetBit(_skipProba) != 0;

			block.IsI4x4 = _br.GetBit(145) == 0;
			Byte[] modes = _modes[mbX];
			if (!block.IsI4x4)
			{
				Int32 yMode = _br.GetBit(156) != 0
					? (_br.GetBit(128) != 0 ? TmPred : HPred)
					: (_br.GetBit(163) != 0 ? VPred : DcPred);
				modes[0] = (Byte)yMode;
				for (Int32 i = 0; i < 4; i++)
				{
					_intraTop[top + i] = (Byte)yMode;
					_intraLeft[i] = (Byte)yMode;
				}
			}
			else
			{
				ReadOnlySpan<Byte> probabilities = WebPTables.BModesProba;
				Int32 index = 0;
				for (Int32 y = 0; y < 4; y++)
				{
					Int32 yMode = _intraLeft[y];
					for (Int32 x = 0; x < 4; x++)
					{
						ReadOnlySpan<Byte> prob = probabilities.Slice(((_intraTop[top + x] * 10) + yMode) * 9, 9);
						yMode = _br.GetBit(prob[0]) == 0 ? 0
							: _br.GetBit(prob[1]) == 0 ? 1
							: _br.GetBit(prob[2]) == 0 ? 2
							: _br.GetBit(prob[3]) == 0
								? (_br.GetBit(prob[4]) == 0 ? 3 : (_br.GetBit(prob[5]) == 0 ? 4 : 5))
								: (_br.GetBit(prob[6]) == 0 ? 6 : (_br.GetBit(prob[7]) == 0 ? 7 : (_br.GetBit(prob[8]) == 0 ? 8 : 9)));
						_intraTop[top + x] = (Byte)yMode;
					}

					for (Int32 x = 0; x < 4; x++)
					{
						modes[index++] = _intraTop[top + x];
					}

					_intraLeft[y] = (Byte)yMode;
				}
			}

			block.UvMode = _br.GetBit(142) == 0 ? DcPred
				: _br.GetBit(114) == 0 ? VPred
				: _br.GetBit(183) != 0 ? TmPred : HPred;
		}

		// ---- Coefficients ----------------------------------------------------------------------------------------------------

		private static Int32 ProbaIndex(Int32 type, Int32 band, Int32 context) => ((((type * 8) + band) * 3) + context) * 11;

		private Int32 GetLargeValue(BoolReader br, Int32 p)
		{
			Int32 v;
			if (br.GetBit(_proba[p + 3]) == 0)
			{
				v = br.GetBit(_proba[p + 4]) == 0 ? 2 : 3 + br.GetBit(_proba[p + 5]);
			}
			else if (br.GetBit(_proba[p + 6]) == 0)
			{
				if (br.GetBit(_proba[p + 7]) == 0)
				{
					v = 5 + br.GetBit(159);
				}
				else
				{
					v = 7 + (2 * br.GetBit(165));
					v += br.GetBit(145);
				}
			}
			else
			{
				Int32 bit1 = br.GetBit(_proba[p + 8]);
				Int32 bit0 = br.GetBit(_proba[p + 9 + bit1]);
				Int32 category = (2 * bit1) + bit0;
				v = 0;
				foreach (Byte probability in Cat3456[category])
				{
					v += v + br.GetBit(probability);
				}

				v += 3 + (8 << category);
			}

			return v;
		}

		/// <summary>Reads the coefficients of a block; returns the position of the last non-zero coefficient plus one.</summary>
		private Int32 GetCoeffs(BoolReader br, Int32 type, Int32 context, Int32[] dq, Int32 n, Int16[] output, Int32 offset)
		{
			Int32 p = ProbaIndex(type, Bands[n], context);
			for (; n < 16; n++)
			{
				if (br.GetBit(_proba[p]) == 0)
					return n;

				while (br.GetBit(_proba[p + 1]) == 0)
				{
					p = ProbaIndex(type, Bands[++n], 0);
					if (n == 16)
						return 16;
				}

				Int32 next = ProbaIndex(type, Bands[n + 1], 0);
				Int32 v;
				if (br.GetBit(_proba[p + 2]) == 0)
				{
					v = 1;
					p = next + 11;
				}
				else
				{
					v = GetLargeValue(br, p);
					p = next + 22;
				}

				output[offset + Zigzag[n]] = (Int16)(br.GetSigned(v) * dq[n > 0 ? 1 : 0]);
			}

			return 16;
		}

		private static void TransformWht(Int32[] dc, Int16[] output)
		{
			Span<Int32> tmp = stackalloc Int32[16];
			for (Int32 i = 0; i < 4; i++)
			{
				Int32 a0 = dc[0 + i] + dc[12 + i];
				Int32 a1 = dc[4 + i] + dc[8 + i];
				Int32 a2 = dc[4 + i] - dc[8 + i];
				Int32 a3 = dc[0 + i] - dc[12 + i];
				tmp[0 + i] = a0 + a1;
				tmp[8 + i] = a0 - a1;
				tmp[4 + i] = a3 + a2;
				tmp[12 + i] = a3 - a2;
			}

			Int32 o = 0;
			for (Int32 i = 0; i < 4; i++)
			{
				Int32 dcValue = tmp[0 + (i * 4)] + 3;
				Int32 a0 = dcValue + tmp[3 + (i * 4)];
				Int32 a1 = tmp[1 + (i * 4)] + tmp[2 + (i * 4)];
				Int32 a2 = tmp[1 + (i * 4)] - tmp[2 + (i * 4)];
				Int32 a3 = dcValue - tmp[3 + (i * 4)];
				output[o + 0] = (Int16)((a0 + a1) >> 3);
				output[o + 16] = (Int16)((a3 + a2) >> 3);
				output[o + 32] = (Int16)((a0 - a1) >> 3);
				output[o + 48] = (Int16)((a3 - a2) >> 3);
				o += 64;
			}
		}

		private void DecodeMacroblock(Int32 mbX, BoolReader tokens)
		{
			ref MacroblockData block = ref _blocks[mbX];
			Boolean skip = _useSkipProba && block.Skip;
			if (!skip)
			{
				skip = ParseResiduals(mbX, tokens);
			}
			else
			{
				_leftNz = 0;
				_topNz[mbX] = 0;
				if (!block.IsI4x4)
				{
					_leftNzDc = 0;
					_topNzDc[mbX] = 0;
				}

				Array.Clear(_coeffs[mbX]);
			}

			block.HasCoefficients = !skip;
		}

		/// <summary>Reads the coefficients of a macroblock; returns true when there is none.</summary>
		private Boolean ParseResiduals(Int32 mbX, BoolReader tokens)
		{
			ref MacroblockData block = ref _blocks[mbX];
			QuantMatrix q = _quant[block.Segment];
			Int16[] dst = _coeffs[mbX];
			Array.Clear(dst);
			Int32 offset = 0;
			Boolean nonZero = false;
			Int32 first;
			Int32 acType;

			if (!block.IsI4x4)
			{
				Int16[] dcCoeffs = new Int16[16];
				Int32 context = _topNzDc[mbX] + _leftNzDc;
				Int32 nz = GetCoeffs(tokens, 1, context, q.Y2, 0, dcCoeffs, 0);
				_leftNzDc = nz > 0 ? 1 : 0;
				_topNzDc[mbX] = (Byte)_leftNzDc;
				if (nz > 1)
				{
					Int32[] dcInput = new Int32[16];
					for (Int32 i = 0; i < 16; i++)
					{
						dcInput[i] = dcCoeffs[i];
					}

					TransformWht(dcInput, dst);
				}
				else
				{
					Int32 dc0 = (dcCoeffs[0] + 3) >> 3;
					for (Int32 i = 0; i < 16 * 16; i += 16)
					{
						dst[i] = (Int16)dc0;
					}
				}

				first = 1;
				acType = 0;
			}
			else
			{
				first = 0;
				acType = 3;
			}

			Int32 tnz = _topNz[mbX] & 0x0F;
			Int32 lnz = _leftNz & 0x0F;
			for (Int32 y = 0; y < 4; y++)
			{
				Int32 l = lnz & 1;
				for (Int32 x = 0; x < 4; x++)
				{
					Int32 context = l + (tnz & 1);
					Int32 nz = GetCoeffs(tokens, acType, context, q.Y1, first, dst, offset);
					l = nz > first ? 1 : 0;
					tnz = (tnz >> 1) | (l << 7);
					nonZero |= nz > 1 || dst[offset] != 0;
					offset += 16;
				}

				tnz >>= 4;
				lnz = (lnz >> 1) | (l << 7);
			}

			Int32 outTnz = tnz;
			Int32 outLnz = lnz >> 4;

			for (Int32 ch = 0; ch < 4; ch += 2)
			{
				tnz = _topNz[mbX] >> (4 + ch);
				lnz = _leftNz >> (4 + ch);
				for (Int32 y = 0; y < 2; y++)
				{
					Int32 l = lnz & 1;
					for (Int32 x = 0; x < 2; x++)
					{
						Int32 context = l + (tnz & 1);
						Int32 nz = GetCoeffs(tokens, 2, context, q.Uv, 0, dst, offset);
						l = nz > 0 ? 1 : 0;
						tnz = (tnz >> 1) | (l << 3);
						nonZero |= nz > 1 || dst[offset] != 0;
						offset += 16;
					}

					tnz >>= 2;
					lnz = (lnz >> 1) | (l << 5);
				}

				outTnz |= (tnz << 4) << ch;
				outLnz |= (lnz & 0xF0) << ch;
			}

			_topNz[mbX] = (Byte)outTnz;
			_leftNz = outLnz;
			return !nonZero;
		}

		// ---- Reconstruction --------------------------------------------------------------------------------------------------

		private static Byte Clip8(Int32 value) => (Byte)(value < 0 ? 0 : value > 255 ? 255 : value);

		private static Int32 Mul1(Int32 a) => (((a * 20091) >> 16) + a);

		private static Int32 Mul2(Int32 a) => (a * 35468) >> 16;

		private static void Store(Byte[] dst, Int32 offset, Int32 x, Int32 y, Int32 v)
		{
			Int32 i = offset + x + (y * Bps);
			dst[i] = Clip8(dst[i] + (v >> 3));
		}

		/// <summary>The inverse transform of a block of 4x4 coefficients, added to the prediction.</summary>
		private static void Transform(Int16[] input, Int32 inOffset, Byte[] dst, Int32 offset)
		{
			Span<Int32> c = stackalloc Int32[16];
			Int32 tmp = 0;
			for (Int32 i = 0; i < 4; i++)
			{
				Int32 a = input[inOffset + i] + input[inOffset + i + 8];
				Int32 b = input[inOffset + i] - input[inOffset + i + 8];
				Int32 cc = Mul2(input[inOffset + i + 4]) - Mul1(input[inOffset + i + 12]);
				Int32 d = Mul1(input[inOffset + i + 4]) + Mul2(input[inOffset + i + 12]);
				c[tmp + 0] = a + d;
				c[tmp + 1] = b + cc;
				c[tmp + 2] = b - cc;
				c[tmp + 3] = a - d;
				tmp += 4;
			}

			for (Int32 i = 0; i < 4; i++)
			{
				Int32 dc = c[i] + 4;
				Int32 a = dc + c[i + 8];
				Int32 b = dc - c[i + 8];
				Int32 cc = Mul2(c[i + 4]) - Mul1(c[i + 12]);
				Int32 d = Mul1(c[i + 4]) + Mul2(c[i + 12]);
				Int32 row = offset + (i * Bps);
				Store(dst, row, 0, 0, a + d);
				Store(dst, row, 1, 0, b + cc);
				Store(dst, row, 2, 0, b - cc);
				Store(dst, row, 3, 0, a - d);
			}
		}

		private static void DoTransform(Int16[] coeffs, Int32 coeffOffset, Byte[] dst, Int32 offset)
		{
			for (Int32 i = 0; i < 16; i++)
			{
				if (coeffs[coeffOffset + i] != 0)
				{
					Transform(coeffs, coeffOffset, dst, offset);
					return;
				}
			}
		}

		private static Int32 CheckMode(Int32 mbX, Int32 mbY, Int32 mode)
		{
			if (mode != DcPred)
				return mode;

			if (mbX == 0)
				return mbY == 0 ? DcPredNoTopLeft : DcPredNoLeft;

			return mbY == 0 ? DcPredNoTop : DcPred;
		}

		private void ReconstructRow(Frame frame, Int32 mbY, Byte[] work, Byte[] topY, Byte[] topU, Byte[] topV)
		{
			Array.Clear(work);
			for (Int32 j = 0; j < 16; j++)
			{
				work[YOff + (j * Bps) - 1] = 129;
			}

			for (Int32 j = 0; j < 8; j++)
			{
				work[UOff + (j * Bps) - 1] = 129;
				work[VOff + (j * Bps) - 1] = 129;
			}

			if (mbY > 0)
			{
				work[YOff - 1 - Bps] = work[UOff - 1 - Bps] = work[VOff - 1 - Bps] = 129;
			}
			else
			{
				Array.Fill(work, (Byte)127, YOff - Bps - 1, 16 + 4 + 1);
				Array.Fill(work, (Byte)127, UOff - Bps - 1, 8 + 1);
				Array.Fill(work, (Byte)127, VOff - Bps - 1, 8 + 1);
			}

			for (Int32 mbX = 0; mbX < _mbW; mbX++)
			{
				ref MacroblockData block = ref _blocks[mbX];
				Int16[] coeffs = _coeffs[mbX];

				if (mbX > 0)
				{
					for (Int32 j = -1; j < 16; j++)
					{
						Array.Copy(work, YOff + (j * Bps) + 12, work, YOff + (j * Bps) - 4, 4);
					}

					for (Int32 j = -1; j < 8; j++)
					{
						Array.Copy(work, UOff + (j * Bps) + 4, work, UOff + (j * Bps) - 4, 4);
						Array.Copy(work, VOff + (j * Bps) + 4, work, VOff + (j * Bps) - 4, 4);
					}
				}

				if (mbY > 0)
				{
					Array.Copy(topY, mbX * 16, work, YOff - Bps, 16);
					Array.Copy(topU, mbX * 8, work, UOff - Bps, 8);
					Array.Copy(topV, mbX * 8, work, VOff - Bps, 8);
				}

				if (block.IsI4x4)
				{
					Int32 topRight = YOff - Bps + 16;
					if (mbY > 0)
					{
						if (mbX >= _mbW - 1)
							Array.Fill(work, topY[(mbX * 16) + 15], topRight, 4);
						else
							Array.Copy(topY, (mbX + 1) * 16, work, topRight, 4);
					}

					for (Int32 k = 1; k <= 3; k++)
					{
						Array.Copy(work, topRight, work, topRight + (4 * Bps * k), 4);
					}

					Byte[] modes = _modes[mbX];
					for (Int32 n = 0; n < 16; n++)
					{
						Int32 dst = YOff + Scan[n];
						PredictLuma4(modes[n], work, dst);
						DoTransform(coeffs, n * 16, work, dst);
					}
				}
				else
				{
					PredictLuma16(CheckMode(mbX, mbY, _modes[mbX][0]), work, YOff);
					for (Int32 n = 0; n < 16; n++)
					{
						DoTransform(coeffs, n * 16, work, YOff + Scan[n]);
					}
				}

				Int32 uvMode = CheckMode(mbX, mbY, block.UvMode);
				PredictChroma8(uvMode, work, UOff);
				PredictChroma8(uvMode, work, VOff);
				for (Int32 n = 0; n < 4; n++)
				{
					Int32 delta = ((n >> 1) * 4 * Bps) + ((n & 1) * 4);
					DoTransform(coeffs, (16 + n) * 16, work, UOff + delta);
					DoTransform(coeffs, (20 + n) * 16, work, VOff + delta);
				}

				if (mbY < _mbH - 1)
				{
					Array.Copy(work, YOff + (15 * Bps), topY, mbX * 16, 16);
					Array.Copy(work, UOff + (7 * Bps), topU, mbX * 8, 8);
					Array.Copy(work, VOff + (7 * Bps), topV, mbX * 8, 8);
				}

				// The pixels before the loop filter go to the planes.
				for (Int32 j = 0; j < 16; j++)
				{
					Array.Copy(work, YOff + (j * Bps), frame.Y, (((mbY * 16) + j) * frame.YStride) + (mbX * 16), 16);
				}

				for (Int32 j = 0; j < 8; j++)
				{
					Array.Copy(work, UOff + (j * Bps), frame.U, (((mbY * 8) + j) * frame.UvStride) + (mbX * 8), 8);
					Array.Copy(work, VOff + (j * Bps), frame.V, (((mbY * 8) + j) * frame.UvStride) + (mbX * 8), 8);
				}
			}
		}

		// ---- Predictors ------------------------------------------------------------------------------------------------------

		private static void TrueMotion(Byte[] b, Int32 dst, Int32 size)
		{
			Int32 top = dst - Bps;
			Int32 topLeft = b[top - 1];
			for (Int32 y = 0; y < size; y++)
			{
				Int32 left = b[dst - 1];
				for (Int32 x = 0; x < size; x++)
				{
					b[dst + x] = Clip8(left + b[top + x] - topLeft);
				}

				dst += Bps;
			}
		}

		private static void Fill(Byte[] b, Int32 dst, Int32 size, Int32 value)
		{
			for (Int32 j = 0; j < size; j++)
			{
				Array.Fill(b, (Byte)value, dst + (j * Bps), size);
			}
		}

		private static void PredictLuma16(Int32 mode, Byte[] b, Int32 dst)
		{
			switch (mode)
			{
				case TmPred:
					TrueMotion(b, dst, 16);
					break;
				case VPred:
					for (Int32 j = 0; j < 16; j++)
					{
						Array.Copy(b, dst - Bps, b, dst + (j * Bps), 16);
					}

					break;
				case HPred:
					for (Int32 j = 0; j < 16; j++)
					{
						Array.Fill(b, b[dst + (j * Bps) - 1], dst + (j * Bps), 16);
					}

					break;
				case DcPredNoTop:
					{
						Int32 dc = 8;
						for (Int32 j = 0; j < 16; j++)
						{
							dc += b[dst - 1 + (j * Bps)];
						}

						Fill(b, dst, 16, dc >> 4);
						break;
					}

				case DcPredNoLeft:
					{
						Int32 dc = 8;
						for (Int32 i = 0; i < 16; i++)
						{
							dc += b[dst + i - Bps];
						}

						Fill(b, dst, 16, dc >> 4);
						break;
					}

				case DcPredNoTopLeft:
					Fill(b, dst, 16, 0x80);
					break;
				default:
					{
						Int32 dc = 16;
						for (Int32 j = 0; j < 16; j++)
						{
							dc += b[dst - 1 + (j * Bps)] + b[dst + j - Bps];
						}

						Fill(b, dst, 16, dc >> 5);
						break;
					}
			}
		}

		private static void PredictChroma8(Int32 mode, Byte[] b, Int32 dst)
		{
			switch (mode)
			{
				case TmPred:
					TrueMotion(b, dst, 8);
					break;
				case VPred:
					for (Int32 j = 0; j < 8; j++)
					{
						Array.Copy(b, dst - Bps, b, dst + (j * Bps), 8);
					}

					break;
				case HPred:
					for (Int32 j = 0; j < 8; j++)
					{
						Array.Fill(b, b[dst + (j * Bps) - 1], dst + (j * Bps), 8);
					}

					break;
				case DcPredNoTop:
					{
						Int32 dc = 4;
						for (Int32 i = 0; i < 8; i++)
						{
							dc += b[dst - 1 + (i * Bps)];
						}

						Fill(b, dst, 8, dc >> 3);
						break;
					}

				case DcPredNoLeft:
					{
						Int32 dc = 4;
						for (Int32 i = 0; i < 8; i++)
						{
							dc += b[dst + i - Bps];
						}

						Fill(b, dst, 8, dc >> 3);
						break;
					}

				case DcPredNoTopLeft:
					Fill(b, dst, 8, 0x80);
					break;
				default:
					{
						Int32 dc = 8;
						for (Int32 i = 0; i < 8; i++)
						{
							dc += b[dst + i - Bps] + b[dst - 1 + (i * Bps)];
						}

						Fill(b, dst, 8, dc >> 4);
						break;
					}
			}
		}

		private static Byte Avg3(Int32 a, Int32 b, Int32 c) => (Byte)((a + (2 * b) + c + 2) >> 2);

		private static Byte Avg2(Int32 a, Int32 b) => (Byte)((a + b + 1) >> 1);

		private static void PredictLuma4(Int32 mode, Byte[] b, Int32 dst)
		{
			Int32 T(Int32 i) => b[dst - Bps + i];
			Int32 L(Int32 j) => b[dst - 1 + (j * Bps)];
			void Set(Int32 x, Int32 y, Byte v) => b[dst + x + (y * Bps)] = v;

			switch (mode)
			{
				case 0: // DC
					{
						Int32 dc = 4;
						for (Int32 i = 0; i < 4; i++)
						{
							dc += T(i) + L(i);
						}

						dc >>= 3;
						for (Int32 j = 0; j < 4; j++)
						{
							Array.Fill(b, (Byte)dc, dst + (j * Bps), 4);
						}

						break;
					}

				case 1: // TM
					TrueMotion(b, dst, 4);
					break;
				case 2: // VE
					{
						Byte[] values = [Avg3(T(-1), T(0), T(1)), Avg3(T(0), T(1), T(2)), Avg3(T(1), T(2), T(3)), Avg3(T(2), T(3), T(4))];
						for (Int32 j = 0; j < 4; j++)
						{
							Array.Copy(values, 0, b, dst + (j * Bps), 4);
						}

						break;
					}

				case 3: // HE
					{
						Int32 a = b[dst - 1 - Bps];
						Int32 bb = L(0);
						Int32 c = L(1);
						Int32 d = L(2);
						Int32 e = L(3);
						Array.Fill(b, Avg3(a, bb, c), dst + (0 * Bps), 4);
						Array.Fill(b, Avg3(bb, c, d), dst + (1 * Bps), 4);
						Array.Fill(b, Avg3(c, d, e), dst + (2 * Bps), 4);
						Array.Fill(b, Avg3(d, e, e), dst + (3 * Bps), 4);
						break;
					}

				case 4: // RD
					{
						Int32 i = L(0), j = L(1), k = L(2), l = L(3);
						Int32 x = b[dst - 1 - Bps];
						Int32 a = T(0), bb = T(1), c = T(2), d = T(3);
						Set(0, 3, Avg3(j, k, l));
						Byte v = Avg3(i, j, k);
						Set(1, 3, v);
						Set(0, 2, v);
						v = Avg3(x, i, j);
						Set(2, 3, v);
						Set(1, 2, v);
						Set(0, 1, v);
						v = Avg3(a, x, i);
						Set(3, 3, v);
						Set(2, 2, v);
						Set(1, 1, v);
						Set(0, 0, v);
						v = Avg3(bb, a, x);
						Set(3, 2, v);
						Set(2, 1, v);
						Set(1, 0, v);
						v = Avg3(c, bb, a);
						Set(3, 1, v);
						Set(2, 0, v);
						Set(3, 0, Avg3(d, c, bb));
						break;
					}

				case 5: // VR
					{
						Int32 i = L(0), j = L(1), k = L(2);
						Int32 x = b[dst - 1 - Bps];
						Int32 a = T(0), bb = T(1), c = T(2), d = T(3);
						Byte v = Avg2(x, a);
						Set(0, 0, v);
						Set(1, 2, v);
						v = Avg2(a, bb);
						Set(1, 0, v);
						Set(2, 2, v);
						v = Avg2(bb, c);
						Set(2, 0, v);
						Set(3, 2, v);
						Set(3, 0, Avg2(c, d));
						Set(0, 3, Avg3(k, j, i));
						Set(0, 2, Avg3(j, i, x));
						v = Avg3(i, x, a);
						Set(0, 1, v);
						Set(1, 3, v);
						v = Avg3(x, a, bb);
						Set(1, 1, v);
						Set(2, 3, v);
						v = Avg3(a, bb, c);
						Set(2, 1, v);
						Set(3, 3, v);
						Set(3, 1, Avg3(bb, c, d));
						break;
					}

				case 6: // LD
					{
						Int32 a = T(0), bb = T(1), c = T(2), d = T(3), e = T(4), f = T(5), g = T(6), h = T(7);
						Set(0, 0, Avg3(a, bb, c));
						Byte v = Avg3(bb, c, d);
						Set(1, 0, v);
						Set(0, 1, v);
						v = Avg3(c, d, e);
						Set(2, 0, v);
						Set(1, 1, v);
						Set(0, 2, v);
						v = Avg3(d, e, f);
						Set(3, 0, v);
						Set(2, 1, v);
						Set(1, 2, v);
						Set(0, 3, v);
						v = Avg3(e, f, g);
						Set(3, 1, v);
						Set(2, 2, v);
						Set(1, 3, v);
						v = Avg3(f, g, h);
						Set(3, 2, v);
						Set(2, 3, v);
						Set(3, 3, Avg3(g, h, h));
						break;
					}

				case 7: // VL
					{
						Int32 a = T(0), bb = T(1), c = T(2), d = T(3), e = T(4), f = T(5), g = T(6), h = T(7);
						Set(0, 0, Avg2(a, bb));
						Byte v = Avg2(bb, c);
						Set(1, 0, v);
						Set(0, 2, v);
						v = Avg2(c, d);
						Set(2, 0, v);
						Set(1, 2, v);
						v = Avg2(d, e);
						Set(3, 0, v);
						Set(2, 2, v);
						Set(0, 1, Avg3(a, bb, c));
						v = Avg3(bb, c, d);
						Set(1, 1, v);
						Set(0, 3, v);
						v = Avg3(c, d, e);
						Set(2, 1, v);
						Set(1, 3, v);
						v = Avg3(d, e, f);
						Set(3, 1, v);
						Set(2, 3, v);
						Set(3, 2, Avg3(e, f, g));
						Set(3, 3, Avg3(f, g, h));
						break;
					}

				case 8: // HD
					{
						Int32 i = L(0), j = L(1), k = L(2), l = L(3);
						Int32 x = b[dst - 1 - Bps];
						Int32 a = T(0), bb = T(1), c = T(2);
						Byte v = Avg2(i, x);
						Set(0, 0, v);
						Set(2, 1, v);
						v = Avg2(j, i);
						Set(0, 1, v);
						Set(2, 2, v);
						v = Avg2(k, j);
						Set(0, 2, v);
						Set(2, 3, v);
						Set(0, 3, Avg2(l, k));
						Set(3, 0, Avg3(a, bb, c));
						Set(2, 0, Avg3(x, a, bb));
						v = Avg3(i, x, a);
						Set(1, 0, v);
						Set(3, 1, v);
						v = Avg3(j, i, x);
						Set(1, 1, v);
						Set(3, 2, v);
						v = Avg3(k, j, i);
						Set(1, 2, v);
						Set(3, 3, v);
						Set(1, 3, Avg3(l, k, j));
						break;
					}

				default: // HU
					{
						Int32 i = L(0), j = L(1), k = L(2), l = L(3);
						Set(0, 0, Avg2(i, j));
						Byte v = Avg2(j, k);
						Set(2, 0, v);
						Set(0, 1, v);
						v = Avg2(k, l);
						Set(2, 1, v);
						Set(0, 2, v);
						Set(1, 0, Avg3(i, j, k));
						v = Avg3(j, k, l);
						Set(3, 0, v);
						Set(1, 1, v);
						v = Avg3(k, l, l);
						Set(3, 1, v);
						Set(1, 2, v);
						Byte last = (Byte)l;
						Set(3, 2, last);
						Set(2, 2, last);
						Set(0, 3, last);
						Set(1, 3, last);
						Set(2, 3, last);
						Set(3, 3, last);
						break;
					}
			}
		}

		// ---- Loop filter -----------------------------------------------------------------------------------------------------

		private static Int32 SClip1(Int32 v) => v < -128 ? -128 : v > 127 ? 127 : v;

		private static Int32 SClip2(Int32 v) => v < -16 ? -16 : v > 15 ? 15 : v;

		private static Int32 Clip1(Int32 v) => v < 0 ? 0 : v > 255 ? 255 : v;

		private static void DoFilter2(Byte[] p, Int32 i, Int32 step)
		{
			Int32 p1 = p[i - (2 * step)], p0 = p[i - step], q0 = p[i], q1 = p[i + step];
			Int32 a = (3 * (q0 - p0)) + SClip1(p1 - q1);
			Int32 a1 = SClip2((a + 4) >> 3);
			Int32 a2 = SClip2((a + 3) >> 3);
			p[i - step] = (Byte)Clip1(p0 + a2);
			p[i] = (Byte)Clip1(q0 - a1);
		}

		private static void DoFilter4(Byte[] p, Int32 i, Int32 step)
		{
			Int32 p1 = p[i - (2 * step)], p0 = p[i - step], q0 = p[i], q1 = p[i + step];
			Int32 a = 3 * (q0 - p0);
			Int32 a1 = SClip2((a + 4) >> 3);
			Int32 a2 = SClip2((a + 3) >> 3);
			Int32 a3 = (a1 + 1) >> 1;
			p[i - (2 * step)] = (Byte)Clip1(p1 + a3);
			p[i - step] = (Byte)Clip1(p0 + a2);
			p[i] = (Byte)Clip1(q0 - a1);
			p[i + step] = (Byte)Clip1(q1 - a3);
		}

		private static void DoFilter6(Byte[] p, Int32 i, Int32 step)
		{
			Int32 p2 = p[i - (3 * step)], p1 = p[i - (2 * step)], p0 = p[i - step];
			Int32 q0 = p[i], q1 = p[i + step], q2 = p[i + (2 * step)];
			Int32 a = SClip1((3 * (q0 - p0)) + SClip1(p1 - q1));
			Int32 a1 = ((27 * a) + 63) >> 7;
			Int32 a2 = ((18 * a) + 63) >> 7;
			Int32 a3 = ((9 * a) + 63) >> 7;
			p[i - (3 * step)] = (Byte)Clip1(p2 + a3);
			p[i - (2 * step)] = (Byte)Clip1(p1 + a2);
			p[i - step] = (Byte)Clip1(p0 + a1);
			p[i] = (Byte)Clip1(q0 - a1);
			p[i + step] = (Byte)Clip1(q1 - a2);
			p[i + (2 * step)] = (Byte)Clip1(q2 - a3);
		}

		private static Boolean Hev(Byte[] p, Int32 i, Int32 step, Int32 threshold)
		{
			Int32 p1 = p[i - (2 * step)], p0 = p[i - step], q0 = p[i], q1 = p[i + step];
			return Math.Abs(p1 - p0) > threshold || Math.Abs(q1 - q0) > threshold;
		}

		private static Boolean NeedsFilter(Byte[] p, Int32 i, Int32 step, Int32 t)
		{
			Int32 p1 = p[i - (2 * step)], p0 = p[i - step], q0 = p[i], q1 = p[i + step];
			return ((4 * Math.Abs(p0 - q0)) + Math.Abs(p1 - q1)) <= t;
		}

		private static Boolean NeedsFilter2(Byte[] p, Int32 i, Int32 step, Int32 t, Int32 it)
		{
			Int32 p3 = p[i - (4 * step)], p2 = p[i - (3 * step)], p1 = p[i - (2 * step)];
			Int32 p0 = p[i - step], q0 = p[i];
			Int32 q1 = p[i + step], q2 = p[i + (2 * step)], q3 = p[i + (3 * step)];
			if (((4 * Math.Abs(p0 - q0)) + Math.Abs(p1 - q1)) > t)
				return false;

			return Math.Abs(p3 - p2) <= it && Math.Abs(p2 - p1) <= it && Math.Abs(p1 - p0) <= it
				&& Math.Abs(q3 - q2) <= it && Math.Abs(q2 - q1) <= it && Math.Abs(q1 - q0) <= it;
		}

		private static void SimpleFilter16(Byte[] p, Int32 start, Int32 hstride, Int32 vstride, Int32 thresh)
		{
			Int32 thresh2 = (2 * thresh) + 1;
			for (Int32 i = 0; i < 16; i++)
			{
				Int32 at = start + (i * vstride);
				if (NeedsFilter(p, at, hstride, thresh2))
					DoFilter2(p, at, hstride);
			}
		}

		private static void FilterLoop26(Byte[] p, Int32 start, Int32 hstride, Int32 vstride, Int32 size, Int32 thresh, Int32 ithresh, Int32 hevThresh)
		{
			Int32 thresh2 = (2 * thresh) + 1;
			for (Int32 n = 0; n < size; n++)
			{
				Int32 at = start + (n * vstride);
				if (NeedsFilter2(p, at, hstride, thresh2, ithresh))
				{
					if (Hev(p, at, hstride, hevThresh))
						DoFilter2(p, at, hstride);
					else
						DoFilter6(p, at, hstride);
				}
			}
		}

		private static void FilterLoop24(Byte[] p, Int32 start, Int32 hstride, Int32 vstride, Int32 size, Int32 thresh, Int32 ithresh, Int32 hevThresh)
		{
			Int32 thresh2 = (2 * thresh) + 1;
			for (Int32 n = 0; n < size; n++)
			{
				Int32 at = start + (n * vstride);
				if (NeedsFilter2(p, at, hstride, thresh2, ithresh))
				{
					if (Hev(p, at, hstride, hevThresh))
						DoFilter2(p, at, hstride);
					else
						DoFilter4(p, at, hstride);
				}
			}
		}

		private void Filter(Frame frame)
		{
			Int32 yStride = frame.YStride;
			Int32 uvStride = frame.UvStride;
			for (Int32 mbY = 0; mbY < _mbH; mbY++)
			{
				_token.ThrowIfCancellationRequested();
				for (Int32 mbX = 0; mbX < _mbW; mbX++)
				{
					FilterInfo info = _filterInfo[(mbY * _mbW) + mbX];
					Int32 limit = info.Limit;
					if (limit == 0)
						continue;

					Int32 y = (mbY * 16 * yStride) + (mbX * 16);
					Int32 uv = (mbY * 8 * uvStride) + (mbX * 8);
					Int32 ilevel = info.InnerLevel;
					Int32 hev = info.HevThreshold;
					if (_filterType == 1)
					{
						if (mbX > 0)
							SimpleFilter16(frame.Y, y, 1, yStride, limit + 4);

						if (info.Inner)
						{
							for (Int32 k = 1; k <= 3; k++)
							{
								SimpleFilter16(frame.Y, y + (4 * k), 1, yStride, limit);
							}
						}

						if (mbY > 0)
							SimpleFilter16(frame.Y, y, yStride, 1, limit + 4);

						if (info.Inner)
						{
							for (Int32 k = 1; k <= 3; k++)
							{
								SimpleFilter16(frame.Y, y + (4 * k * yStride), yStride, 1, limit);
							}
						}
					}
					else
					{
						if (mbX > 0)
						{
							FilterLoop26(frame.Y, y, 1, yStride, 16, limit + 4, ilevel, hev);
							FilterLoop26(frame.U, uv, 1, uvStride, 8, limit + 4, ilevel, hev);
							FilterLoop26(frame.V, uv, 1, uvStride, 8, limit + 4, ilevel, hev);
						}

						if (info.Inner)
						{
							for (Int32 k = 1; k <= 3; k++)
							{
								FilterLoop24(frame.Y, y + (4 * k), 1, yStride, 16, limit, ilevel, hev);
							}

							FilterLoop24(frame.U, uv + 4, 1, uvStride, 8, limit, ilevel, hev);
							FilterLoop24(frame.V, uv + 4, 1, uvStride, 8, limit, ilevel, hev);
						}

						if (mbY > 0)
						{
							FilterLoop26(frame.Y, y, yStride, 1, 16, limit + 4, ilevel, hev);
							FilterLoop26(frame.U, uv, uvStride, 1, 8, limit + 4, ilevel, hev);
							FilterLoop26(frame.V, uv, uvStride, 1, 8, limit + 4, ilevel, hev);
						}

						if (info.Inner)
						{
							for (Int32 k = 1; k <= 3; k++)
							{
								FilterLoop24(frame.Y, y + (4 * k * yStride), yStride, 1, 16, limit, ilevel, hev);
							}

							FilterLoop24(frame.U, uv + (4 * uvStride), uvStride, 1, 8, limit, ilevel, hev);
							FilterLoop24(frame.V, uv + (4 * uvStride), uvStride, 1, 8, limit, ilevel, hev);
						}
					}
				}
			}
		}
	}
}
