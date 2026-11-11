namespace DatExplorerIII.Tests
{
	using System;
	using System.Buffers.Binary;
	using System.IO;
	using System.Linq;
	using System.Threading.Tasks;
	using DatExplorerIII.Core;
	using DatExplorerIII.Models.Archives;
	using DatExplorerIII.Models.Graphics;
	using DatExplorerIII.Services.Media;
	using DatExplorerIII.ViewModels;
	using Xunit;

	/// <summary>The contact sheet: the thumbnails and the lazy loading of the pictures of a folder.</summary>
	public sealed class ContactSheetTests : IDisposable
	{
		private readonly String _root = Path.Combine(Path.GetTempPath(), "DatExplorerIII.Tests", Path.GetRandomFileName());

		public ContactSheetTests()
		{
			Directory.CreateDirectory(Path.Combine(_root, "pics.dat", "art"));
		}

		public void Dispose()
		{
			Directory.Delete(_root, true);
		}

		/// <summary>A PCX of 256 colors: every pixel has the index given.</summary>
		private static Byte[] Pcx(Int32 width, Int32 height, Byte index, Byte red)
		{
			Byte[] header = new Byte[128];
			header[0] = 0x0A;
			header[1] = 5;
			header[2] = 1;
			header[3] = 8;
			BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (UInt16)(width - 1));
			BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (UInt16)(height - 1));
			header[65] = 1;
			BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(66), (UInt16)width);
			Byte[] body = new Byte[width * height];
			Array.Fill(body, index);
			Byte[] palette = new Byte[769];
			palette[0] = 0x0C;
			palette[1 + (index * 3)] = red;
			return [.. header, .. body, .. palette];
		}

		[Fact]
		public void Fit_ShrinksALargePictureAndKeepsItsProportions()
		{
			Byte[] pixels = new Byte[200 * 100 * 4];
			for (Int32 i = 0; i < pixels.Length; i += 4)
			{
				pixels[i + 2] = 200;
				pixels[i + 3] = 255;
			}

			PixelImage small = ThumbnailMaker.Fit(new PixelImage(200, 100, pixels), 50);
			Assert.Equal(50, small.Width);
			Assert.Equal(25, small.Height);
			Assert.Equal(200, small.Pixels[2]);
			Assert.Equal(255, small.Pixels[3]);
		}

		[Fact]
		public void Fit_DoesNotEnlargeASmallPicture()
		{
			PixelImage picture = new(8, 8, new Byte[8 * 8 * 4]);
			Assert.Same(picture, ThumbnailMaker.Fit(picture, 112));
		}

		[Theory]
		[InlineData("a.pcx", true)]
		[InlineData("a.webp", true)]
		[InlineData("a.frm", true)]
		[InlineData("a.fr3", true)]
		[InlineData("a.msg", false)]
		[InlineData("a.pal", false)]
		public void CanMake_KnowsThePictures(String name, Boolean expected)
		{
			Assert.Equal(expected, ThumbnailMaker.CanMake(name));
		}

		[Fact]
		public void Sheet_ShowsTheSubfoldersAndFiltersByName()
		{
			String folder = Path.Combine(_root, "pics.dat");
			Directory.CreateDirectory(Path.Combine(folder, "art", "inven"));
			File.WriteAllBytes(Path.Combine(folder, "art", "hero.pcx"), Pcx(8, 8, 1, 90));
			File.WriteAllBytes(Path.Combine(folder, "art", "inven", "sword.pcx"), Pcx(8, 8, 1, 90));
			File.WriteAllBytes(Path.Combine(folder, "art", "inven", "helmet.pcx"), Pcx(8, 8, 1, 90));
			File.WriteAllText(Path.Combine(folder, "art", "notes.txt"), "not a picture");

			using DatArchive archive = DatArchive.OpenFolder(folder);
			using ContactSheetViewModel sheet = new(archive, "art", "sheet", _ => { });

			// Only the pictures of the folder itself, until the subfolders are asked for.
			Assert.Equal(["hero.pcx"], sheet.Items.Select(item => item.Name));
			sheet.IncludeSubfolders = true;
			Assert.Equal(["hero.pcx", "helmet.pcx", "sword.pcx"], sheet.Items.Select(item => item.Name));

			sheet.Filter = "HE";
			Assert.Equal(["hero.pcx", "helmet.pcx"], sheet.Items.Select(item => item.Name));
			sheet.Filter = "zzz";
			Assert.Empty(sheet.Items);
			sheet.Filter = String.Empty;
			Assert.Equal(3, sheet.Items.Count);
		}

		[Fact]
		public void Sheet_StartsWithTheSubfolders_WhenTheFolderHoldsNoPictureItself()
		{
			String folder = Path.Combine(_root, "pics.dat");
			Directory.CreateDirectory(Path.Combine(folder, "art", "inven"));
			File.WriteAllBytes(Path.Combine(folder, "art", "inven", "sword.pcx"), Pcx(8, 8, 1, 90));

			using DatArchive archive = DatArchive.OpenFolder(folder);
			using ContactSheetViewModel sheet = new(archive, "art", "sheet", _ => { });
			Assert.True(sheet.IncludeSubfolders);
			Assert.Single(sheet.Items);
		}

		[Fact]
		public void Sheet_KeepsTheSizeOfTheThumbnailsBetweenItsLimits()
		{
			using DatArchive archive = DatArchive.OpenFolder(Path.Combine(_root, "pics.dat"));
			using ContactSheetViewModel sheet = new(archive, "art", "sheet", _ => { });
			sheet.DisplaySize = 5;
			Assert.Equal(ContactSheetViewModel.MinimumDisplaySize, sheet.DisplaySize);
			sheet.DisplaySize = 1000;
			Assert.Equal(ContactSheetViewModel.ThumbnailSize, sheet.DisplaySize);
			Assert.True(sheet.CellWidth > sheet.DisplaySize);
		}

		[Fact]
		public async Task Sheet_ClosedWhileItWorks_DoesNotFailThePictureNorThrow()
		{
			String folder = Path.Combine(_root, "pics.dat");
			for (Int32 i = 0; i < 6; i++)
			{
				File.WriteAllBytes(Path.Combine(folder, "art", $"p{i}.pcx"), Pcx(400, 300, 1, 90));
			}

			TaskScheduler.UnobservedTaskException += OnUnobserved;
			try
			{
				using DatArchive archive = DatArchive.OpenFolder(folder);
				ContactSheetViewModel sheet = new(archive, "art", "sheet", _ => { }, new ThumbnailCache());
				foreach (ContactSheetItem item in sheet.Items)
				{
					_ = item.Thumbnail;
				}

				// Closed while the loads run: nothing is thrown, a picture that was given up is not marked as failed, and asking for
				// a thumbnail afterwards does nothing.
				sheet.Dispose();
				await Task.Delay(300);
				GC.Collect();
				GC.WaitForPendingFinalizers();
				Assert.True(sheet.IsClosed);
				Assert.Empty(_unobserved);
				Assert.All(sheet.Items, item => Assert.False(item.IsFailed));
				Assert.Null(await sheet.MakeThumbnailAsync(sheet.Items[0].Entry));
			}
			finally
			{
				TaskScheduler.UnobservedTaskException -= OnUnobserved;
			}
		}

		private readonly System.Collections.Generic.List<Exception> _unobserved = [];

		private void OnUnobserved(Object? sender, UnobservedTaskExceptionEventArgs e)
		{
			_unobserved.Add(e.Exception);
		}

		[Fact]
		public async Task Sheet_MakesTheThumbnailsOfTheItemsThatAreAskedFor()
		{
			String folder = Path.Combine(_root, "pics.dat");
			File.WriteAllBytes(Path.Combine(folder, "art", "wide.pcx"), Pcx(300, 100, 1, 90));
			File.WriteAllBytes(Path.Combine(folder, "art", "small.pcx"), Pcx(10, 10, 2, 30));
			File.WriteAllBytes(Path.Combine(folder, "art", "broken.pcx"), [0x0A, 5, 1, 8, 1, 2, 3]);

			using DatArchive archive = DatArchive.OpenFolder(folder);
			DatEntry? opened = null;
			using ContactSheetViewModel sheet = new(archive, "art", "sheet", entry => opened = entry);
			Assert.Equal(3, sheet.Items.Count);

			// The thumbnails are made when they are first asked for.
			foreach (ContactSheetItem item in sheet.Items)
			{
				_ = item.Thumbnail;
			}

			for (Int32 wait = 0; wait < 100 && sheet.Items.Any(item => item.Thumbnail == null && !item.IsFailed); wait++)
			{
				await Task.Delay(50);
			}

			ContactSheetItem broken = sheet.Items.Single(item => item.Name == "broken.pcx");
			ContactSheetItem small = sheet.Items.Single(item => item.Name == "small.pcx");
			ContactSheetItem wide = sheet.Items.Single(item => item.Name == "wide.pcx");
			Assert.True(broken.IsFailed);
			Assert.Null(broken.Thumbnail);
			Assert.Equal(10, small.Thumbnail!.Width);
			Assert.Equal(ContactSheetViewModel.ThumbnailSize, wide.Thumbnail!.Width);
			Assert.Equal(53, wide.Thumbnail.Height);

			sheet.OpenCommand.Execute(small);
			Assert.Equal("small.pcx", opened?.Name);
		}
	}
}
