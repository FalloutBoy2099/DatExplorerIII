namespace DatExplorerIII.Tests
{
	using System;
	using System.Buffers.Binary;
	using System.IO;
	using System.Threading.Tasks;
	using DatExplorerIII.Core;
	using DatExplorerIII.Formats.Movies;
	using DatExplorerIII.Models.Interface;
	using DatExplorerIII.Services.Platform;
	using DatExplorerIII.ViewModels.Viewer;

	public sealed class BikTests
	{
		[Fact]
		public void FileViewers_And_PreviewLimits_RecognizeBik()
		{
			Assert.True(FileViewers.TryGetKind("intro.bik", out FileViewerKind kind));
			Assert.Equal(FileViewerKind.Video, kind);
			Assert.True(FileViewers.TryGetKind("INTRO.BIK", out kind));
			Assert.Equal(FileViewerKind.Video, kind);

			PreviewLimits.Set(PreviewLimits.DefaultMegabytes, PreviewLimits.DefaultByExtension());
			Assert.Equal(1536L * 1024 * 1024, PreviewLimits.For("intro.bik"));
		}

		[Fact]
		public void BikReader_RejectsInvalidOrTruncatedData()
		{
			Assert.Throws<InvalidDataException>(() => BikReader.Read(new Byte[10]));

			Byte[] badMagic = new Byte[64];
			badMagic[0] = (Byte)'N';
			Assert.Throws<InvalidDataException>(() => BikReader.Read(badMagic));

			// Huge dimensions (16384 x 16384) must be rejected before frame buffer allocation.
			Byte[] huge = new Byte[44 + 8 + 4];
			huge[0] = (Byte)'B';
			huge[1] = (Byte)'I';
			huge[2] = (Byte)'K';
			huge[3] = (Byte)'i';
			BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(8, 4), 1);
			BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(20, 4), 16384);
			BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(24, 4), 16384);
			BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(44, 4), 52u | 1u);
			BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(48, 4), 56u);
			Assert.Throws<InvalidDataException>(() => BikReader.Read(huge));
		}

		[Fact]
		public void BikReader_ReadsMinimalSyntheticBikMovie()
		{
			// 44-byte header + 2 frame offsets (8 bytes) + 1 empty frame (4 bytes)
			Byte[] data = new Byte[44 + 8 + 4];
			data[0] = (Byte)'B';
			data[1] = (Byte)'I';
			data[2] = (Byte)'K';
			data[3] = (Byte)'i';
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4, 4), (UInt32)(data.Length - 8));
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8, 4), 1); // 1 frame
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12, 4), 4);
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16, 4), 1);
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20, 4), 16); // width
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24, 4), 16); // height
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28, 4), 30); // fpsNum
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32, 4), 1);  // fpsDen
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(36, 4), 0);  // flags
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40, 4), 0);  // tracks
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(44, 4), 52u | 1u); // frame 0 keyframe at 52
			BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(48, 4), 56u);      // end at 56

			BikMovie movie = BikReader.Read(data);
			Assert.Equal(16, movie.Width);
			Assert.Equal(16, movie.Height);
			Assert.Equal(1, movie.FrameCount);
			Assert.Equal(30.0, movie.FramesPerSecond, 2);
			Assert.Null(movie.Audio);
			Assert.False(movie.IsIncomplete);

			BikFrameReader reader = movie.CreateFrameReader();
			Byte[] bgra = new Byte[reader.FrameBytes];
			Assert.True(reader.ReadFrame(bgra));
			Assert.Equal(1, reader.FramePosition);
			Assert.False(reader.ReadFrame(bgra));
		}

		[Fact]
		public void RealBikFiles_DecodeFramesAndAudio_WhenPresent()
		{
			String[] paths =
			[
				@"C:\Games\Fallout Tactics\core\movie\death.bik",
				@"C:\Games\Fallout Tactics\core\movie\intro.BIK",
				@"C:\Games\Arcanum\modules\Arcanum\movies\SierraLogo.bik",
				@"C:\Games\Arcanum\modules\Arcanum\movies\02112.bik",
			];

			foreach (String path in paths)
			{
				if (!File.Exists(path))
					continue;

				BikMovie movie = BikReader.Read(File.ReadAllBytes(path));
				Assert.True(movie.Width > 0 && movie.Height > 0);
				Assert.True(movie.FrameCount > 0);
				BikFrameReader reader = movie.CreateFrameReader();
				Byte[] bgra = new Byte[reader.FrameBytes];

				// Decode first 10 frames (or all if fewer)
				Int32 toDecode = Math.Min(10, movie.FrameCount);
				for (Int32 i = 0; i < toDecode; i++)
					Assert.True(reader.ReadFrame(bgra), $"Failed at frame {i} of {path}");

				// Seek back to 0 and forward to middle
				reader.SeekTo(0);
				Assert.True(reader.ReadFrame(bgra));
				if (movie.FrameCount > 20)
				{
					reader.SeekTo(20);
					Assert.True(reader.ReadFrame(bgra));
				}
			}
		}

		[Fact]
		public async Task UnknownExtensionOver2MB_AsksConfirmationBeforeOpening()
		{
			String tempDir = Path.Combine(Path.GetTempPath(), "DatExplorerIII_UnknownTest_" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(tempDir);
			try
			{
				String largeUnknown = Path.Combine(tempDir, "huge.xyz");
				String smallUnknown = Path.Combine(tempDir, "small.xyz");
				File.WriteAllBytes(largeUnknown, new Byte[2 * 1024 * 1024 + 100]);
				File.WriteAllBytes(smallUnknown, new Byte[1024]);

				using DatArchive archive = DatArchive.OpenFolder(tempDir);
				using ViewerViewModel viewer = new(new ManualUiThread());

				// Small unknown opens immediately without confirmation
				await viewer.LoadAsync(archive, archive.Find("small.xyz")!);
				Assert.False(viewer.CanConfirmOpen);
				Assert.True(viewer.IsText);

				// Large unknown (> 2 MB) does NOT open until confirmed
				await viewer.LoadAsync(archive, archive.Find("huge.xyz")!);
				Assert.True(viewer.CanConfirmOpen);
				Assert.True(viewer.HasMessage);
				Assert.False(viewer.IsText);

				// Confirming opens it
				Assert.True(viewer.ConfirmOpenCommand.CanExecute(null));
				viewer.ConfirmOpenCommand.Execute(null);
				for (Int32 i = 0; i < 100 && (viewer.CanConfirmOpen || viewer.IsLoading || !viewer.IsText); i++)
					await Task.Delay(20);
				Assert.False(viewer.CanConfirmOpen);
				Assert.True(viewer.IsText);
			}
			finally
			{
				Directory.Delete(tempDir, true);
			}
		}
	}
}
