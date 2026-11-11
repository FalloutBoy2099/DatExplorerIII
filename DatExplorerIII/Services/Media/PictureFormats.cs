namespace DatExplorerIII.Services.Media
{
	using System;
	using System.Collections.Generic;
	using System.IO;

	/// <summary>The formats of the usual picture files the program reads (the pictures of the games have readers of their own).</summary>
	public enum PictureKind
	{
		Png,
		Bmp,
		Jpeg,
		Gif,
		Tiff,
		Icon,
		JpegXr,
		WebP,
		Qoi,
		Dds,
		Pcx,
		Tga,
	}

	/// <summary>A picture format as recognized in a file: the format, how the pixels are stored in it, and whether it holds an animation.</summary>
	/// <param name="Detail">How the pixels are stored ("lossy", "DXT5 (BC3)"...), or an empty text.</param>
	public readonly record struct PictureFormat(PictureKind Kind, String Detail = "", Boolean IsAnimated = false)
	{
		/// <summary>The name of the format as the viewer shows it: "PNG", "DDS (BC7)", "WebP (animated)".</summary>
		public String Name => Kind switch
		{
			PictureKind.Png => "PNG",
			PictureKind.Bmp => "BMP",
			PictureKind.Jpeg => "JPEG",
			PictureKind.Gif => "GIF",
			PictureKind.Tiff => "TIFF",
			PictureKind.Icon => "ICO",
			PictureKind.JpegXr => "JPEG XR",
			PictureKind.WebP => "WebP",
			PictureKind.Qoi => "QOI",
			PictureKind.Dds => "DDS",
			PictureKind.Pcx => "PCX",
			_ => "TGA",
		};

		public override String ToString() => Detail.Length > 0 ? $"{Name} ({Detail})" : Name;
	}

	/// <summary>The extensions of the usual picture files: the only list of them, for the viewer, the contact sheet and the file kinds.</summary>
	public static class PictureFormats
	{
		/// <summary>The extensions (lower case, with a dot) of the files <see cref="PictureDecoder"/> reads.</summary>
		public static IReadOnlyList<String> Extensions { get; } =
		[
			".png", ".bmp", ".dib", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".tif", ".tiff", ".ico", ".wdp", ".jxr", ".pcx", ".tga", ".dds", ".webp", ".qoi",
		];

		private static readonly HashSet<String> Set = new(Extensions, StringComparer.OrdinalIgnoreCase);

		/// <summary>True for a file whose extension is one of a usual picture format.</summary>
		public static Boolean IsPictureFile(String fileName) => Set.Contains(Path.GetExtension(fileName));
	}
}
