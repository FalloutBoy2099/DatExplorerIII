namespace DatExplorerIII.Tests
{
	using System;
	using System.IO;
	using System.Linq;
	using System.Threading.Tasks;
	using DatExplorerIII.Core;
	using DatExplorerIII.Models.Archives;
	using DatExplorerIII.Models.Graphics;
	using DatExplorerIII.Services.Media;
	using DatExplorerIII.ViewModels;
	using Xunit;

	/// <summary>The cache of thumbnails: its limit, its order, and its use by the contact sheets.</summary>
	public sealed class ThumbnailCacheTests : IDisposable
	{
		private readonly String _root = Path.Combine(Path.GetTempPath(), "DatExplorerIII.Tests", Path.GetRandomFileName());
		private DatArchive? _archive;

		public ThumbnailCacheTests()
		{
			Directory.CreateDirectory(Path.Combine(_root, "pics.dat", "art"));
		}

		public void Dispose()
		{
			_archive?.Dispose();
			Directory.Delete(_root, true);
		}

		private DatEntry[] Entries(Int32 count)
		{
			String folder = Path.Combine(_root, "pics.dat", "art");
			for (Int32 i = 0; i < count; i++)
			{
				File.WriteAllText(Path.Combine(folder, $"f{i}.txt"), "x");
			}

			_archive = DatArchive.OpenFolder(Path.Combine(_root, "pics.dat"));
			return _archive.GetEntries("art").OrderBy(entry => entry.Name).ToArray();
		}

		private static PixelImage Picture(Int32 side) => new(side, side, new Byte[side * side * 4]);

		[Fact]
		public void Cache_DropsTheOldestPicturesPastItsLimit()
		{
			DatEntry[] entries = Entries(4);
			// Each picture takes 400 bytes: the limit holds two.
			ThumbnailCache cache = new(900);
			cache.Add(entries[0], Picture(10));
			cache.Add(entries[1], Picture(10));
			cache.Add(entries[2], Picture(10));

			Assert.Equal(2, cache.Count);
			Assert.Equal(800, cache.Bytes);
			Assert.False(cache.TryGet(entries[0], out _));
			Assert.True(cache.TryGet(entries[1], out _));
			Assert.True(cache.TryGet(entries[2], out _));
		}

		[Fact]
		public void Cache_KeepsTheOnesThatAreUsed()
		{
			DatEntry[] entries = Entries(3);
			ThumbnailCache cache = new(900);
			cache.Add(entries[0], Picture(10));
			cache.Add(entries[1], Picture(10));

			// A picture that is asked for is the most recent one: the other is dropped next.
			Assert.True(cache.TryGet(entries[0], out _));
			cache.Add(entries[2], Picture(10));
			Assert.True(cache.TryGet(entries[0], out _));
			Assert.False(cache.TryGet(entries[1], out _));
		}

		[Fact]
		public void Cache_KeepsTheNewestPicture_EvenWhenItIsOverTheLimit()
		{
			DatEntry[] entries = Entries(2);
			ThumbnailCache cache = new(100);
			cache.Add(entries[0], Picture(20));
			Assert.True(cache.TryGet(entries[0], out PixelImage? picture));
			Assert.Equal(20, picture!.Width);
		}

		[Fact]
		public void Cache_ReplacesThePictureOfAFile()
		{
			DatEntry[] entries = Entries(1);
			ThumbnailCache cache = new(10_000);
			cache.Add(entries[0], Picture(10));
			cache.Add(entries[0], Picture(12));
			Assert.Equal(1, cache.Count);
			Assert.Equal(12 * 12 * 4, cache.Bytes);
			cache.Clear();
			Assert.Equal(0, cache.Count);
			Assert.Equal(0, cache.Bytes);
		}

		[Fact]
		public async Task Sheet_ShowsTheThumbnailsAtOnce_WhenTheyAreKept()
		{
			String folder = Path.Combine(_root, "pics.dat");
			// A PCX of 8 by 8 pixels.
			Byte[] header = new Byte[128];
			header[0] = 0x0A; header[1] = 5; header[2] = 1; header[3] = 8;
			header[8] = 7; header[10] = 7; header[65] = 1; header[66] = 8;
			Byte[] palette = new Byte[769];
			palette[0] = 0x0C;
			File.WriteAllBytes(Path.Combine(folder, "art", "a.pcx"), [.. header, .. new Byte[64], .. palette]);

			using DatArchive archive = DatArchive.OpenFolder(folder);
			ThumbnailCache cache = new();
			using (ContactSheetViewModel first = new(archive, "art", "sheet", _ => { }, cache))
			{
				ContactSheetItem item = first.Items.Single();
				_ = item.Thumbnail;
				for (Int32 wait = 0; wait < 100 && cache.Count == 0; wait++)
				{
					await Task.Delay(50);
				}
			}

			Assert.Equal(1, cache.Count);
			using ContactSheetViewModel second = new(archive, "art", "sheet", _ => { }, cache);
			Assert.NotNull(second.Items.Single().Thumbnail);
			Assert.Equal(8, second.Items.Single().Thumbnail!.Width);
		}
	}
}
