namespace DatExplorerIII.Services.Platform
{
	using System;
	using System.IO;
	using System.Linq;
	using System.Reflection;
	using System.Text.Json;
	using Models.Interface;
	using Services.Interface;

	/// <summary>
	/// User preferences, kept in the registry (HKEY_CURRENT_USER\SOFTWARE\FALLOUT\DatExplorerIII). The first time, the preferences that
	/// were kept in a JSON file in the roaming application data folder are brought into the registry.
	/// </summary>
	public sealed class SettingsService
	{
		private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

		private readonly ISettingsStore _store;

		/// <summary>The name of the folder of the settings when the program was called DatExplorerMk2.</summary>
		private const String LegacyFolderName = "DatExplorerMk2";

		public SettingsService()
			: this(
				new RegistrySettingsStore(),
				// The files of the earlier versions are only looked at when the registry holds no settings yet: made at each start, the store
				// of files would copy the file of the oldest name into the application data folder again and again.
				new LazySettingsStore(() => new FileSettingsStore(
					Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DatExplorerIII"),
					Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), LegacyFolderName))))
		{ }

		/// <summary>Preferences kept in a JSON file of a folder (nothing is imported).</summary>
		/// <param name="folder">Where the settings are kept.</param>
		/// <param name="legacyFolder">Where the settings of the former name of the program are; they are copied the first time, when there are none in <paramref name="folder"/>.</param>
		public SettingsService(String folder, String? legacyFolder)
			: this(new FileSettingsStore(folder, legacyFolder), null)
		{ }

		/// <param name="store">Where the preferences are kept.</param>
		/// <param name="importFrom">Where the preferences of an earlier version are: read once, when <paramref name="store"/> holds none.</param>
		public SettingsService(ISettingsStore store, ISettingsStore? importFrom)
		{
			_store = store;
			if (!store.Exists && importFrom?.Read() is { } earlier)
			{
				// What is brought over is cleaned like what is read, then written to its new place.
				store.Write(JsonSerializer.Serialize(Parse(earlier), JsonOptions));
			}

			Data = Load();
		}

		public SettingsData Data { get; }

		public void Save()
		{
			_store.Write(JsonSerializer.Serialize(Data, JsonOptions));
		}

		/// <summary>The settings as JSON text, to keep them in a file or to take them to another computer.</summary>
		public String Export()
		{
			return JsonSerializer.Serialize(Data, JsonOptions);
		}

		/// <summary>
		/// Replaces the settings with the ones of JSON text (as <see cref="Export"/> writes it) and keeps them. A setting that is missing or
		/// not valid in the text gets its default value, as when the settings are read. Nothing changes when the text is not an object of settings.
		/// </summary>
		/// <returns>False when the text is not JSON, or not an object.</returns>
		public Boolean TryImport(String json)
		{
			try
			{
				using JsonDocument document = JsonDocument.Parse(json);
				if (document.RootElement.ValueKind != JsonValueKind.Object)
					return false;
			}
			catch (JsonException)
			{
				return false;
			}

			// The settings that the program holds are the same objects everywhere: their values are replaced, not the object.
			SettingsData imported = Parse(json);
			foreach (PropertyInfo property in typeof(SettingsData).GetProperties(BindingFlags.Public | BindingFlags.Instance))
			{
				if (property.CanRead && property.CanWrite)
					property.SetValue(Data, property.GetValue(imported));
			}

			Save();
			return true;
		}

		private SettingsData Load()
		{
			return _store.Read() is { } json ? Parse(json) : new SettingsData();
		}

		/// <summary>
		/// Reads settings from JSON, one setting at a time: a setting that is not valid (a wrong type, a name of an option that does
		/// not exist, <c>null</c> where a value is needed) keeps its default, and the others are kept. What is not JSON, or not an
		/// object, gives the defaults. The numbers are brought back between their limits.
		/// </summary>
		public static SettingsData Parse(String json)
		{
			SettingsData data = new();
			try
			{
				using JsonDocument document = JsonDocument.Parse(json);
				if (document.RootElement.ValueKind != JsonValueKind.Object)
					return data;

				NullabilityInfoContext nullability = new();
				foreach (PropertyInfo property in typeof(SettingsData).GetProperties(BindingFlags.Public | BindingFlags.Instance))
				{
					if (!property.CanWrite || !document.RootElement.TryGetProperty(property.Name, out JsonElement value))
						continue;

					try
					{
						Object? parsed = value.Deserialize(property.PropertyType, JsonOptions);
						Boolean allowsNull = Nullable.GetUnderlyingType(property.PropertyType) != null || nullability.Create(property).WriteState == NullabilityState.Nullable;
						if (parsed != null || allowsNull)
							property.SetValue(data, parsed);
					}
					catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException or FormatException)
					{
						// This setting is not valid: it keeps its default.
					}
				}
			}
			catch (JsonException)
			{
				return new SettingsData();
			}

			Normalize(data);
			return data;
		}

		/// <summary>Brings back what a hand-made file can get wrong: empty entries in the lists, numbers out of their limits.</summary>
		private static void Normalize(SettingsData data)
		{
			data.RecentFiles.RemoveAll(path => String.IsNullOrWhiteSpace(path));
			data.RecentBrowseFolders.RemoveAll(path => String.IsNullOrWhiteSpace(path));
			data.AudioVolume = Math.Clamp(data.AudioVolume, 0, 100);
			if (!Enum.TryParse(data.SortColumn, out DatSortColumn _))
				data.SortColumn = "Name";

			// The widths of the columns come back whole or not at all (a number of columns that does not fit is an older layout).
			if (data.ColumnWidths.Count != SettingsData.ColumnCount || data.ColumnWidths.Any(width => Double.IsNaN(width) || Double.IsInfinity(width)))
			{
				data.ColumnWidths.Clear();
			}
			else
			{
				data.ColumnWidths = data.ColumnWidths.Select(width => Math.Clamp(width, SettingsData.MinimumColumnWidth, SettingsData.MaximumColumnWidth)).ToList();
			}

			// A block width that is not a number, or too small to be one, is the width of the design (0).
			if (Double.IsNaN(data.TreeWidth) || Double.IsInfinity(data.TreeWidth) || data.TreeWidth < SettingsData.MinimumTreeWidth)
				data.TreeWidth = 0;

			data.TreeWidth = Math.Min(data.TreeWidth, SettingsData.MaximumColumnWidth);
			if (Double.IsNaN(data.PreviewShare) || Double.IsInfinity(data.PreviewShare) || data.PreviewShare <= 0)
			{
				data.PreviewShare = 0;
			}
			else
			{
				data.PreviewShare = Math.Clamp(data.PreviewShare, SettingsData.MinimumPreviewShare, SettingsData.MaximumPreviewShare);
			}

			data.DisabledMessageChecks = data.DisabledMessageChecks.Where(kind => Enum.IsDefined(kind)).Distinct().ToList();

			data.ScrollBarWidth = ScrollBarMetrics.Clamp(data.ScrollBarWidth, ScrollBarMetrics.MinimumWidth, ScrollBarMetrics.MaximumWidth);
			data.ScrollBarMinimumThumb = ScrollBarMetrics.Clamp(data.ScrollBarMinimumThumb, ScrollBarMetrics.MinimumThumbLength, ScrollBarMetrics.MaximumThumbLength);
			data.FolderSize = FolderTreeMetrics.Clamp(data.FolderSize, FolderTreeMetrics.MinimumSize, FolderTreeMetrics.MaximumSize);
			data.FolderSpacing = FolderTreeMetrics.Clamp(data.FolderSpacing, FolderTreeMetrics.MinimumSpacing, FolderTreeMetrics.MaximumSpacing);
			data.FileListSize = FileViewMetrics.Clamp(data.FileListSize, FileViewMetrics.MinimumListSize, FileViewMetrics.MaximumListSize);
			data.FileListSpacing = FileViewMetrics.Clamp(data.FileListSpacing, FileViewMetrics.MinimumListSpacing, FileViewMetrics.MaximumListSpacing);
			data.FileIconSize = FileViewMetrics.Clamp(data.FileIconSize, FileViewMetrics.MinimumIconSize, FileViewMetrics.MaximumIconSize);
			data.FileIconSpacing = FileViewMetrics.Clamp(data.FileIconSpacing, FileViewMetrics.MinimumIconSpacing, FileViewMetrics.MaximumIconSpacing);
		}
	}
}