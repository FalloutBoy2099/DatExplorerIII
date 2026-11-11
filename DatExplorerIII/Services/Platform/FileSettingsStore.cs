namespace DatExplorerIII.Services.Platform
{
	using System;
	using System.IO;

	/// <summary>The preferences as a JSON file (the way they were kept before the registry; still the source of the first import).</summary>
	public sealed class FileSettingsStore : ISettingsStore
	{
		private readonly String _path;

		/// <param name="folder">The folder of the file settings.json.</param>
		/// <param name="legacyFolder">The folder of the settings of a former name of the program: its file is copied when there is none in <paramref name="folder"/>.</param>
		public FileSettingsStore(String folder, String? legacyFolder = null)
		{
			_path = Path.Combine(folder, "settings.json");
			if (legacyFolder != null)
				CopyLegacySettings(Path.Combine(legacyFolder, "settings.json"));
		}

		public Boolean Exists => File.Exists(_path);

		public String? Read()
		{
			try
			{
				return File.Exists(_path) ? File.ReadAllText(_path) : null;
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// The file cannot be read: the defaults are used.
				return null;
			}
		}

		public void Write(String json)
		{
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

				// Written aside then put in place: a crash or a full disk in the middle leaves the previous settings, not half a file.
				String temporary = _path + ".tmp";
				File.WriteAllText(temporary, json);
				File.Move(temporary, _path, true);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// Preferences are a convenience: losing them must not disturb the user.
			}
		}

		private void CopyLegacySettings(String legacyPath)
		{
			try
			{
				if (!File.Exists(_path) && File.Exists(legacyPath))
				{
					Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
					File.Copy(legacyPath, _path);
				}
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// The preferences are a convenience: the defaults are used.
			}
		}
	}
}
