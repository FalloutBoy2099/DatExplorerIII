namespace DatExplorerIII.Formats.Graphics
{
	using System;
	using System.Buffers.Binary;
	using System.Collections.Generic;
	using System.IO;
	using System.Threading;
	using System.Text;
	using Models.Graphics;
	using WebP;

	/// <summary>
	/// Reads the pictures of WebP (.webp): the RIFF container with its chunks (VP8 for lossy pictures, VP8L for lossless ones, ALPH for the
	/// transparency of a lossy picture, VP8X for the extended format), with decoders of the program. The first image of an animation is shown.
	/// </summary>
	public static class WebPReader
	{
		/// <summary>The pictures larger than this (in pixels) are not decoded: they would take too much memory.</summary>
		private const Int64 MaxPixels = 100L * 1024 * 1024;

		/// <summary>
		/// What the pictures of an animation may take together, in bytes: an animation is kept as whole canvases, one for each picture, so a
		/// long one is cut after the pictures that fit (a hundred pictures of 1000 by 300 pixels).
		/// </summary>
		private const Int64 MaxAnimationBytes = 128L * 1024 * 1024;

		/// <summary>What <see cref="Describe"/> says of a file that holds an animation.</summary>
		public const String AnimatedDescription = "animated";

		/// <summary>True when the data starts like a WebP file.</summary>
		public static Boolean IsWebP(ReadOnlySpan<Byte> data)
		{
			return data.Length >= 20 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8);
		}

		/// <summary>How the picture is stored ("lossy", "lossless", "animated"), or an empty text when the data is not a WebP file.</summary>
		public static String Describe(ReadOnlySpan<Byte> data)
		{
			if (!IsWebP(data))
				return String.Empty;

			Int32 position = 12;
			String kind = String.Empty;
			while (position + 8 <= data.Length)
			{
				String id = Encoding.ASCII.GetString(data.Slice(position, 4));
				Int64 size = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 4)..]);
				switch (id)
				{
					case "VP8 ":
						return kind.Length > 0 ? kind : "lossy";
					case "VP8L":
						return kind.Length > 0 ? kind : "lossless";
					case "ANIM":
					case "ANMF":
						kind = AnimatedDescription;
						break;
					default:
						break;
				}

				Int64 next = position + 8 + size + (size & 1);
				if (next > data.Length)
					break;

				position = (Int32)next;
			}

			return kind;
		}

		/// <exception cref="InvalidDataException">The data is not a valid WebP file.</exception>
		public static PixelImage Read(Byte[] data, CancellationToken cancellationToken = default)
		{
			if (!IsWebP(data))
				throw new InvalidDataException("This is not a WebP picture.");

			try
			{
				return ReadChunks(data, cancellationToken);
			}
			catch (Exception exception) when (exception is IndexOutOfRangeException or ArgumentException or OverflowException)
			{
				throw new InvalidDataException("The WebP picture is damaged.", exception);
			}
		}

		private readonly record struct Chunk(String Id, Int32 Start, Int32 Size);

		/// <summary>A frame of an animation: where it is drawn on the canvas, and how it is combined with what is under it.</summary>
		private sealed record FrameInfo(Int32 X, Int32 Y, Int32 Width, Int32 Height, Int32 Duration, Boolean DisposeToBackground, Boolean NoBlend, Chunk Image, Chunk? Alpha);

		/// <summary>One picture of an animation, as the whole canvas, and how long it stays (in milliseconds).</summary>
		public sealed record WebPFrame(PixelImage Image, Int32 Duration);

		/// <summary>The pictures of an animation, and how many times it plays (0 for ever).</summary>
		public sealed record WebPAnimation(IReadOnlyList<WebPFrame> Frames, Int32 LoopCount);

		/// <summary>
		/// Reads every picture of an animation, each one as the whole canvas (the frames are drawn over the previous ones, with their
		/// blending and disposal, as the reference decoder does). A picture that is not animated gives one frame.
		/// </summary>
		/// <exception cref="InvalidDataException">The data is not a valid WebP file.</exception>
		public static IReadOnlyList<WebPFrame> ReadFrames(Byte[] data, CancellationToken cancellationToken = default) => ReadAnimation(data, cancellationToken).Frames;

		/// <summary>The pictures of an animation (see <see cref="ReadFrames"/>) and how many times it plays.</summary>
		/// <exception cref="InvalidDataException">The data is not a valid WebP file.</exception>
		public static WebPAnimation ReadAnimation(Byte[] data, CancellationToken cancellationToken = default)
		{
			if (!IsWebP(data))
				throw new InvalidDataException("This is not a WebP picture.");

			try
			{
				IReadOnlyList<WebPFrame> frames = Parse(data, Int32.MaxValue, out Int32 loopCount, cancellationToken);
				return new WebPAnimation(frames, loopCount);
			}
			catch (Exception exception) when (exception is IndexOutOfRangeException or ArgumentException or OverflowException)
			{
				throw new InvalidDataException("The WebP picture is damaged.", exception);
			}
		}

		private static PixelImage ReadChunks(Byte[] data, CancellationToken token) => Parse(data, 1, out _, token)[0].Image;

		private static IReadOnlyList<WebPFrame> Parse(Byte[] data, Int32 maxFrames, out Int32 loopCount, CancellationToken token)
		{
			loopCount = 0;
			Int32 canvasWidth = 0;
			Int32 canvasHeight = 0;
			Chunk? alpha = null;
			List<FrameInfo> frames = [];
			Int32 position = 12;
			while (position + 8 <= data.Length)
			{
				String id = Encoding.ASCII.GetString(data, position, 4);
				Int64 declared = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 4));
				Int32 start = position + 8;
				Int32 size = (Int32)Math.Min(declared, data.Length - start);
				switch (id)
				{
					case "VP8X":
						if (size < 10)
							throw new InvalidDataException("The extended header is incomplete.");

						canvasWidth = (data[start + 4] | (data[start + 5] << 8) | (data[start + 6] << 16)) + 1;
						canvasHeight = (data[start + 7] | (data[start + 8] << 8) | (data[start + 9] << 16)) + 1;
						break;
					case "ALPH":
						alpha = new Chunk(id, start, size);
						break;
					case "ANIM":
						// The color of the background (not used: the canvas starts clear), then the number of loops.
						if (size >= 6)
							loopCount = data[start + 4] | (data[start + 5] << 8);

						break;
					case "VP8 ":
					case "VP8L":
						if (frames.Count == 0)
							return [new WebPFrame(DecodeImage(data, new Chunk(id, start, size), alpha, token), 0)];

						break;
					case "ANMF":
						frames.Add(ReadFrameInfo(data, start, size));
						if (frames.Count >= maxFrames)
							return Compose(data, canvasWidth, canvasHeight, frames, token);

						break;
					default:
						break;
				}

				position = start + (Int32)Math.Min(declared + (declared & 1), data.Length - start);
			}

			if (frames.Count == 0)
				throw new InvalidDataException("The WebP picture holds no image.");

			return Compose(data, canvasWidth, canvasHeight, frames, token);
		}

		private static FrameInfo ReadFrameInfo(Byte[] data, Int32 start, Int32 size)
		{
			if (size < 16)
				throw new InvalidDataException("The frame is incomplete.");

			Int32 x = 2 * (data[start] | (data[start + 1] << 8) | (data[start + 2] << 16));
			Int32 y = 2 * (data[start + 3] | (data[start + 4] << 8) | (data[start + 5] << 16));
			Int32 width = (data[start + 6] | (data[start + 7] << 8) | (data[start + 8] << 16)) + 1;
			Int32 height = (data[start + 9] | (data[start + 10] << 8) | (data[start + 11] << 16)) + 1;
			Int32 duration = data[start + 12] | (data[start + 13] << 8) | (data[start + 14] << 16);
			Int32 flags = data[start + 15];

			Int32 position = start + 16;
			Int32 limit = start + size;
			Chunk? alpha = null;
			while (position + 8 <= limit)
			{
				String id = Encoding.ASCII.GetString(data, position, 4);
				Int32 chunkSize = (Int32)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 4)), (UInt32)(limit - position - 8));
				Chunk chunk = new(id, position + 8, chunkSize);
				if (id == "ALPH")
					alpha = chunk;
				else if (id is "VP8 " or "VP8L")
					return new FrameInfo(x, y, width, height, duration, (flags & 1) != 0, (flags & 2) != 0, chunk, alpha);

				position += 8 + chunkSize + (chunkSize & 1);
			}

			throw new InvalidDataException("The frame holds no image.");
		}

		/// <summary>Whether a frame has a transparency of its own (the reference decoder skips the blending of the frames that have none).</summary>
		private static Boolean HasAlpha(Byte[] data, FrameInfo frame)
		{
			return frame.Image.Id == "VP8L"
				? Vp8lDecoder.ReadHeader(data, frame.Image.Start, frame.Image.Size).HasAlpha
				: frame.Alpha != null;
		}

		/// <summary>Blends a pixel BGRA over another one, neither being premultiplied (the arithmetic of the reference decoder).</summary>
		private static void Blend(Byte[] canvas, Int32 offset, Byte[] under)
		{
			Int32 sourceAlpha = canvas[offset + 3];
			if (sourceAlpha == 0)
			{
				Array.Copy(under, offset, canvas, offset, 4);
				return;
			}

			Int32 underFactor = (under[offset + 3] * (256 - sourceAlpha)) >> 8;
			Int32 alpha = sourceAlpha + underFactor;
			UInt32 scale = (1u << 24) / (UInt32)alpha;
			for (Int32 channel = 0; channel < 3; channel++)
			{
				UInt32 unscaled = (UInt32)((canvas[offset + channel] * sourceAlpha) + (under[offset + channel] * underFactor));
				canvas[offset + channel] = (Byte)((unscaled * scale) >> 24);
			}

			canvas[offset + 3] = (Byte)alpha;
		}

		private static IReadOnlyList<WebPFrame> Compose(Byte[] data, Int32 canvasWidth, Int32 canvasHeight, List<FrameInfo> infos, CancellationToken token)
		{
			if (canvasWidth <= 0 || canvasHeight <= 0)
				throw new InvalidDataException("The canvas of the animation has no size.");

			if ((Int64)canvasWidth * canvasHeight > MaxPixels / 8)
				throw new InvalidDataException("The picture is too large.");

			Int32 canvasBytes = canvasWidth * canvasHeight * 4;
			// The frames are kept whole: past the memory they may take the animation is cut.
			Int32 limit = (Int32)Math.Max(1, Math.Min(Int32.MaxValue, MaxAnimationBytes / canvasBytes));
			Byte[] canvas = new Byte[canvasBytes];
			Byte[] disposed = new Byte[canvasBytes];
			List<WebPFrame> result = [];
			FrameInfo? previous = null;
			Boolean previousWasKey = false;

			Boolean IsFull(FrameInfo frame) => frame.Width == canvasWidth && frame.Height == canvasHeight;

			for (Int32 n = 0; n < infos.Count && n < limit; n++)
			{
				FrameInfo frame = infos[n];
				token.ThrowIfCancellationRequested();
				PixelImage image = DecodeImage(data, frame.Image, frame.Alpha, token);
				if (image.Width != frame.Width || image.Height != frame.Height || frame.X + frame.Width > canvasWidth || frame.Y + frame.Height > canvasHeight)
					throw new InvalidDataException("A frame does not fit the canvas.");

				Boolean key = n == 0
					|| ((!HasAlpha(data, frame) || frame.NoBlend) && IsFull(frame))
					|| (previous!.DisposeToBackground && (IsFull(previous) || previousWasKey));
				if (key)
					Array.Clear(canvas);
				else
					Array.Copy(disposed, canvas, canvasBytes);

				for (Int32 row = 0; row < frame.Height; row++)
				{
					Array.Copy(image.Pixels, row * frame.Width * 4, canvas, (((frame.Y + row) * canvasWidth) + frame.X) * 4, frame.Width * 4);
				}

				if (n > 0 && !frame.NoBlend && !key)
				{
					for (Int32 row = 0; row < frame.Height; row++)
					{
						Int32 y = frame.Y + row;
						for (Int32 column = 0; column < frame.Width; column++)
						{
							Int32 x = frame.X + column;
							Int32 offset = ((y * canvasWidth) + x) * 4;
							if (canvas[offset + 3] == 255)
								continue;

							// What the previous frame left to the background is clear: the pixel stays as the frame has it.
							if (previous!.DisposeToBackground && x >= previous.X && x < previous.X + previous.Width && y >= previous.Y && y < previous.Y + previous.Height)
								continue;

							Blend(canvas, offset, disposed);
						}
					}
				}

				result.Add(new WebPFrame(new PixelImage(canvasWidth, canvasHeight, (Byte[])canvas.Clone()), frame.Duration));
				previous = frame;
				previousWasKey = key;
				Array.Copy(canvas, disposed, canvasBytes);
				if (frame.DisposeToBackground)
				{
					for (Int32 row = 0; row < frame.Height; row++)
					{
						Array.Clear(disposed, (((frame.Y + row) * canvasWidth) + frame.X) * 4, frame.Width * 4);
					}
				}
			}

			return result;
		}

		private static PixelImage DecodeImage(Byte[] data, Chunk image, Chunk? alpha, CancellationToken token)
		{
			if (image.Id == "VP8L")
			{
				(Int32 width, Int32 height, Boolean hasAlpha) = Vp8lDecoder.ReadHeader(data, image.Start, image.Size);
				if ((Int64)width * height > MaxPixels)
					throw new InvalidDataException("The picture is too large.");

				UInt32[] argb = Vp8lDecoder.Decode(data, image.Start, image.Size, out _, out _, token);
				Byte[] pixels = new Byte[width * height * 4];
				for (Int32 i = 0; i < argb.Length; i++)
				{
					UInt32 value = argb[i];
					pixels[i * 4] = (Byte)value;
					pixels[(i * 4) + 1] = (Byte)(value >> 8);
					pixels[(i * 4) + 2] = (Byte)(value >> 16);
					pixels[(i * 4) + 3] = hasAlpha ? (Byte)(value >> 24) : (Byte)255;
				}

				return new PixelImage(width, height, pixels);
			}

			(Int32 lossyWidth, Int32 lossyHeight) = Vp8Decoder.ReadSize(data, image.Start, image.Size);
			if ((Int64)lossyWidth * lossyHeight > MaxPixels)
				throw new InvalidDataException("The picture is too large.");

			Vp8Decoder.Frame frame = Vp8Decoder.Decode(data, image.Start, image.Size, token);
			Byte[]? alphaPlane = alpha is { } chunk ? DecodeAlpha(data, chunk, lossyWidth, lossyHeight, token) : null;
			return new PixelImage(lossyWidth, lossyHeight, ToBgra(frame, alphaPlane));
		}

		// ---- Transparency of the lossy pictures ------------------------------------------------------------------------------

		private static Byte[] DecodeAlpha(Byte[] data, Chunk chunk, Int32 width, Int32 height, CancellationToken token)
		{
			if (chunk.Size < 1)
				throw new InvalidDataException("The transparency is incomplete.");

			Int32 header = data[chunk.Start];
			Int32 method = header & 3;
			Int32 filter = (header >> 2) & 3;
			Byte[] plane = new Byte[width * height];
			if (method == 0)
			{
				if (chunk.Size - 1 < plane.Length)
					throw new InvalidDataException("The transparency is incomplete.");

				Array.Copy(data, chunk.Start + 1, plane, 0, plane.Length);
			}
			else if (method == 1)
			{
				UInt32[] argb = Vp8lDecoder.DecodeHeaderless(data, chunk.Start + 1, chunk.Size - 1, width, height, token);
				for (Int32 i = 0; i < plane.Length; i++)
				{
					plane[i] = (Byte)(argb[i] >> 8);
				}
			}
			else
			{
				throw new InvalidDataException("The compression of the transparency is not known.");
			}

			if (filter != 0)
				Unfilter(plane, width, height, filter);

			return plane;
		}

		/// <summary>Undoes the prediction of the transparency (1 horizontal, 2 vertical, 3 gradient).</summary>
		private static void Unfilter(Byte[] plane, Int32 width, Int32 height, Int32 filter)
		{
			for (Int32 y = 0; y < height; y++)
			{
				Int32 row = y * width;
				Int32 previous = row - width;
				if (y == 0 || filter == 1)
				{
					Int32 predictor = y == 0 ? 0 : plane[previous];
					for (Int32 x = 0; x < width; x++)
					{
						plane[row + x] = (Byte)(plane[row + x] + predictor);
						predictor = plane[row + x];
					}
				}
				else if (filter == 2)
				{
					for (Int32 x = 0; x < width; x++)
					{
						plane[row + x] = (Byte)(plane[row + x] + plane[previous + x]);
					}
				}
				else
				{
					Int32 top = plane[previous];
					Int32 topLeft = top;
					Int32 left = top;
					for (Int32 x = 0; x < width; x++)
					{
						top = plane[previous + x];
						Int32 predicted = left + top - topLeft;
						predicted = predicted < 0 ? 0 : predicted > 255 ? 255 : predicted;
						left = (Byte)(plane[row + x] + predicted);
						topLeft = top;
						plane[row + x] = (Byte)left;
					}
				}
			}
		}

		// ---- Colors ----------------------------------------------------------------------------------------------------------

		private static Int32 MultHi(Int32 v, Int32 coefficient) => (v * coefficient) >> 8;

		private static Int32 Clip8(Int32 v) => (v & ~((256 << 6) - 1)) == 0 ? v >> 6 : v < 0 ? 0 : 255;

		private static void YuvToBgra(Int32 y, Int32 u, Int32 v, Byte[] dst, Int32 offset)
		{
			dst[offset] = (Byte)Clip8(MultHi(y, 19077) + MultHi(u, 33050) - 17685);
			dst[offset + 1] = (Byte)Clip8(MultHi(y, 19077) - MultHi(u, 6419) - MultHi(v, 13320) + 8708);
			dst[offset + 2] = (Byte)Clip8(MultHi(y, 19077) + MultHi(v, 26149) - 14234);
			dst[offset + 3] = 255;
		}

		/// <summary>Converts the planes to pixels, spreading the colors over the pixels as the reference decoder does ("fancy" upsampling).</summary>
		private static Byte[] ToBgra(Vp8Decoder.Frame frame, Byte[]? alpha)
		{
			Int32 width = frame.Width;
			Int32 height = frame.Height;
			Byte[] bgra = new Byte[width * height * 4];

			// Two lines of pixels at a time, from the lines of colors above and below them.
			void Pair(Int32 topLine, Int32 bottomLine, Int32 topUv, Int32 curUv)
			{
				Int32 yTop = topLine * frame.YStride;
				Int32 yBottom = bottomLine < 0 ? -1 : bottomLine * frame.YStride;
				Int32 uvTop = topUv * frame.UvStride;
				Int32 uvCur = curUv * frame.UvStride;
				Int32 topDst = topLine * width;
				Int32 bottomDst = bottomLine * width;
				Int32 lastPair = (width - 1) >> 1;
				Int32 tlU = frame.U[uvTop], tlV = frame.V[uvTop];
				Int32 lU = frame.U[uvCur], lV = frame.V[uvCur];

				YuvToBgra(frame.Y[yTop], ((3 * tlU) + lU + 2) >> 2, ((3 * tlV) + lV + 2) >> 2, bgra, topDst * 4);
				if (yBottom >= 0)
					YuvToBgra(frame.Y[yBottom], ((3 * lU) + tlU + 2) >> 2, ((3 * lV) + tlV + 2) >> 2, bgra, bottomDst * 4);

				for (Int32 x = 1; x <= lastPair; x++)
				{
					Int32 tU = frame.U[uvTop + x], tV = frame.V[uvTop + x];
					Int32 cU = frame.U[uvCur + x], cV = frame.V[uvCur + x];
					Int32 avgU = tlU + tU + lU + cU + 8;
					Int32 avgV = tlV + tV + lV + cV + 8;
					Int32 diag12U = (avgU + (2 * (tU + lU))) >> 3;
					Int32 diag12V = (avgV + (2 * (tV + lV))) >> 3;
					Int32 diag03U = (avgU + (2 * (tlU + cU))) >> 3;
					Int32 diag03V = (avgV + (2 * (tlV + cV))) >> 3;

					Int32 topOffset = topDst + (2 * x) - 1;
					YuvToBgra(frame.Y[yTop + (2 * x) - 1], (diag12U + tlU) >> 1, (diag12V + tlV) >> 1, bgra, topOffset * 4);
					YuvToBgra(frame.Y[yTop + (2 * x)], (diag03U + tU) >> 1, (diag03V + tV) >> 1, bgra, (topOffset + 1) * 4);
					if (yBottom >= 0)
					{
						Int32 bottomOffset = bottomDst + (2 * x) - 1;
						YuvToBgra(frame.Y[yBottom + (2 * x) - 1], (diag03U + lU) >> 1, (diag03V + lV) >> 1, bgra, bottomOffset * 4);
						YuvToBgra(frame.Y[yBottom + (2 * x)], (diag12U + cU) >> 1, (diag12V + cV) >> 1, bgra, (bottomOffset + 1) * 4);
					}

					tlU = tU;
					tlV = tV;
					lU = cU;
					lV = cV;
				}

				if ((width & 1) == 0)
				{
					YuvToBgra(frame.Y[yTop + width - 1], ((3 * tlU) + lU + 2) >> 2, ((3 * tlV) + lV + 2) >> 2, bgra, (topDst + width - 1) * 4);
					if (yBottom >= 0)
						YuvToBgra(frame.Y[yBottom + width - 1], ((3 * lU) + tlU + 2) >> 2, ((3 * lV) + tlV + 2) >> 2, bgra, (bottomDst + width - 1) * 4);
				}
			}

			Pair(0, -1, 0, 0);
			Int32 line = 1;
			for (; line + 1 < height; line += 2)
			{
				Pair(line, line + 1, (line - 1) / 2, (line + 1) / 2);
			}

			if (line < height)
			{
				// An even height: the last line is on its own, with the last line of colors.
				Pair(line, -1, (line - 1) / 2, (line - 1) / 2);
			}

			if (alpha != null)
			{
				for (Int32 i = 0; i < alpha.Length; i++)
				{
					bgra[(i * 4) + 3] = alpha[i];
				}
			}

			return bgra;
		}
	}
}
