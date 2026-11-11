namespace DatExplorerIII.Tests
{
	using System;
	using System.IO;
	using System.Text.Json;
	using DatExplorerIII.Models.Interface;
	using DatExplorerIII.Services.Platform;
	using Xunit;

	/// <summary>The settings taken to a file and back.</summary>
	public sealed class SettingsTransferTests : IDisposable
	{
		private readonly String _root = Path.Combine(Path.GetTempPath(), "DatExplorerIII.Tests", Path.GetRandomFileName());

		public void Dispose()
		{
			if (Directory.Exists(_root))
				Directory.Delete(_root, true);
		}

		[Fact]
		public void Export_IsReadBackByAnotherInstallation()
		{
			SettingsService source = new(Path.Combine(_root, "a"), null);
			source.Data.Theme = "Dark";
			source.Data.AudioVolume = 33;
			source.Data.RecentFiles = [@"C:\x.dat"];
			source.Data.Window = new WindowPlacement(1, 2, 300, 200, false);

			SettingsService target = new(Path.Combine(_root, "b"), null);
			Assert.True(target.TryImport(source.Export()));

			Assert.Equal("Dark", target.Data.Theme);
			Assert.Equal(33, target.Data.AudioVolume);
			Assert.Equal([@"C:\x.dat"], target.Data.RecentFiles);
			Assert.Equal(new WindowPlacement(1, 2, 300, 200, false), target.Data.Window);

			// They were kept as well: a new start reads them.
			Assert.Equal("Dark", new SettingsService(Path.Combine(_root, "b"), null).Data.Theme);
		}

		[Fact]
		public void Import_ReplacesWhatIsInTheFile_AndResetsWhatIsNot()
		{
			SettingsService service = new(Path.Combine(_root, "c"), null);
			SettingsData data = service.Data;
			data.Theme = "Dark";
			data.AudioVolume = 10;

			Assert.True(service.TryImport("{\"AudioVolume\": 70}"));

			// The object of the settings is the same one (the windows hold it): a setting that is not in the file gets its default.
			Assert.Same(data, service.Data);
			Assert.Equal(70, data.AudioVolume);
			Assert.Equal(new SettingsData().Theme, data.Theme);
		}

		[Fact]
		public void Import_RefusesWhatIsNotAnObjectOfSettings_AndChangesNothing()
		{
			SettingsService service = new(Path.Combine(_root, "d"), null);
			service.Data.Theme = "Dark";

			Assert.False(service.TryImport("not json at all"));
			Assert.False(service.TryImport("[1, 2, 3]"));
			Assert.False(service.TryImport("\"text\""));
			Assert.Equal("Dark", service.Data.Theme);
		}

		[Fact]
		public void Import_CleansTheValuesLikeTheyAreCleanedWhenRead()
		{
			SettingsService service = new(Path.Combine(_root, "e"), null);
			Assert.True(service.TryImport("{\"AudioVolume\": 900, \"Theme\": 5}"));
			Assert.Equal(100, service.Data.AudioVolume);
			Assert.Equal(new SettingsData().Theme, service.Data.Theme);
		}

		[Fact]
		public void Export_IsAnObjectOfJson()
		{
			using JsonDocument document = JsonDocument.Parse(new SettingsService(Path.Combine(_root, "f"), null).Export());
			Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
			Assert.True(document.RootElement.TryGetProperty("Theme", out _));
		}
	}
}
