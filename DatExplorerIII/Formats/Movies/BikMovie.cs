namespace DatExplorerIII.Formats.Movies
{
	using System;
	using System.Collections.Generic;
	using System.Threading;
	using Formats.Audio;
	using Models.Audio;

	internal readonly record struct BikFrameEntry(Int32 Offset, Int32 Length, Boolean IsKeyframe);

	/// <summary>
	/// A Bink 1 movie (.bik) that was read: its size, its speed, its sound, and its frames.
	/// </summary>
	public sealed class BikMovie : IMovie
	{
		internal BikMovie(
			Byte[] data,
			IReadOnlyList<BikFrameEntry> frames,
			Byte version,
			Int32 width,
			Int32 height,
			TimeSpan framePeriod,
			Boolean hasAlpha,
			Int32 audioTrackCount,
			AudioClip? audio,
			Boolean isIncomplete)
		{
			Data = data;
			Frames = frames;
			Version = version;
			Width = width;
			Height = height;
			FramePeriod = framePeriod;
			HasAlpha = hasAlpha;
			AudioTrackCount = audioTrackCount;
			Audio = audio;
			IsIncomplete = isIncomplete;
		}

		public Int32 Width { get; }

		public Int32 Height { get; }

		public TimeSpan FramePeriod { get; }

		public Int32 FrameCount => Frames.Count;

		public Double FramesPerSecond => FramePeriod > TimeSpan.Zero ? 1.0 / FramePeriod.TotalSeconds : 0;

		public TimeSpan Duration => FramePeriod * FrameCount;

		public AudioClip? Audio { get; }

		public Boolean IsIncomplete { get; }

		internal Byte Version { get; }

		internal Boolean HasAlpha { get; }

		internal Int32 AudioTrackCount { get; }

		internal Byte[] Data { get; }

		internal IReadOnlyList<BikFrameEntry> Frames { get; }

		public void BuildCheckpoints(CancellationToken token)
		{
			// Bink files mark keyframes directly in the frame offset table.
		}

		public Byte[]? CreateAudioFrom(TimeSpan start)
		{
			if (Audio == null)
				return null;

			return WavWriter.Slice(Audio.WavData, start);
		}

		public BikFrameReader CreateFrameReader() => new(this);

		IMovieFrameReader IMovie.CreateFrameReader() => CreateFrameReader();
	}
}
