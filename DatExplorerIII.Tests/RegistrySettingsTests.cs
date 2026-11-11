namespace DatExplorerIII.Tests
{
	using System;
	using System.Collections.Generic;
	using System.IO;
	using DatExplorerIII.Models.Interface;
	using DatExplorerIII.Services.Platform;
	using Microsoft.Win32;
	using Xunit;

	/// <summary>The preferences kept in the registry: native types, round trip, import of the file of an earlier version.</summary>
	public sealed class RegistrySettingsTests : IDisposable
	{
		private const String TestRoot = @"SOFTWARE\FALLOUT\DatExplorerIII.Tests";

		private readonly String _key = TestRoot + @"\" + Guid.NewGuid().ToString("N");
		private readonly String _folder = Path.Combine(Path.GetTempPath(), "DatExplorerIII.Tests", Path.GetRandomFileName());

		public void Dispose()
		{
			Registry.CurrentUser.DeleteSubKeyTree(_key, false);
			using (RegistryKey? root = Registry.CurrentUser.OpenSubKey(TestRoot))
			{
				if (root is { SubKeyCount: 0, ValueCount: 0 })
				{
					root.Close();
					Registry.CurrentUser.DeleteSubKeyTree(TestRoot, false);
				}
			}

			if (Directory.Exists(_folder))
				Directory.Delete(_folder, true);
		}

		[Fact]
		public void Settings_AreWrittenWithTheTypesOfTheRegistry()
		{
			SettingsService service = new(new RegistrySettingsStore(_key), null);
			service.Data.SortDescending = true;
			service.Data.AudioVolume = 42;
			service.Data.Language = "fr";
			service.Data.TreeWidth = 213.5;
			service.Data.RecentFiles = [@"C:\Games\master.dat", @"D:\x y\critter.dat"];
			service.Save();

			using RegistryKey key = Registry.CurrentUser.OpenSubKey(_key)!;
			Assert.Equal(RegistryValueKind.DWord, key.GetValueKind("SortDescending"));
			Assert.Equal(1, key.GetValue("SortDescending"));
			Assert.Equal(RegistryValueKind.DWord, key.GetValueKind("AudioVolume"));
			Assert.Equal(42, key.GetValue("AudioVolume"));
			Assert.Equal(RegistryValueKind.String, key.GetValueKind("Language"));
			Assert.Equal("fr", key.GetValue("Language"));
			Assert.Equal("213.5", key.GetValue("TreeWidth"));
			Assert.Equal(RegistryValueKind.MultiString, key.GetValueKind("RecentFiles"));
			Assert.Equal([@"C:\Games\master.dat", @"D:\x y\critter.dat"], (String[])key.GetValue("RecentFiles")!);
		}

		[Fact]
		public void Settings_ComeBackAsTheyWereSaved()
		{
			SettingsService first = new(new RegistrySettingsStore(_key), null);
			first.Data.Theme = "Dark";
			first.Data.ColumnWidths = [100, 80.5, 60, 40];
			first.Data.VisibleExtensions = [".frm", ".pal"];
			first.Data.ExtensionReaders = new() { [".dat"] = ViewerReader.Text };
			first.Data.PreviewLimitsByExtension = new() { [".mve"] = 128 };
			first.Data.Window = new WindowPlacement(10, 20, 800, 600, true);
			first.Data.DisabledMessageChecks = [];
			first.Data.ComparisonOptions = new() { IgnoreCase = true };
			first.Save();

			SettingsData back = new SettingsService(new RegistrySettingsStore(_key), null).Data;
			Assert.Equal("Dark", back.Theme);
			Assert.Equal([100, 80.5, 60, 40], back.ColumnWidths);
			Assert.Equal([".frm", ".pal"], back.VisibleExtensions);
			Assert.Equal(ViewerReader.Text, back.ExtensionReaders[".dat"]);
			Assert.Equal(128, back.PreviewLimitsByExtension[".mve"]);
			Assert.Equal(new WindowPlacement(10, 20, 800, 600, true), back.Window);
			Assert.Empty(back.DisabledMessageChecks);
			Assert.True(back.ComparisonOptions.IgnoreCase);
		}

		[Fact]
		public void ASettingThatIsNull_HasNoValue()
		{
			SettingsService service = new(new RegistrySettingsStore(_key), null);
			service.Data.VisibleExtensions = [".frm"];
			service.Save();
			service.Data.VisibleExtensions = null;
			service.Save();

			using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_key)!)
			{
				Assert.Null(key.GetValue("VisibleExtensions"));
			}

			Assert.Null(new SettingsService(new RegistrySettingsStore(_key), null).Data.VisibleExtensions);
		}

		[Fact]
		public void AValueThatDoesNotFit_KeepsTheDefault()
		{
			using (RegistryKey key = Registry.CurrentUser.CreateSubKey(_key))
			{
				// A text where a flag is needed, a number out of its limits, a list that is not JSON, and a value that is fine.
				key.SetValue("SortDescending", "yes", RegistryValueKind.String);
				key.SetValue("AudioVolume", 900, RegistryValueKind.DWord);
				key.SetValue("ColumnWidths", "not json", RegistryValueKind.String);
				key.SetValue("Theme", "Light", RegistryValueKind.String);
			}

			SettingsData data = new SettingsService(new RegistrySettingsStore(_key), null).Data;
			Assert.False(data.SortDescending);
			Assert.Equal(100, data.AudioVolume);
			Assert.Empty(data.ColumnWidths);
			Assert.Equal("Light", data.Theme);
		}

		[Fact]
		public void TheFileOfAnEarlierVersion_IsImportedOnce()
		{
			FileSettingsStore file = new(_folder);
			file.Write("{\"Theme\":\"Dark\",\"AudioVolume\":55,\"RecentFiles\":[\"a.dat\"]}");

			RegistrySettingsStore registry = new(_key);
			Assert.False(registry.Exists);
			SettingsData data = new SettingsService(registry, file).Data;
			Assert.Equal("Dark", data.Theme);
			Assert.Equal(55, data.AudioVolume);
			Assert.True(registry.Exists);

			// Later the registry rules: a change of the file is not read again.
			file.Write("{\"Theme\":\"Light\"}");
			Assert.Equal("Dark", new SettingsService(registry, file).Data.Theme);
		}

		[Fact]
		public void TheStoreOfFiles_IsOnlyMadeWhenTheRegistryHoldsNothing()
		{
			Int32 made = 0;
			FileSettingsStore file = new(_folder);
			file.Write("{\"Theme\":\"Dark\"}");
			LazySettingsStore lazy = new(() =>
			{
				made++;
				return file;
			});

			// Empty registry: the file is read, once.
			RegistrySettingsStore registry = new(_key);
			Assert.Equal("Dark", new SettingsService(registry, lazy).Data.Theme);
			Assert.Equal(1, made);

			// Settings in the registry: the files are not even looked at.
			Int32 before = made;
			LazySettingsStore untouched = new(() =>
			{
				made++;
				return file;
			});
			_ = new SettingsService(registry, untouched);
			Assert.Equal(before, made);
			Assert.False(untouched.IsMade);
		}

		[Fact]
		public void WithoutPreferences_TheDefaultsAreUsed()
		{
			RegistrySettingsStore registry = new(_key);
			Assert.False(registry.Exists);
			Assert.Null(registry.Read());
			Assert.Equal(new SettingsData().Theme, new SettingsService(registry, null).Data.Theme);
		}
	}
}
