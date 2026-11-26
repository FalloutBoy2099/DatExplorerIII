namespace DatExplorerIII.Formats.Movies
{
	using System;
	using System.Buffers.Binary;
	using System.Collections.Generic;
	using System.IO;
	using Models.Audio;

	/// <summary>
	/// Reads RAD Game Tools Bink 1 movies (.bik) used by Arcanum and Fallout Tactics.
	/// </summary>
	public static class BikReader
	{
		private const Int32 HeaderSize = 44;
		private const Int32 MaxDimension = 32767;
		private const Int64 MaxPixels = 4096L * 4096;
		private const Int32 MaxFrames = 1_000_000;
		private const UInt32 AlphaFlag = 0x100000;

		public static BikMovie Read(Byte[] data)
		{
			ArgumentNullException.ThrowIfNull(data);
			if (data.Length < HeaderSize)
				throw new InvalidDataException("The Bink movie is too short.");

			if (data[0] != (Byte)'B' || data[1] != (Byte)'I' || data[2] != (Byte)'K')
				throw new InvalidDataException("Not a Bink movie.");

			Byte version = data[3];
			if (version is not ((Byte)'b' or (Byte)'d' or (Byte)'f' or (Byte)'g' or (Byte)'h' or (Byte)'i'))
				throw new InvalidDataException($"Unsupported Bink version '{(Char)version}'.");

			Int32 frameCount = (Int32)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8, 4));
			Int32 width = (Int32)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(20, 4));
			Int32 height = (Int32)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(24, 4));
			UInt32 fpsNum = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(28, 4));
			UInt32 fpsDen = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32, 4));
			UInt32 videoFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(36, 4));
			Int32 trackCount = (Int32)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(40, 4));

			if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension || (Int64)width * height > MaxPixels)
				throw new InvalidDataException("Invalid Bink movie dimensions.");

			if (frameCount <= 0 || frameCount > MaxFrames)
				throw new InvalidDataException("Invalid Bink frame count.");

			if (trackCount < 0 || trackCount > 256)
				throw new InvalidDataException("Invalid Bink audio track count.");

			if (fpsDen == 0)
				fpsDen = 1;

			if (fpsNum == 0)
				fpsNum = 30;

			TimeSpan framePeriod = TimeSpan.FromSeconds((Double)fpsDen / fpsNum);
			Boolean hasAlpha = (videoFlags & AlphaFlag) != 0;

			Int32 audioTableBytes = trackCount * 12;
			Int64 frameTableOffset = HeaderSize + audioTableBytes;
			Int64 frameTableBytes = (Int64)(frameCount + 1) * 4;
			if (frameTableOffset + frameTableBytes > data.Length)
				throw new InvalidDataException("Truncated Bink movie header.");

			Int32 track0SampleRate = 0;
			Int32 track0Flags = 0;
			if (trackCount > 0)
			{
				Int32 srOffset = HeaderSize + trackCount * 4;
				track0SampleRate = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(srOffset, 2));
				track0Flags = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(srOffset + 2, 2));
			}

			List<BikFrameEntry> frames = new(frameCount);
			Boolean isIncomplete = false;
			Int32 pos = (Int32)frameTableOffset;

			UInt32 prevRaw = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
			pos += 4;
			Int32 prevOffset = (Int32)(prevRaw & ~1u);
			Boolean prevKey = (prevRaw & 1u) != 0;

			for (Int32 i = 0; i < frameCount; i++)
			{
				UInt32 nextRaw = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
				pos += 4;
				Int32 nextOffset = (Int32)(nextRaw & ~1u);

				if (prevOffset < 0 || nextOffset < prevOffset || prevOffset >= data.Length)
				{
					isIncomplete = true;
					break;
				}

				Int32 clampedEnd = Math.Min(nextOffset, data.Length);
				if (clampedEnd < nextOffset)
					isIncomplete = true;

				frames.Add(new BikFrameEntry(prevOffset, clampedEnd - prevOffset, prevKey));
				prevOffset = nextOffset;
				prevKey = (nextRaw & 1u) != 0;

				if (isIncomplete)
					break;
			}

			if (frames.Count == 0)
				throw new InvalidDataException("No frames in Bink movie.");

			AudioClip? audio = DecodeTrack0Audio(data, frames, trackCount, track0SampleRate, track0Flags);

			return new BikMovie(data, frames, version, width, height, framePeriod, hasAlpha, trackCount, audio, isIncomplete);
		}

		private static AudioClip? DecodeTrack0Audio(Byte[] data, List<BikFrameEntry> frames, Int32 trackCount, Int32 sampleRate, Int32 flags)
		{
			if (trackCount <= 0 || sampleRate <= 0)
				return null;

			BikAudioDecoder decoder = new(sampleRate, flags);
			List<Byte> pcm = [];

			foreach (BikFrameEntry frame in frames)
			{
				Int32 offset = frame.Offset;
				Int32 end = offset + frame.Length;
				if (offset + 4 > end)
					continue;

				UInt32 packetSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
				if (packetSize > 0 && packetSize <= (UInt32)(end - offset - 4))
					decoder.DecodePacket(data, offset + 4, (Int32)packetSize, pcm);
			}

			return BikAudioDecoder.CreateClip(pcm, decoder.SampleRate, decoder.Channels);
		}
	}
}
