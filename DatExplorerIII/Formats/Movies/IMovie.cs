namespace DatExplorerIII.Formats.Movies
{
	using System;
	using System.Threading;
	using Models.Audio;

	/// <summary>
	/// A movie that was read: its size, its speed, its sound, and what is needed to decode its pictures.
	/// </summary>
	public interface IMovie
	{
		Int32 Width { get; }

		Int32 Height { get; }

		/// <summary>The time between two pictures.</summary>
		TimeSpan FramePeriod { get; }

		Int32 FrameCount { get; }

		Double FramesPerSecond { get; }

		TimeSpan Duration { get; }

		/// <summary>The sound of the movie, or null when it has none.</summary>
		AudioClip? Audio { get; }

		/// <summary>True when the data ended before the end of the movie.</summary>
		Boolean IsIncomplete { get; }

		/// <summary>Builds seek checkpoints in the background; stops when <paramref name="token"/> is cancelled.</summary>
		void BuildCheckpoints(CancellationToken token);

		/// <summary>The sound from a moment of the movie, as a WAV file; null when there is no sound at that time.</summary>
		Byte[]? CreateAudioFrom(TimeSpan start);

		/// <summary>Starts decoding the pictures from the first one.</summary>
		IMovieFrameReader CreateFrameReader();
	}

	/// <summary>
	/// Decodes the pictures of a movie one after the other, or jumps to a picture.
	/// </summary>
	public interface IMovieFrameReader
	{
		/// <summary>The number of bytes of a picture as <see cref="ReadFrame"/> gives it.</summary>
		Int32 FrameBytes { get; }

		/// <summary>The number of the picture the next call of <see cref="ReadFrame"/> gives, from 0.</summary>
		Int32 FramePosition { get; }

		/// <summary>Goes back to before the first picture.</summary>
		void Rewind();

		/// <summary>Moves to a picture, so that the next call of <see cref="ReadFrame"/> gives it.</summary>
		void SeekTo(Int32 frame);

		/// <summary>
		/// Decodes the next picture.
		/// </summary>
		/// <param name="bgra">Receives the picture as 32 bit pixels (blue, green, red, alpha), row after row; null to decode without making the picture.</param>
		/// <returns>False when there is no more picture.</returns>
		Boolean ReadFrame(Byte[]? bgra);
	}
}
