namespace DatExplorerIII.Services.Media
{
	using System;
	using System.IO;
	using Formats.Graphics;
	using Models.Graphics;

	/// <summary>
	/// Makes the small pictures of a contact sheet: reads a picture file (the usual formats, the sprites and pictures of Fallout,
	/// the art of Arcanum, the pictures of Fallout Tactics) and shrinks it to fit a square.
	/// </summary>
	public static class ThumbnailMaker
	{
		private static readonly String[] PictureExtensions =
		[
			".png", ".bmp", ".dib", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".tif", ".tiff", ".ico", ".wdp", ".jxr", ".pcx", ".tga", ".dds", ".webp", ".qoi",
		];

		/// <summary>True for a file a thumbnail can be made of.</summary>
		public static Boolean CanMake(String fileName)
		{
			String extension = Path.GetExtension(fileName).ToLowerInvariant();
			return Array.IndexOf(PictureExtensions, extension) >= 0 || IsSprite(extension) || extension is ".rix" or ".art" or ".zar";
		}

		private static Boolean IsSprite(String extension) => extension is ".frm" or ".fr0" or ".fr1" or ".fr2" or ".fr3" or ".fr4" or ".fr5";

		/// <summary>
		/// Makes the thumbnail of a file.
		/// </summary>
		/// <param name="palette">The palette of the sprites of Fallout (which is not in the file).</param>
		/// <param name="size">The largest side of the thumbnail, in pixels.</param>
		/// <exception cref="InvalidDataException">The file is not a picture that can be read.</exception>
		public static PixelImage Make(String fileName, Byte[] data, Palette palette, Int32 size)
		{
			String extension = Path.GetExtension(fileName).ToLowerInvariant();
			PixelImage picture;
			if (IsSprite(extension))
			{
				FrmFrame frame = FrmReader.Read(data).Directions[0].Frames[0];
				picture = ImageRenderer.Render(frame, frame.Width, frame.Height, palette);
			}
			else if (extension == ".art")
			{
				ArtImage art = ArtReader.Read(data);
				FrmFrame frame = art.Image.Directions[0].Frames[0];
				picture = ImageRenderer.Render(frame, frame.Width, frame.Height, art.Palettes.Count > 0 ? art.Palettes[0] : palette);
			}
			else if (extension == ".rix")
			{
				picture = ImageRenderer.Render(RixReader.Read(data));
			}
			else if (extension == ".zar")
			{
				picture = ImageRenderer.Render(ZarReader.Read(data));
			}
			else
			{
				picture = PictureDecoder.Decode(data, extension);
			}

			return Fit(picture, size);
		}

		/// <summary>Shrinks a picture to fit a square (averaging the pixels it covers); a picture that fits is not enlarged.</summary>
		public static PixelImage Fit(PixelImage source, Int32 size)
		{
			if (source.Width <= size && source.Height <= size)
				return source;

			Double scale = (Double)size / Math.Max(source.Width, source.Height);
			Int32 width = Math.Max(1, (Int32)Math.Round(source.Width * scale));
			Int32 height = Math.Max(1, (Int32)Math.Round(source.Height * scale));
			Byte[] pixels = new Byte[width * height * 4];
			for (Int32 y = 0; y < height; y++)
			{
				Int32 top = (Int32)((Int64)y * source.Height / height);
				Int32 bottom = Math.Max(top + 1, (Int32)((Int64)(y + 1) * source.Height / height));
				for (Int32 x = 0; x < width; x++)
				{
					Int32 left = (Int32)((Int64)x * source.Width / width);
					Int32 right = Math.Max(left + 1, (Int32)((Int64)(x + 1) * source.Width / width));
					Int64 blue = 0, green = 0, red = 0, alpha = 0;
					Int32 count = 0;
					for (Int32 sy = top; sy < bottom; sy++)
					{
						for (Int32 sx = left; sx < right; sx++)
						{
							Int32 offset = ((sy * source.Width) + sx) * 4;
							Int32 a = source.Pixels[offset + 3];
							blue += source.Pixels[offset] * a;
							green += source.Pixels[offset + 1] * a;
							red += source.Pixels[offset + 2] * a;
							alpha += a;
							count++;
						}
					}

					Int32 target = ((y * width) + x) * 4;
					if (alpha > 0)
					{
						// The colors are averaged by their opacity, so that a transparent pixel does not darken the edge.
						pixels[target] = (Byte)(blue / alpha);
						pixels[target + 1] = (Byte)(green / alpha);
						pixels[target + 2] = (Byte)(red / alpha);
						pixels[target + 3] = (Byte)(alpha / count);
					}
				}
			}

			return new PixelImage(width, height, pixels);
		}
	}
}
