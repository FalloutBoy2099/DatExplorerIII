namespace DatExplorerIII.Services.Interface
{
	using System;
	using System.Windows;

	/// <summary>
	/// The size and vertical spacing of the folders in the tree: updated in the application resources so every folder tree
	/// follows a settings change at once.
	/// </summary>
	public static class FolderTreeMetrics
	{
		public const Int32 DefaultSize = 12;
		public const Int32 DefaultSpacing = 2;
		public const Int32 MinimumSize = 10;
		public const Int32 MaximumSize = 20;
		public const Int32 MinimumSpacing = 0;
		public const Int32 MaximumSpacing = 12;

		public static Int32 Clamp(Int32 value, Int32 minimum, Int32 maximum) => Math.Clamp(value, minimum, maximum);

		public static void Apply(ResourceDictionary? resources, Int32 size, Int32 spacing)
		{
			if (resources == null)
				return;

			Int32 clampedSize = Clamp(size, MinimumSize, MaximumSize);
			Int32 clampedSpacing = Clamp(spacing, MinimumSpacing, MaximumSpacing);
			resources["FolderFontSize"] = (Double)clampedSize;
			resources["FolderIconSize"] = (Double)(clampedSize + 2);
			resources["FolderRowMinHeight"] = (Double)(clampedSize + 10);
			resources["FolderRowMargin"] = new Thickness(0, 0, 0, clampedSpacing);
		}
	}
}
