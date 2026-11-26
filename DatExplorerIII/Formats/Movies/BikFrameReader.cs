namespace DatExplorerIII.Formats.Movies
{
	using System;
	using System.Buffers.Binary;
	using System.Numerics;

	/// <summary>
	/// Decodes the pictures of a Bink 1 (.bik) movie one after the other into 32 bit BGRA pixels.
	/// </summary>
	public sealed class BikFrameReader : IMovieFrameReader
	{
		private const Int32 BlockTypes = 0;
		private const Int32 SubBlockTypes = 1;
		private const Int32 Colors = 2;
		private const Int32 Pattern = 3;
		private const Int32 XOff = 4;
		private const Int32 YOff = 5;
		private const Int32 IntraDc = 6;
		private const Int32 InterDc = 7;
		private const Int32 Run = 8;
		private const Int32 BundleCount = 9;

		private const Int32 SkipBlock = 0;
		private const Int32 ScaledBlock = 1;
		private const Int32 MotionBlock = 2;
		private const Int32 RunBlock = 3;
		private const Int32 ResidueBlock = 4;
		private const Int32 IntraBlock = 5;
		private const Int32 FillBlock = 6;
		private const Int32 InterBlock = 7;
		private const Int32 PatternBlock = 8;
		private const Int32 RawBlock = 9;

		private const Int32 DcStartBits = 11;

		private readonly BikMovie _movie;
		private readonly Byte _version;
		private readonly Int32 _width;
		private readonly Int32 _height;
		private readonly Int32 _strideY;
		private readonly Int32 _heightY;
		private readonly Int32 _strideUv;
		private readonly Int32 _heightUv;
		private readonly Boolean _hasAlpha;
		private readonly Boolean _swapPlanes;

		private Byte[] _curY;
		private Byte[] _prevY;
		private Byte[] _curU;
		private Byte[] _prevU;
		private Byte[] _curV;
		private Byte[] _prevV;
		private Byte[]? _curA;
		private Byte[]? _prevA;
		private Int32 _frame;

		private sealed class Tree
		{
			public Int32 VlcNum;
			public readonly Byte[] Syms = new Byte[16];
		}

		private sealed class Bundle
		{
			public Int32 Len;
			public readonly Tree Tree = new();
			public Byte[] Data = Array.Empty<Byte>();
			public Int32 CurDec;
			public Int32 CurPtr;
			public Boolean IsDone;
		}

		private readonly Bundle[] _bundles = new Bundle[BundleCount];
		private readonly Tree[] _colHigh = new Tree[16];
		private Int32 _colLastVal;

		internal BikFrameReader(BikMovie movie)
		{
			_movie = movie;
			_version = movie.Version;
			_width = movie.Width;
			_height = movie.Height;
			_hasAlpha = movie.HasAlpha;
			_swapPlanes = _version >= (Byte)'h';

			Int32 mbW = (_width + 15) / 16;
			Int32 mbH = (_height + 15) / 16;
			Int32 uvMbW = (mbW + 1) & ~1;
			Int32 uvMbH = (mbH + 1) & ~1;
			_strideY = mbW * 16;
			_heightY = mbH * 16;
			_strideUv = uvMbW * 8;
			_heightUv = uvMbH * 8;

			_curY = new Byte[_strideY * _heightY];
			_prevY = new Byte[_strideY * _heightY];
			_curU = new Byte[_strideUv * _heightUv];
			_prevU = new Byte[_strideUv * _heightUv];
			_curV = new Byte[_strideUv * _heightUv];
			_prevV = new Byte[_strideUv * _heightUv];
			if (_hasAlpha)
			{
				_curA = new Byte[_strideY * _heightY];
				_prevA = new Byte[_strideY * _heightY];
			}

			Int32 bw = (_width + 7) >> 3;
			Int32 bh = (_height + 7) >> 3;
			Int32 bufSize = Math.Max(256, bw * bh * 64);
			for (Int32 i = 0; i < BundleCount; i++)
				_bundles[i] = new Bundle { Data = new Byte[bufSize] };
			for (Int32 i = 0; i < 16; i++)
				_colHigh[i] = new Tree();

			Rewind();
		}

		public Int32 FrameBytes => checked(_width * _height * 4);

		public Int32 FramePosition => _frame;

		public void Rewind()
		{
			_frame = 0;
			Array.Clear(_curY);
			Array.Clear(_prevY);
			Array.Clear(_curU);
			Array.Clear(_prevU);
			Array.Clear(_curV);
			Array.Clear(_prevV);
			if (_curA != null) Array.Clear(_curA);
			if (_prevA != null) Array.Clear(_prevA);
		}

		public void SeekTo(Int32 frame)
		{
			frame = Math.Clamp(frame, 0, Math.Max(0, _movie.FrameCount - 1));
			if (frame == _frame)
				return;

			Int32 keyframe = -1;
			for (Int32 i = frame; i >= 0; i--)
			{
				if (_movie.Frames[i].IsKeyframe)
				{
					keyframe = i;
					break;
				}
			}

			if (frame < _frame || (keyframe >= 0 && keyframe > _frame))
			{
				if (keyframe >= 0)
				{
					Rewind();
					_frame = keyframe;
				}
				else
				{
					Rewind();
				}
			}

			while (_frame < frame && ReadFrame(null))
			{ }
		}

		public Boolean ReadFrame(Byte[]? bgra)
		{
			if (_frame >= _movie.FrameCount)
				return false;

			BikFrameEntry entry = _movie.Frames[_frame];
			Byte[] data = _movie.Data;
			Int32 pos = entry.Offset;
			Int32 end = Math.Min(data.Length, entry.Offset + entry.Length);

			// Skip audio packets at the start of the frame.
			for (Int32 t = 0; t < _movie.AudioTrackCount; t++)
			{
				if (pos + 4 > end)
					return false;

				UInt32 packetSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
				if (packetSize > (UInt32)(end - pos - 4))
					return false;

				pos += 4 + (Int32)packetSize;
			}

			if (pos < end)
			{
				BikBitReader reader = new(data, pos, end - pos);
				if (_hasAlpha && _curA != null && _prevA != null)
				{
					if (_version >= (Byte)'i')
						reader.ReadBits(32);
					DecodePlane(ref reader, _curA, _prevA, _strideY, _width, _height, isChroma: false);
				}

				if (_version >= (Byte)'i')
					reader.ReadBits(32);

				DecodePlane(ref reader, _curY, _prevY, _strideY, _width, _height, isChroma: false);

				if (reader.BitsRemaining > 0)
				{
					if (_swapPlanes)
						DecodePlane(ref reader, _curV, _prevV, _strideUv, _width, _height, isChroma: true);
					else
						DecodePlane(ref reader, _curU, _prevU, _strideUv, _width, _height, isChroma: true);
				}

				if (reader.BitsRemaining > 0)
				{
					if (_swapPlanes)
						DecodePlane(ref reader, _curU, _prevU, _strideUv, _width, _height, isChroma: true);
					else
						DecodePlane(ref reader, _curV, _prevV, _strideUv, _width, _height, isChroma: true);
				}
			}

			if (bgra != null)
				ConvertYuvToBgra(bgra);

			(_curY, _prevY) = (_prevY, _curY);
			(_curU, _prevU) = (_prevU, _curU);
			(_curV, _prevV) = (_prevV, _curV);
			if (_hasAlpha)
				(_curA, _prevA) = (_prevA, _curA);

			_frame++;
			return true;
		}

		private void DecodePlane(ref BikBitReader reader, Byte[] dst, Byte[] prev, Int32 stride, Int32 frameWidth, Int32 frameHeight, Boolean isChroma)
		{
			Int32 bw = isChroma ? (frameWidth + 15) >> 4 : (frameWidth + 7) >> 3;
			Int32 bh = isChroma ? (frameHeight + 15) >> 4 : (frameHeight + 7) >> 3;
			Int32 width = isChroma ? frameWidth >> 1 : frameWidth;
			Int32 height = isChroma ? frameHeight >> 1 : frameHeight;

			if (_version == (Byte)'k' && reader.ReadBit() != 0)
			{
				Byte fill = (Byte)reader.ReadBits(8);
				for (Int32 i = 0; i < height; i++)
					dst.AsSpan(i * stride, width).Fill(fill);
				reader.Align32();
				return;
			}

			InitLengths(Math.Max(width, 8), bw);
			for (Int32 i = 0; i < BundleCount; i++)
				ReadBundle(ref reader, i);

			Span<Int32> coordMap = stackalloc Int32[64];
			for (Int32 i = 0; i < 64; i++)
				coordMap[i] = (i & 7) + (i >> 3) * stride;

			Int16[] block = new Int16[64];
			Byte[] ublock = new Byte[64];
			Int32[] dctBlock = new Int32[64];
			Int32[] coefIdx = new Int32[64];
			Int32 maxW = bw * 8;
			Int32 maxH = bh * 8;

			for (Int32 by = 0; by < bh; by++)
			{
				ReadBlockTypes(ref reader, _bundles[BlockTypes]);
				ReadBlockTypes(ref reader, _bundles[SubBlockTypes]);
				ReadColors(ref reader, _bundles[Colors]);
				ReadPatterns(ref reader, _bundles[Pattern]);
				ReadMotionValues(ref reader, _bundles[XOff]);
				ReadMotionValues(ref reader, _bundles[YOff]);
				ReadDcs(ref reader, _bundles[IntraDc], DcStartBits, hasSign: false);
				ReadDcs(ref reader, _bundles[InterDc], DcStartBits, hasSign: true);
				ReadRuns(ref reader, _bundles[Run]);

				for (Int32 bx = 0; bx < bw; bx++)
				{
					Int32 blockOffset = (by * 8) * stride + bx * 8;
					Int32 blk = GetValue(BlockTypes);

					if (((by & 1) != 0 || (bx & 1) != 0) && blk == ScaledBlock)
					{
						bx++;
						continue;
					}

					switch (blk)
					{
						case SkipBlock:
							CopyBlock(prev, dst, blockOffset, stride);
							break;

						case ScaledBlock:
						{
							Int32 subBlk = GetValue(SubBlockTypes);
							switch (subBlk)
							{
								case RunBlock:
								{
									Byte[] scan = BikData.Patterns[(Int32)reader.ReadBits(4)];
									Int32 scanPos = 0;
									Int32 i = 0;
									do
									{
										Int32 run = GetValue(Run) + 1;
										i += run;
										if (i > 64)
											break;

										if (reader.ReadBit() != 0)
										{
											Byte v = (Byte)GetValue(Colors);
											for (Int32 j = 0; j < run; j++)
												ublock[scan[scanPos++]] = v;
										}
										else
										{
											for (Int32 j = 0; j < run; j++)
												ublock[scan[scanPos++]] = (Byte)GetValue(Colors);
										}
									} while (i < 63);

									if (i == 63)
										ublock[scan[scanPos]] = (Byte)GetValue(Colors);
									break;
								}

								case IntraBlock:
								{
									Array.Clear(dctBlock);
									dctBlock[0] = GetValue(IntraDc);
									Int32 quantIdx = ReadDctCoeffs(ref reader, dctBlock, out Int32 coefCount, coefIdx);
									UnquantizeDctCoeffs(dctBlock, BikData.IntraQuant[quantIdx], coefCount, coefIdx);
									BinkIdctPut(ublock, 0, 8, dctBlock);
									break;
								}

								case FillBlock:
								{
									Byte v = (Byte)GetValue(Colors);
									FillRect(dst, blockOffset, stride, 16, 16, v);
									break;
								}

								case PatternBlock:
								{
									Byte c0 = (Byte)GetValue(Colors);
									Byte c1 = (Byte)GetValue(Colors);
									for (Int32 j = 0; j < 8; j++)
									{
										Int32 pat = GetValue(Pattern);
										for (Int32 i = 0; i < 8; i++, pat >>= 1)
											ublock[i + j * 8] = (pat & 1) != 0 ? c1 : c0;
									}
									break;
								}

								case RawBlock:
								{
									Bundle colBundle = _bundles[Colors];
									Int32 available = Math.Clamp(colBundle.Data.Length - colBundle.CurPtr, 0, 64);
									if (available > 0)
										Buffer.BlockCopy(colBundle.Data, colBundle.CurPtr, ublock, 0, available);
									if (available < 64)
										Array.Clear(ublock, available, 64 - available);
									colBundle.CurPtr += available;
									break;
								}
							}

							if (subBlk != FillBlock)
								ScaleBlock(ublock, dst, blockOffset, stride);

							bx++;
							break;
						}

						case MotionBlock:
						{
							Int32 xoff = GetValue(XOff);
							Int32 yoff = GetValue(YOff);
							CopyMotionBlock(prev, dst, bx * 8 + xoff, by * 8 + yoff, blockOffset, stride, maxW, maxH);
							break;
						}

						case RunBlock:
						{
							Byte[] scan = BikData.Patterns[(Int32)reader.ReadBits(4)];
							Int32 scanPos = 0;
							Int32 i = 0;
							do
							{
								Int32 run = GetValue(Run) + 1;
								i += run;
								if (i > 64)
									break;

								if (reader.ReadBit() != 0)
								{
									Byte v = (Byte)GetValue(Colors);
									for (Int32 j = 0; j < run; j++)
										dst[blockOffset + coordMap[scan[scanPos++]]] = v;
								}
								else
								{
									for (Int32 j = 0; j < run; j++)
										dst[blockOffset + coordMap[scan[scanPos++]]] = (Byte)GetValue(Colors);
								}
							} while (i < 63);

							if (i == 63)
								dst[blockOffset + coordMap[scan[scanPos]]] = (Byte)GetValue(Colors);
							break;
						}

						case ResidueBlock:
						{
							Int32 xoff = GetValue(XOff);
							Int32 yoff = GetValue(YOff);
							CopyMotionBlock(prev, dst, bx * 8 + xoff, by * 8 + yoff, blockOffset, stride, maxW, maxH);
							Array.Clear(block);
							Int32 masksCount = (Int32)reader.ReadBits(7);
							ReadResidue(ref reader, block, masksCount);
							AddPixels8(dst, blockOffset, stride, block);
							break;
						}

						case IntraBlock:
						{
							Array.Clear(dctBlock);
							dctBlock[0] = GetValue(IntraDc);
							Int32 quantIdx = ReadDctCoeffs(ref reader, dctBlock, out Int32 coefCount, coefIdx);
							UnquantizeDctCoeffs(dctBlock, BikData.IntraQuant[quantIdx], coefCount, coefIdx);
							BinkIdctPut(dst, blockOffset, stride, dctBlock);
							break;
						}

						case FillBlock:
						{
							Byte v = (Byte)GetValue(Colors);
							FillRect(dst, blockOffset, stride, 8, 8, v);
							break;
						}

						case InterBlock:
						{
							Int32 xoff = GetValue(XOff);
							Int32 yoff = GetValue(YOff);
							CopyMotionBlock(prev, dst, bx * 8 + xoff, by * 8 + yoff, blockOffset, stride, maxW, maxH);
							Array.Clear(dctBlock);
							dctBlock[0] = GetValue(InterDc);
							Int32 quantIdx = ReadDctCoeffs(ref reader, dctBlock, out Int32 coefCount, coefIdx);
							UnquantizeDctCoeffs(dctBlock, BikData.InterQuant[quantIdx], coefCount, coefIdx);
							BinkIdctAdd(dst, blockOffset, stride, dctBlock);
							break;
						}

						case PatternBlock:
						{
							Byte c0 = (Byte)GetValue(Colors);
							Byte c1 = (Byte)GetValue(Colors);
							for (Int32 row = 0; row < 8; row++)
							{
								Int32 pat = GetValue(Pattern);
								Int32 rowOff = blockOffset + row * stride;
								for (Int32 col = 0; col < 8; col++, pat >>= 1)
									dst[rowOff + col] = (pat & 1) != 0 ? c1 : c0;
							}
							break;
						}

						case RawBlock:
						{
							Bundle colBundle = _bundles[Colors];
							for (Int32 row = 0; row < 8; row++)
							{
								Int32 srcOff = colBundle.CurPtr + (row * 8);
								if (srcOff + 8 <= colBundle.Data.Length)
									Buffer.BlockCopy(colBundle.Data, srcOff, dst, blockOffset + (row * stride), 8);
								else
									Array.Clear(dst, blockOffset + (row * stride), 8);
							}
							colBundle.CurPtr = Math.Min(colBundle.Data.Length, colBundle.CurPtr + 64);
							break;
						}
					}
				}
			}

			reader.Align32();
		}

		private void InitLengths(Int32 width, Int32 bw)
		{
			width = (width + 7) & ~7;
			_bundles[BlockTypes].Len = BitOperations.Log2((UInt32)((width >> 3) + 511)) + 1;
			_bundles[SubBlockTypes].Len = BitOperations.Log2((UInt32)((width >> 4) + 511)) + 1;
			_bundles[Colors].Len = BitOperations.Log2((UInt32)(bw * 64 + 511)) + 1;
			Int32 dcLen = BitOperations.Log2((UInt32)((width >> 3) + 511)) + 1;
			_bundles[IntraDc].Len = dcLen;
			_bundles[InterDc].Len = dcLen;
			_bundles[XOff].Len = dcLen;
			_bundles[YOff].Len = dcLen;
			_bundles[Pattern].Len = BitOperations.Log2((UInt32)((bw << 3) + 511)) + 1;
			_bundles[Run].Len = BitOperations.Log2((UInt32)(bw * 48 + 511)) + 1;
		}

		private void ReadBundle(ref BikBitReader reader, Int32 bundleNum)
		{
			if (bundleNum == Colors)
			{
				for (Int32 i = 0; i < 16; i++)
					ReadTree(ref reader, _colHigh[i]);
				_colLastVal = 0;
			}

			if (bundleNum != IntraDc && bundleNum != InterDc)
				ReadTree(ref reader, _bundles[bundleNum].Tree);

			_bundles[bundleNum].CurDec = 0;
			_bundles[bundleNum].CurPtr = 0;
			_bundles[bundleNum].IsDone = false;
		}

		private static void Merge(ref BikBitReader reader, Byte[] dst, Int32 dstOff, Byte[] src, Int32 srcOff, Int32 size)
		{
			Int32 src1 = srcOff;
			Int32 src2 = srcOff + size;
			Int32 size1 = size;
			Int32 size2 = size;

			do
			{
				if (reader.ReadBit() == 0)
				{
					dst[dstOff++] = src[src1++];
					size1--;
				}
				else
				{
					dst[dstOff++] = src[src2++];
					size2--;
				}
			} while (size1 > 0 && size2 > 0);

			while (size1-- > 0)
				dst[dstOff++] = src[src1++];
			while (size2-- > 0)
				dst[dstOff++] = src[src2++];
		}

		private static void ReadTree(ref BikBitReader reader, Tree tree)
		{
			tree.VlcNum = (Int32)reader.ReadBits(4);
			if (tree.VlcNum == 0)
			{
				for (Int32 i = 0; i < 16; i++)
					tree.Syms[i] = (Byte)i;
				return;
			}

			Byte[] tmp1 = new Byte[16];
			if (reader.ReadBit() != 0)
			{
				Int32 len = (Int32)reader.ReadBits(3);
				for (Int32 i = 0; i <= len; i++)
				{
					Byte sym = (Byte)reader.ReadBits(4);
					tree.Syms[i] = sym;
					tmp1[sym] = 1;
				}
				for (Int32 i = 0; i < 16 && len < 15; i++)
				{
					if (tmp1[i] == 0)
						tree.Syms[++len] = (Byte)i;
				}
			}
			else
			{
				Byte[] tmp2 = new Byte[16];
				Byte[] @in = tmp1;
				Byte[] @out = tmp2;
				Int32 len = (Int32)reader.ReadBits(2);
				for (Int32 i = 0; i < 16; i++)
					@in[i] = (Byte)i;

				for (Int32 i = 0; i <= len; i++)
				{
					Int32 size = 1 << i;
					for (Int32 t = 0; t < 16; t += size << 1)
						Merge(ref reader, @out, t, @in, t, size);
					(@in, @out) = (@out, @in);
				}

				Array.Copy(@in, tree.Syms, 16);
			}
		}

		private static Boolean CheckReadVal(ref BikBitReader reader, Bundle b, out Int32 t)
		{
			t = 0;
			if (b.IsDone || b.CurDec > b.CurPtr)
				return false;

			t = (Int32)reader.ReadBits(b.Len);
			if (t == 0)
			{
				b.IsDone = true;
				return false;
			}

			return true;
		}

		private static void ReadRuns(ref BikBitReader reader, Bundle b)
		{
			if (!CheckReadVal(ref reader, b, out Int32 t))
				return;

			Int32 decEnd = Math.Min(b.CurDec + t, b.Data.Length);
			if (reader.ReadBit() != 0)
			{
				Byte v = (Byte)reader.ReadBits(4);
				b.Data.AsSpan(b.CurDec, decEnd - b.CurDec).Fill(v);
				b.CurDec = decEnd;
			}
			else
			{
				while (b.CurDec < decEnd)
					b.Data[b.CurDec++] = GetHuff(ref reader, b.Tree);
			}
		}

		private static void ReadMotionValues(ref BikBitReader reader, Bundle b)
		{
			if (!CheckReadVal(ref reader, b, out Int32 t))
				return;

			Int32 decEnd = Math.Min(b.CurDec + t, b.Data.Length);
			if (reader.ReadBit() != 0)
			{
				Int32 v = (Int32)reader.ReadBits(4);
				if (v != 0 && reader.ReadBit() != 0)
					v = -v;
				b.Data.AsSpan(b.CurDec, decEnd - b.CurDec).Fill(unchecked((Byte)(SByte)v));
				b.CurDec = decEnd;
			}
			else
			{
				while (b.CurDec < decEnd)
				{
					Int32 v = GetHuff(ref reader, b.Tree);
					if (v != 0 && reader.ReadBit() != 0)
						v = -v;
					b.Data[b.CurDec++] = unchecked((Byte)(SByte)v);
				}
			}
		}

		private void ReadBlockTypes(ref BikBitReader reader, Bundle b)
		{
			if (!CheckReadVal(ref reader, b, out Int32 t))
				return;

			if (_version == (Byte)'k')
			{
				t ^= 0xBB;
				if (t == 0)
				{
					b.IsDone = true;
					return;
				}
			}

			Int32 decEnd = Math.Min(b.CurDec + t, b.Data.Length);
			Int32 last = 0;
			if (reader.ReadBit() != 0)
			{
				Byte v = (Byte)reader.ReadBits(4);
				b.Data.AsSpan(b.CurDec, decEnd - b.CurDec).Fill(v);
				b.CurDec = decEnd;
			}
			else
			{
				while (b.CurDec < decEnd)
				{
					Int32 v = GetHuff(ref reader, b.Tree);
					if (v < 12)
					{
						last = v;
						b.Data[b.CurDec++] = (Byte)v;
					}
					else
					{
						Int32 run = Math.Min(BikData.RleLens[v - 12], decEnd - b.CurDec);
						b.Data.AsSpan(b.CurDec, run).Fill((Byte)last);
						b.CurDec += run;
					}
				}
			}
		}

		private static void ReadPatterns(ref BikBitReader reader, Bundle b)
		{
			if (!CheckReadVal(ref reader, b, out Int32 t))
				return;

			Int32 decEnd = Math.Min(b.CurDec + t, b.Data.Length);
			while (b.CurDec < decEnd)
			{
				Int32 v = GetHuff(ref reader, b.Tree);
				v |= GetHuff(ref reader, b.Tree) << 4;
				b.Data[b.CurDec++] = (Byte)v;
			}
		}

		private void ReadColors(ref BikBitReader reader, Bundle b)
		{
			if (!CheckReadVal(ref reader, b, out Int32 t))
				return;

			Int32 decEnd = Math.Min(b.CurDec + t, b.Data.Length);
			if (reader.ReadBit() != 0)
			{
				_colLastVal = GetHuff(ref reader, _colHigh[_colLastVal]);
				Int32 v = (_colLastVal << 4) | GetHuff(ref reader, b.Tree);
				if (_version < (Byte)'i')
				{
					Int32 sign = (SByte)v >> 7;
					v = ((v & 0x7F) ^ sign) - sign;
					v += 0x80;
				}
				b.Data.AsSpan(b.CurDec, decEnd - b.CurDec).Fill((Byte)v);
				b.CurDec = decEnd;
			}
			else
			{
				while (b.CurDec < decEnd)
				{
					_colLastVal = GetHuff(ref reader, _colHigh[_colLastVal]);
					Int32 v = (_colLastVal << 4) | GetHuff(ref reader, b.Tree);
					if (_version < (Byte)'i')
					{
						Int32 sign = (SByte)v >> 7;
						v = ((v & 0x7F) ^ sign) - sign;
						v += 0x80;
					}
					b.Data[b.CurDec++] = (Byte)v;
				}
			}
		}

		private static void ReadDcs(ref BikBitReader reader, Bundle b, Int32 startBits, Boolean hasSign)
		{
			if (!CheckReadVal(ref reader, b, out Int32 len))
				return;

			Int32 v = hasSign ? reader.ReadSignedBits(startBits - 1) : (Int32)reader.ReadBits(startBits);
			WriteInt16(b.Data, ref b.CurDec, (Int16)v);
			len--;

			for (Int32 i = 0; i < len; i += 8)
			{
				Int32 len2 = Math.Min(len - i, 8);
				Int32 bsize = (Int32)reader.ReadBits(4);
				if (bsize != 0)
				{
					for (Int32 j = 0; j < len2; j++)
					{
						Int32 v2 = reader.ReadSignedBits(bsize);
						v += v2;
						WriteInt16(b.Data, ref b.CurDec, (Int16)v);
					}
				}
				else
				{
					for (Int32 j = 0; j < len2; j++)
						WriteInt16(b.Data, ref b.CurDec, (Int16)v);
				}
			}
		}

		private static void WriteInt16(Byte[] buf, ref Int32 offset, Int16 value)
		{
			if (offset + 2 <= buf.Length)
			{
				BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(offset, 2), value);
				offset += 2;
			}
		}

		private Int32 GetValue(Int32 bundle)
		{
			Bundle b = _bundles[bundle];
			if (bundle < XOff || bundle == Run)
				return b.CurPtr < b.Data.Length ? b.Data[b.CurPtr++] : 0;
			if (bundle == XOff || bundle == YOff)
				return b.CurPtr < b.Data.Length ? unchecked((SByte)b.Data[b.CurPtr++]) : 0;
			if (b.CurPtr + 2 > b.Data.Length)
				return 0;

			Int16 ret = BinaryPrimitives.ReadInt16LittleEndian(b.Data.AsSpan(b.CurPtr, 2));
			b.CurPtr += 2;
			return ret;
		}

		private static Byte GetHuff(ref BikBitReader reader, Tree tree)
		{
			Int32 vlc = tree.VlcNum;
			Byte[] bits = BikData.TreeBits[vlc];
			Byte[] codes = BikData.TreeCodes[vlc];
			UInt32 acc = 0;
			for (Int32 len = 1; len <= 7; len++)
			{
				acc |= reader.ReadBit() << (len - 1);
				for (Int32 s = 0; s < 16; s++)
				{
					if (bits[s] == len && codes[s] == acc)
						return tree.Syms[s];
				}
			}

			return tree.Syms[0];
		}

		private static Int32 ReadDctCoeffs(ref BikBitReader reader, Int32[] block, out Int32 coefCount, Int32[] coefIdx)
		{
			Span<Int32> coefList = stackalloc Int32[128];
			Span<Int32> modeList = stackalloc Int32[128];
			Int32 listStart = 64;
			Int32 listEnd = 64;
			coefCount = 0;

			coefList[listEnd] = 4; modeList[listEnd++] = 0;
			coefList[listEnd] = 24; modeList[listEnd++] = 0;
			coefList[listEnd] = 44; modeList[listEnd++] = 0;
			coefList[listEnd] = 1; modeList[listEnd++] = 3;
			coefList[listEnd] = 2; modeList[listEnd++] = 3;
			coefList[listEnd] = 3; modeList[listEnd++] = 3;

			for (Int32 bits = (Int32)reader.ReadBits(4) - 1; bits >= 0; bits--)
			{
				Int32 listPos = listStart;
				while (listPos < listEnd)
				{
					if ((modeList[listPos] | coefList[listPos]) == 0 || reader.ReadBit() == 0)
					{
						listPos++;
						continue;
					}

					Int32 ccoef = coefList[listPos];
					Int32 mode = modeList[listPos];
					switch (mode)
					{
						case 0:
							coefList[listPos] = ccoef + 4;
							modeList[listPos] = 1;
							goto case 2;

						case 2:
							if (mode == 2)
							{
								coefList[listPos] = 0;
								modeList[listPos++] = 0;
							}
							for (Int32 i = 0; i < 4; i++, ccoef++)
							{
								if (reader.ReadBit() != 0)
								{
									coefList[--listStart] = ccoef;
									modeList[listStart] = 3;
								}
								else
								{
									Int32 t;
									if (bits == 0)
									{
										t = 1 - ((Int32)reader.ReadBit() << 1);
									}
									else
									{
										t = (Int32)reader.ReadBits(bits) | (1 << bits);
										if (reader.ReadBit() != 0)
											t = -t;
									}
									block[BikData.Scan[ccoef]] = t;
									coefIdx[coefCount++] = ccoef;
								}
							}
							break;

						case 1:
							modeList[listPos] = 2;
							for (Int32 i = 0; i < 3; i++)
							{
								ccoef += 4;
								coefList[listEnd] = ccoef;
								modeList[listEnd++] = 2;
							}
							break;

						case 3:
						{
							Int32 t;
							if (bits == 0)
							{
								t = 1 - ((Int32)reader.ReadBit() << 1);
							}
							else
							{
								t = (Int32)reader.ReadBits(bits) | (1 << bits);
								if (reader.ReadBit() != 0)
									t = -t;
							}
							block[BikData.Scan[ccoef]] = t;
							coefIdx[coefCount++] = ccoef;
							coefList[listPos] = 0;
							modeList[listPos++] = 0;
							break;
						}
					}
				}
			}

			return (Int32)reader.ReadBits(4);
		}

		private static void UnquantizeDctCoeffs(Int32[] block, UInt32[] quant, Int32 coefCount, Int32[] coefIdx)
		{
			block[0] = unchecked((Int32)((UInt32)block[0] * quant[0])) >> 11;
			for (Int32 i = 0; i < coefCount; i++)
			{
				Int32 idx = coefIdx[i];
				Int32 pos = BikData.Scan[idx];
				block[pos] = unchecked((Int32)((UInt32)block[pos] * quant[idx])) >> 11;
			}
		}

		private static void ReadResidue(ref BikBitReader reader, Int16[] block, Int32 masksCount)
		{
			Span<Int32> coefList = stackalloc Int32[128];
			Span<Int32> modeList = stackalloc Int32[128];
			Span<Int32> nzCoeff = stackalloc Int32[64];
			Int32 listStart = 64;
			Int32 listEnd = 64;
			Int32 nzCoeffCount = 0;

			coefList[listEnd] = 4; modeList[listEnd++] = 0;
			coefList[listEnd] = 24; modeList[listEnd++] = 0;
			coefList[listEnd] = 44; modeList[listEnd++] = 0;
			coefList[listEnd] = 0; modeList[listEnd++] = 2;

			for (Int32 mask = 1 << (Int32)reader.ReadBits(3); mask > 0; mask >>= 1)
			{
				for (Int32 i = 0; i < nzCoeffCount; i++)
				{
					if (reader.ReadBit() == 0)
						continue;
					if (block[nzCoeff[i]] < 0)
						block[nzCoeff[i]] -= (Int16)mask;
					else
						block[nzCoeff[i]] += (Int16)mask;
					if (--masksCount < 0)
						return;
				}

				Int32 listPos = listStart;
				while (listPos < listEnd)
				{
					if ((coefList[listPos] | modeList[listPos]) == 0 || reader.ReadBit() == 0)
					{
						listPos++;
						continue;
					}

					Int32 ccoef = coefList[listPos];
					Int32 mode = modeList[listPos];
					switch (mode)
					{
						case 0:
							coefList[listPos] = ccoef + 4;
							modeList[listPos] = 1;
							goto case 2;

						case 2:
							if (mode == 2)
							{
								coefList[listPos] = 0;
								modeList[listPos++] = 0;
							}
							for (Int32 i = 0; i < 4; i++, ccoef++)
							{
								if (reader.ReadBit() != 0)
								{
									coefList[--listStart] = ccoef;
									modeList[listStart] = 3;
								}
								else
								{
									Int32 pos = BikData.Scan[ccoef];
									nzCoeff[nzCoeffCount++] = pos;
									block[pos] = (Int16)(reader.ReadBit() != 0 ? -mask : mask);
									if (--masksCount < 0)
										return;
								}
							}
							break;

						case 1:
							modeList[listPos] = 2;
							for (Int32 i = 0; i < 3; i++)
							{
								ccoef += 4;
								coefList[listEnd] = ccoef;
								modeList[listEnd++] = 2;
							}
							break;

						case 3:
						{
							Int32 pos = BikData.Scan[ccoef];
							nzCoeff[nzCoeffCount++] = pos;
							block[pos] = (Int16)(reader.ReadBit() != 0 ? -mask : mask);
							coefList[listPos] = 0;
							modeList[listPos++] = 0;
							if (--masksCount < 0)
								return;
							break;
						}
					}
				}
			}
		}

		private const Int32 A1 = 2896;
		private const Int32 A2 = 2217;
		private const Int32 A3 = 3784;
		private const Int32 A4 = -5352;

		private static Int32 Mul(Int32 x, Int32 y) => unchecked((Int32)((UInt32)x * (UInt32)y)) >> 11;

		private static void IdctCol(Span<Int32> dest, Int32 dOff, Int32[] src, Int32 sOff)
		{
			if ((src[sOff + 8] | src[sOff + 16] | src[sOff + 24] | src[sOff + 32] | src[sOff + 40] | src[sOff + 48] | src[sOff + 56]) == 0)
			{
				Int32 dc = src[sOff];
				dest[dOff] = dc;
				dest[dOff + 8] = dc;
				dest[dOff + 16] = dc;
				dest[dOff + 24] = dc;
				dest[dOff + 32] = dc;
				dest[dOff + 40] = dc;
				dest[dOff + 48] = dc;
				dest[dOff + 56] = dc;
			}
			else
			{
				Int32 a0 = src[sOff] + src[sOff + 32];
				Int32 a1 = src[sOff] - src[sOff + 32];
				Int32 a2 = src[sOff + 16] + src[sOff + 48];
				Int32 a3 = Mul(A1, src[sOff + 16] - src[sOff + 48]);
				Int32 a4 = src[sOff + 40] + src[sOff + 24];
				Int32 a5 = src[sOff + 40] - src[sOff + 24];
				Int32 a6 = src[sOff + 8] + src[sOff + 56];
				Int32 a7 = src[sOff + 8] - src[sOff + 56];
				Int32 b0 = a4 + a6;
				Int32 b1 = Mul(A3, a5 + a7);
				Int32 b2 = Mul(A4, a5) - b0 + b1;
				Int32 b3 = Mul(A1, a6 - a4) - b2;
				Int32 b4 = Mul(A2, a7) + b3 - b1;
				dest[dOff] = a0 + a2 + b0;
				dest[dOff + 8] = a1 + a3 - a2 + b2;
				dest[dOff + 16] = a1 - a3 + a2 + b3;
				dest[dOff + 24] = a0 - a2 - b4;
				dest[dOff + 32] = a0 - a2 + b4;
				dest[dOff + 40] = a1 - a3 + a2 - b3;
				dest[dOff + 48] = a1 + a3 - a2 - b2;
				dest[dOff + 56] = a0 + a2 - b0;
			}
		}

		private static void IdctRow(Span<Int32> src, Int32 sOff, Byte[] dst, Int32 dOff, Boolean add)
		{
			Int32 a0 = src[sOff] + src[sOff + 4];
			Int32 a1 = src[sOff] - src[sOff + 4];
			Int32 a2 = src[sOff + 2] + src[sOff + 6];
			Int32 a3 = Mul(A1, src[sOff + 2] - src[sOff + 6]);
			Int32 a4 = src[sOff + 5] + src[sOff + 3];
			Int32 a5 = src[sOff + 5] - src[sOff + 3];
			Int32 a6 = src[sOff + 1] + src[sOff + 7];
			Int32 a7 = src[sOff + 1] - src[sOff + 7];
			Int32 b0 = a4 + a6;
			Int32 b1 = Mul(A3, a5 + a7);
			Int32 b2 = Mul(A4, a5) - b0 + b1;
			Int32 b3 = Mul(A1, a6 - a4) - b2;
			Int32 b4 = Mul(A2, a7) + b3 - b1;

			Int32 v0 = (a0 + a2 + b0 + 0x7F) >> 8;
			Int32 v1 = (a1 + a3 - a2 + b2 + 0x7F) >> 8;
			Int32 v2 = (a1 - a3 + a2 + b3 + 0x7F) >> 8;
			Int32 v3 = (a0 - a2 - b4 + 0x7F) >> 8;
			Int32 v4 = (a0 - a2 + b4 + 0x7F) >> 8;
			Int32 v5 = (a1 - a3 + a2 - b3 + 0x7F) >> 8;
			Int32 v6 = (a1 + a3 - a2 - b2 + 0x7F) >> 8;
			Int32 v7 = (a0 + a2 - b0 + 0x7F) >> 8;

			if (add)
			{
				dst[dOff] = unchecked((Byte)(dst[dOff] + v0));
				dst[dOff + 1] = unchecked((Byte)(dst[dOff + 1] + v1));
				dst[dOff + 2] = unchecked((Byte)(dst[dOff + 2] + v2));
				dst[dOff + 3] = unchecked((Byte)(dst[dOff + 3] + v3));
				dst[dOff + 4] = unchecked((Byte)(dst[dOff + 4] + v4));
				dst[dOff + 5] = unchecked((Byte)(dst[dOff + 5] + v5));
				dst[dOff + 6] = unchecked((Byte)(dst[dOff + 6] + v6));
				dst[dOff + 7] = unchecked((Byte)(dst[dOff + 7] + v7));
			}
			else
			{
				dst[dOff] = unchecked((Byte)v0);
				dst[dOff + 1] = unchecked((Byte)v1);
				dst[dOff + 2] = unchecked((Byte)v2);
				dst[dOff + 3] = unchecked((Byte)v3);
				dst[dOff + 4] = unchecked((Byte)v4);
				dst[dOff + 5] = unchecked((Byte)v5);
				dst[dOff + 6] = unchecked((Byte)v6);
				dst[dOff + 7] = unchecked((Byte)v7);
			}
		}

		private static void BinkIdctPut(Byte[] dst, Int32 offset, Int32 stride, Int32[] block)
		{
			Span<Int32> temp = stackalloc Int32[64];
			for (Int32 i = 0; i < 8; i++)
				IdctCol(temp, i, block, i);
			for (Int32 i = 0; i < 8; i++)
				IdctRow(temp, i * 8, dst, offset + i * stride, add: false);
		}

		private static void BinkIdctAdd(Byte[] dst, Int32 offset, Int32 stride, Int32[] block)
		{
			Span<Int32> temp = stackalloc Int32[64];
			for (Int32 i = 0; i < 8; i++)
				IdctCol(temp, i, block, i);
			for (Int32 i = 0; i < 8; i++)
				IdctRow(temp, i * 8, dst, offset + i * stride, add: true);
		}

		private static void ScaleBlock(Byte[] src, Byte[] dst, Int32 offset, Int32 stride)
		{
			for (Int32 j = 0; j < 8; j++)
			{
				Int32 row1 = offset + (j * 2) * stride;
				Int32 row2 = row1 + stride;
				Int32 sOff = j * 8;
				for (Int32 i = 0; i < 8; i++)
				{
					Byte v = src[sOff + i];
					dst[row1 + i * 2] = v;
					dst[row1 + i * 2 + 1] = v;
					dst[row2 + i * 2] = v;
					dst[row2 + i * 2 + 1] = v;
				}
			}
		}

		private static void AddPixels8(Byte[] dst, Int32 offset, Int32 stride, Int16[] block)
		{
			for (Int32 row = 0; row < 8; row++)
			{
				Int32 rowOff = offset + row * stride;
				Int32 bOff = row * 8;
				for (Int32 col = 0; col < 8; col++)
					dst[rowOff + col] = unchecked((Byte)(dst[rowOff + col] + block[bOff + col]));
			}
		}

		private static void CopyBlock(Byte[] src, Byte[] dst, Int32 offset, Int32 stride)
		{
			for (Int32 row = 0; row < 8; row++)
			{
				Int32 rowOff = offset + row * stride;
				Buffer.BlockCopy(src, rowOff, dst, rowOff, 8);
			}
		}

		private static void CopyMotionBlock(Byte[] src, Byte[] dst, Int32 srcX, Int32 srcY, Int32 dstOffset, Int32 stride, Int32 maxW, Int32 maxH)
		{
			for (Int32 row = 0; row < 8; row++)
			{
				Int32 sy = Math.Clamp(srcY + row, 0, maxH - 1);
				Int32 dstRow = dstOffset + row * stride;
				Int32 srcRow = sy * stride;
				for (Int32 col = 0; col < 8; col++)
				{
					Int32 sx = Math.Clamp(srcX + col, 0, maxW - 1);
					dst[dstRow + col] = src[srcRow + sx];
				}
			}
		}

		private static void FillRect(Byte[] dst, Int32 offset, Int32 stride, Int32 width, Int32 height, Byte value)
		{
			for (Int32 row = 0; row < height; row++)
				dst.AsSpan(offset + row * stride, width).Fill(value);
		}

		private void ConvertYuvToBgra(Byte[] bgra)
		{
			Int32 dstIdx = 0;
			for (Int32 y = 0; y < _height; y++)
			{
				Int32 yRow = y * _strideY;
				Int32 uvRow = (y >> 1) * _strideUv;
				for (Int32 x = 0; x < _width; x++)
				{
					Int32 yVal = _curY[yRow + x] - 16;
					Int32 uVal = _curU[uvRow + (x >> 1)] - 128;
					Int32 vVal = _curV[uvRow + (x >> 1)] - 128;

					Int32 c = 298 * yVal;
					Int32 r = (c + 409 * vVal + 128) >> 8;
					Int32 g = (c - 100 * uVal - 208 * vVal + 128) >> 8;
					Int32 b = (c + 516 * uVal + 128) >> 8;

					bgra[dstIdx++] = (Byte)Math.Clamp(b, 0, 255);
					bgra[dstIdx++] = (Byte)Math.Clamp(g, 0, 255);
					bgra[dstIdx++] = (Byte)Math.Clamp(r, 0, 255);
					bgra[dstIdx++] = _hasAlpha && _curA != null ? _curA[yRow + x] : (Byte)255;
				}
			}
		}
	}
}
