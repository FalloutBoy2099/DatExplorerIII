namespace DatExplorerIII.Services.Interface
{
	using System;
	using System.Windows;

	/// <summary>
	/// The size and spacing of the files in the list/details and large icons views: updated in the application resources
	/// so every file list follows a settings change at once.
	/// </summary>
	public static class FileViewMetrics
	{
		public const Int32 DefaultListSize = 12;
		public const Int32 DefaultListSpacing = 2;
		public const Int32 MinimumListSize = 10;
		public const Int32 MaximumListSize = 20;
		public const Int32 MinimumListSpacing = 0;
		public const Int32 MaximumListSpacing = 12;

		public const Int32 DefaultIconSize = 28;
		public const Int32 DefaultIconSpacing = 1;
		public const Int32 MinimumIconSize = 16;
		public const Int32 MaximumIconSize = 64;
		public const Int32 MinimumIconSpacing = 0;
		public const Int32 MaximumIconSpacing = 16;

		public static Int32 Clamp(Int32 value, Int32 minimum, Int32 maximum) => Math.Clamp(value, minimum, maximum);

		public static void Apply(ResourceDictionary? resources, Int32 listSize, Int32 listSpacing, Int32 iconSize, Int32 iconSpacing)
		{
			if (resources == null)
				return;

			Int32 clampedListSize = Clamp(listSize, MinimumListSize, MaximumListSize);
			Int32 clampedListSpacing = Clamp(listSpacing, MinimumListSpacing, MaximumListSpacing);
			Int32 clampedIconSize = Clamp(iconSize, MinimumIconSize, MaximumIconSize);
			Int32 clampedIconSpacing = Clamp(iconSpacing, MinimumIconSpacing, MaximumIconSpacing);

			resources["FileListFontSize"] = (Double)clampedListSize;
			resources["FileListIconSize"] = (Double)(clampedListSize + 2);
			resources["FileRowMargin"] = new Thickness(0, 0, 0, clampedListSpacing);

			resources["FileIconGlyphSize"] = (Double)clampedIconSize;
			resources["FileIconTileWidth"] = (Double)Math.Max(72, clampedIconSize + 56);
			resources["FileIconMargin"] = new Thickness(clampedIconSpacing);
		}
	}
}
