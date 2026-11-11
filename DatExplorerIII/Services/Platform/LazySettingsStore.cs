namespace DatExplorerIII.Services.Platform
{
	using System;

	/// <summary>
	/// A store that is only made when it is first used. The store of the files of an earlier version copies the file of an older name when
	/// it is made, which must not happen when the registry already holds the settings and the files are never read.
	/// </summary>
	public sealed class LazySettingsStore : ISettingsStore
	{
		private readonly Lazy<ISettingsStore> _store;

		public LazySettingsStore(Func<ISettingsStore> make)
		{
			_store = new Lazy<ISettingsStore>(make);
		}

		/// <summary>True once the store was made.</summary>
		public Boolean IsMade => _store.IsValueCreated;

		public Boolean Exists => _store.Value.Exists;

		public String? Read() => _store.Value.Read();

		public void Write(String json) => _store.Value.Write(json);
	}
}
