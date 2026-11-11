namespace DatExplorerIII.Services.Media
{
	using System;
	using System.IO;
	using System.Threading;
	using Core;
	using Formats.Graphics;
	using Models.Archives;
	using Models.Graphics;

	/// <summary>
	/// Reads a picture file of any of the formats the program knows (the usual picture files, the sprites and pictures of Fallout, the
	/// art of Arcanum, the pictures of Fallout Tactics) into pixels. For a file that holds several pictures it is the first one.
	/// </summary>
	public static class PictureLoader
	{
		/// <summary>True for a file that <see cref="Load"/> reads.</summary>
		public static Boolean CanLoad(String fileName)
		{
			String extension = Path.GetExtension(fileName).ToLowerInvariant();
			return PictureFormats.IsPictureFile(fileName) || IsSprite(extension) || extension is ".rix" or ".art" or ".zar";
		}

		private static Boolean IsSprite(String extension) => extension is ".frm" or ".fr0" or ".fr1" or ".fr2" or ".fr3" or ".fr4" or ".fr5";

		/// <param name="palette">The palette of the sprites of Fallout (which is not in the file).</param>
		/// <exception cref="InvalidDataException">The file is not a picture that can be read.</exception>
		public static PixelImage Load(String fileName, Byte[] data, Palette palette, CancellationToken cancellationToken = default)
		{
			cancellationToken.ThrowIfCancellationRequested();
			String extension = Path.GetExtension(fileName).ToLowerInvariant();
			if (IsSprite(extension))
			{
				FrmFrame frame = FrmReader.Read(data).Directions[0].Frames[0];
				return ImageRenderer.Render(frame, frame.Width, frame.Height, palette);
			}

			if (extension == ".art")
			{
				ArtImage art = ArtReader.Read(data);
				FrmFrame frame = art.Image.Directions[0].Frames[0];
				return ImageRenderer.Render(frame, frame.Width, frame.Height, art.Palettes.Count > 0 ? art.Palettes[0] : palette);
			}

			return extension switch
			{
				".rix" => ImageRenderer.Render(RixReader.Read(data)),
				".zar" => ImageRenderer.Render(ZarReader.Read(data)),
				_ => PictureDecoder.Decode(data, extension, cancellationToken),
			};
		}

		/// <summary>The palette of the sprites of Fallout: color.pal of the archive, else the one the program holds.</summary>
		public static Palette FindPalette(DatArchive archive)
		{
			DatEntry? file = null;
			foreach (DatEntry entry in archive.Entries)
			{
				if (!entry.IsDamaged && entry.Name.Equals("color.pal", StringComparison.OrdinalIgnoreCase))
				{
					file = entry;
					break;
				}
			}

			if (file != null)
			{
				try
				{
					return PaletteReader.Read(archive.ReadData(file));
				}
				catch (Exception exception) when (exception is InvalidDataException or DatException or IOException)
				{
					// The palette of the game is used.
				}
			}

			return DefaultPalette.Palette;
		}
	}
}
