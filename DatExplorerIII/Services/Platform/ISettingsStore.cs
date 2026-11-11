namespace DatExplorerIII.Services.Platform
{
	using System;

	/// <summary>
	/// Where the preferences are kept. They travel as JSON text (an object whose members are the settings), so that the way they are
	/// stored does not change how they are read.
	/// </summary>
	public interface ISettingsStore
	{
		/// <summary>True when preferences were saved here.</summary>
		Boolean Exists { get; }

		/// <summary>The preferences as JSON, or null when there are none or they cannot be read.</summary>
		String? Read();

		/// <summary>Saves the preferences. A store that cannot be written does not fail: the preferences are a convenience.</summary>
		void Write(String json);
	}
}
