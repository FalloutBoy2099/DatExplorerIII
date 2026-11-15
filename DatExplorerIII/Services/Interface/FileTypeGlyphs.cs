namespace DatExplorerIII.Services.Interface
{
	using System;
	using System.IO;

	/// <summary>
	/// Chooses a Segoe Fluent / MDL2 icon glyph for a file according to its extension, for the large icons view.
	/// </summary>
	public static class FileTypeGlyphs
	{
		public static String GetLargeGlyph(String fileName, Boolean isDamaged, Boolean isNew)
		{
			if (isDamaged)
				return "\uE7BA";

			String ext = Path.GetExtension(fileName).ToLowerInvariant();
			return ext switch
			{
				".map" or ".sec" or ".mis" or ".jmp" => "\uE707",
				".mve" or ".bik" or ".avi" or ".mp4" or ".mkv" or ".webm" => "\uE714",
				".acm" or ".wav" or ".mp3" or ".ogg" or ".lip" or ".aaf" => "\uE8D6",
				".frm" or ".fr0" or ".fr1" or ".fr2" or ".fr3" or ".fr4" or ".fr5"
					or ".art" or ".spr" or ".png" or ".jpg" or ".jpeg" or ".bmp"
					or ".gif" or ".webp" or ".rix" or ".fon" or ".tga" or ".pcx"
					or ".dds" or ".ico" => "\uE91B",
				".pro" or ".chr" or ".ent" or ".mob" or ".fac" or ".itm" => "\uE77B",
				".ssl" or ".int" or ".scr" or ".lua" or ".h" or ".cs" or ".bat" or ".ps1" => "\uE943",
				".cfg" or ".ini" or ".json" or ".xml" or ".yaml" or ".yml" or ".toml"
					or ".lst" or ".gam" or ".var" or ".sve" or ".pal" => "\uE713",
				".msg" or ".mes" or ".dlg" or ".csv" or ".tsv" => "\uE8BD",
				".txt" or ".bio" or ".log" or ".md" or ".rtf" or ".pdf" => "\uE8A5",
				".dat" or ".bos" or ".zip" or ".7z" or ".rar" => "\uF012",
				".exe" or ".dll" => "\uE756",
				_ => isNew ? "\uE8A5" : "\uE7C3",
			};
		}
	}
}
