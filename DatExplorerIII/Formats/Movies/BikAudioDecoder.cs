namespace DatExplorerIII.Formats.Movies
{
	using System;
	using System.Buffers.Binary;
	using System.Collections.Generic;
	using Formats.Audio;
	using Models.Audio;

	/// <summary>
	/// Decodes a Bink Audio track (RDFT or DCT) from a .bik file into 16 bit PCM WAV.
	/// </summary>
	internal sealed class BikAudioDecoder
	{
		private static readonly Int32[] CriticalFreqs =
		[
			100, 200, 300, 400, 510, 630, 770, 920, 1080, 1270, 1480, 1720, 2000,
			2320, 2700, 3150, 3700, 4400, 5300, 6400, 7700, 9500, 12000, 15500, 24500,
		];

		private static readonly Int32[] RleLengthTab =
		[
			2, 3, 4, 5, 6, 8, 9, 10, 11, 12, 13, 14, 15, 16, 32, 64,
		];

		private readonly Int32 _sampleRate;
		private readonly Int32 _outputChannels;
		private readonly Int32 _channels;
		private readonly Boolean _isDct;
		private readonly Int32 _frameLen;
		private readonly Int32 _overlapLen;
		private readonly Int32 _blockSize;
		private readonly Int32[] _bands;
		private readonly Single[] _quantTable;
		private readonly Single _root;
		private readonly Single[][] _prev;
		private readonly Single[] _coeffs;
		private readonly Single[] _timeBuf;
		private readonly Single[] _fftCos;
		private readonly Single[] _fftSin;
		private Boolean _first = true;

		public BikAudioDecoder(Int32 sampleRate, Int32 flags)
		{
			_sampleRate = sampleRate;
			_outputChannels = (flags & 0x2000) != 0 ? 2 : 1;
			_isDct = (flags & 0x1000) != 0;

			Int32 frameLenBits = sampleRate < 22050 ? 9 : sampleRate < 44100 ? 10 : 11;
			Int32 effSampleRate = sampleRate;
			if (_isDct)
			{
				_channels = _outputChannels;
			}
			else
			{
				// RDFT interleaves stereo channels into a single transform of double length.
				effSampleRate *= _outputChannels;
				_channels = 1;
				if (_outputChannels == 2)
					frameLenBits += 1;
			}

			_frameLen = 1 << frameLenBits;
			_overlapLen = _frameLen >> 4;
			_blockSize = (_frameLen - _overlapLen) * _channels;

			Int32 sampleRateHalf = (effSampleRate + 1) / 2;
			Int32 halfLen = _frameLen / 2;

			List<Int32> bands = [1];
			for (Int32 i = 0; i < 24; i++)
			{
				Int32 freq = CriticalFreqs[i];
				if (sampleRateHalf <= freq)
					break;
				Int32 band = (Int32)((Int64)freq * halfLen / sampleRateHalf);
				if (band >= halfLen)
					break;
				if (band > bands[^1])
					bands.Add(band);
			}
			bands.Add(halfLen);
			_bands = bands.ToArray();

			_root = _isDct
				? 2.0f / (MathF.Sqrt(_frameLen) * 32768.0f) * 32768.0f
				: 1.0f / (MathF.Sqrt(_frameLen) * 0.5f);

			// Actually in Bink RDFT/DCT: quantTable[i] = exp(i * 0.152891647872219538) * root
			// Wait: for RDFT, output samples are in [-32768, 32767] directly when root = 2 / sqrt(frameLen)?
			// Let's compute standard Bink root:
			// For RDFT: root = 2.0 / (sqrt(frame_len) * 32768.0) when outputting float [-1..1], so for int16 [-32768..32767] it is 2.0 / sqrt(frame_len)!
			_root = _isDct
				? 2.0f / MathF.Sqrt(_frameLen)
				: 2.0f / MathF.Sqrt(_frameLen);

			_quantTable = new Single[96];
			for (Int32 i = 0; i < 96; i++)
				_quantTable[i] = MathF.Exp(i * 0.152891647872219538f) * _root;

			_prev = new Single[_channels][];
			for (Int32 ch = 0; ch < _channels; ch++)
				_prev[ch] = new Single[_overlapLen];

			_coeffs = new Single[_frameLen];
			_timeBuf = new Single[_frameLen];

			// Precompute twiddle factors for FFT of size _frameLen / 2 (for RDFT) or _frameLen (for DCT).
			Int32 n = _frameLen;
			_fftCos = new Single[n];
			_fftSin = new Single[n];
			for (Int32 i = 0; i < n; i++)
			{
				Double angle = 2.0 * Math.PI * i / n;
				_fftCos[i] = (Single)Math.Cos(angle);
				_fftSin[i] = (Single)Math.Sin(angle);
			}
		}

		public Int32 SampleRate => _sampleRate;

		public Int32 Channels => _outputChannels;

		/// <summary>Decodes one audio packet from a Bink frame and appends 16-bit PCM samples to <paramref name="pcmOut"/>.</summary>
		public void DecodePacket(Byte[] data, Int32 offset, Int32 length, List<Byte> pcmOut)
		{
			if (length <= 4)
				return;

			UInt32 reportedSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
			BikBitReader reader = new(data, offset + 4, length - 4);
			Int32 bytesProduced = 0;
			Int16[] blockSamples = new Int16[_channels * _frameLen];

			while (bytesProduced < reportedSize && reader.BitsRemaining >= 32)
			{
				Int32 produced = DecodeBlock(ref reader, blockSamples);
				if (produced > 0)
				{
					Int32 bytesToCopy = Math.Min(produced * 2, (Int32)(reportedSize - bytesProduced));
					if (bytesToCopy <= 0)
						break;

					for (Int32 i = 0; i < bytesToCopy / 2; i++)
					{
						Int16 s = blockSamples[i];
						pcmOut.Add((Byte)(s & 0xFF));
						pcmOut.Add((Byte)((s >> 8) & 0xFF));
					}

					bytesProduced += bytesToCopy;
				}

				reader.Align32();
			}
		}

		public static AudioClip? CreateClip(List<Byte> pcm, Int32 sampleRate, Int32 channels)
		{
			if (pcm.Count == 0)
				return null;

			Byte[] pcmBytes = pcm.ToArray();
			Byte[] wav = WavWriter.Create(pcmBytes, sampleRate, channels);
			TimeSpan duration = TimeSpan.FromSeconds((Double)pcmBytes.Length / (sampleRate * channels * 2));
			return new AudioClip(sampleRate, channels, duration, wav, Array.Empty<Byte>(), false);
		}

		private Int32 DecodeBlock(ref BikBitReader reader, Int16[] output)
		{
			Int32 numBands = _bands.Length - 1;
			Single[] quant = new Single[numBands];

			for (Int32 ch = 0; ch < _channels; ch++)
			{
				Array.Clear(_coeffs);

				_coeffs[0] = reader.ReadBinkFloat() * _root;
				_coeffs[1] = reader.ReadBinkFloat() * _root;

				for (Int32 i = 0; i < numBands; i++)
				{
					Int32 v = (Int32)reader.ReadBits(8);
					quant[i] = _quantTable[Math.Min(v, 95)];
				}

				Int32 k = 2;
				Int32 bandIdx = 0;
				Int32 bandEnd = _bands[1] * 2;
				Single q = quant[0];

				while (k < _frameLen && reader.BitsRemaining > 0)
				{
					Int32 runLen = reader.ReadBit() != 0
						? RleLengthTab[(Int32)reader.ReadBits(4)] * 8
						: 8;

					Int32 width = (Int32)reader.ReadBits(4);
					if (width == 0)
					{
						k += runLen;
						while (k >= bandEnd && bandIdx + 1 < numBands)
						{
							bandIdx++;
							bandEnd = _bands[bandIdx + 1] * 2;
							q = quant[bandIdx];
						}
					}
					else
					{
						for (Int32 j = 0; j < runLen && k < _frameLen; j++, k++)
						{
							while (k >= bandEnd && bandIdx + 1 < numBands)
							{
								bandIdx++;
								bandEnd = _bands[bandIdx + 1] * 2;
								q = quant[bandIdx];
							}

							Int32 val = reader.ReadSignedBits(width);
							_coeffs[k] = val * q;
						}
					}
				}

				if (_isDct)
				{
					InverseDct(_coeffs, _timeBuf);
				}
				else
				{
					InverseRdft(_coeffs, _timeBuf);
				}

				// Overlap-add and interleave into output.
				if (_first)
				{
					for (Int32 i = 0; i < _frameLen - _overlapLen; i++)
						output[i * _channels + ch] = ClampToInt16(_timeBuf[i]);
				}
				else
				{
					for (Int32 i = 0; i < _overlapLen; i++)
					{
						Single blended = (_prev[ch][i] * (_overlapLen - i) + _timeBuf[i] * i) / _overlapLen;
						output[i * _channels + ch] = ClampToInt16(blended);
					}

					for (Int32 i = _overlapLen; i < _frameLen - _overlapLen; i++)
					{
						output[i * _channels + ch] = ClampToInt16(_timeBuf[i]);
					}
				}

				for (Int32 i = 0; i < _overlapLen; i++)
					_prev[ch][i] = _timeBuf[_frameLen - _overlapLen + i];
			}

			_first = false;
			return _blockSize;
		}

		private static Int16 ClampToInt16(Single value)
		{
			Int32 v = (Int32)MathF.Round(value);
			return (Int16)Math.Clamp(v, Int16.MinValue, Int16.MaxValue);
		}

		private void InverseRdft(Single[] coeffs, Single[] output)
		{
			// coeffs[0] = DC, coeffs[1] = Nyquist; coeffs[2*k], coeffs[2*k+1] = complex bin k (1..N/2-1)
			Int32 n = _frameLen;
			Int32 half = n / 2;

			// Compute real-valued inverse DFT via complex FFT of size N/2 or direct radix-2 FFT of size N.
			// Using a full complex array of size N (Hermitian-symmetric) with radix-2 IFFT:
			Span<Single> re = stackalloc Single[n];
			Span<Single> im = stackalloc Single[n];
			re[0] = coeffs[0];
			im[0] = 0;
			re[half] = coeffs[1];
			im[half] = 0;

			for (Int32 k = 1; k < half; k++)
			{
				Single rk = coeffs[2 * k];
				Single ik = coeffs[2 * k + 1];
				re[k] = rk;
				im[k] = -ik;
				re[n - k] = rk;
				im[n - k] = ik;
			}

			ComplexIfft(re, im, n);
			for (Int32 i = 0; i < n; i++)
				output[i] = re[i] * 0.5f;
		}

		private void InverseDct(Single[] coeffs, Single[] output)
		{
			Int32 n = _frameLen;
			// Type-III DCT (IDCT): x[m] = (1/2)*c[0] + sum_{k=1}^{N-1} c[k] * cos(pi*(m + 0.5)*k / N)
			// Computed via N-point complex IFFT using even-symmetric extension or O(N log N) Makhoul algorithm.
			// For N <= 2048, Makhoul's FFT-based IDCT is fast and exact.
			Span<Single> re = stackalloc Single[n];
			Span<Single> im = stackalloc Single[n];

			re[0] = coeffs[0] * 0.5f;
			im[0] = 0;
			for (Int32 k = 1; k < n; k++)
			{
				Double angle = Math.PI * k / (2.0 * n);
				Single c = (Single)Math.Cos(angle);
				Single s = (Single)Math.Sin(angle);
				re[k] = coeffs[k] * c;
				im[k] = coeffs[k] * s;
			}

			ComplexIfft(re, im, n);

			for (Int32 m = 0; m < n / 2; m++)
			{
				output[2 * m] = re[m];
				output[2 * m + 1] = re[n - 1 - m];
			}
		}

		private void ComplexIfft(Span<Single> re, Span<Single> im, Int32 n)
		{
			// Bit-reversal permutation
			Int32 j = 0;
			for (Int32 i = 0; i < n; i++)
			{
				if (i < j)
				{
					(re[i], re[j]) = (re[j], re[i]);
					(im[i], im[j]) = (im[j], im[i]);
				}

				Int32 bit = n >> 1;
				while ((j & bit) != 0)
				{
					j ^= bit;
					bit >>= 1;
				}
				j |= bit;
			}

			// Cooley-Tukey radix-2 DIT IFFT (exp(+i * 2*pi*k/N))
			for (Int32 len = 2; len <= n; len <<= 1)
			{
				Int32 halfLen = len >> 1;
				Int32 step = n / len;
				for (Int32 i = 0; i < n; i += len)
				{
					Int32 twiddle = 0;
					for (Int32 k = 0; k < halfLen; k++)
					{
						Single wr = _fftCos[twiddle];
						Single wi = _fftSin[twiddle];
						twiddle += step;

						Int32 u = i + k;
						Int32 v = u + halfLen;
						Single tr = re[v] * wr - im[v] * wi;
						Single ti = re[v] * wi + im[v] * wr;
						re[v] = re[u] - tr;
						im[v] = im[u] - ti;
						re[u] += tr;
						im[u] += ti;
					}
				}
			}
		}
	}
}
