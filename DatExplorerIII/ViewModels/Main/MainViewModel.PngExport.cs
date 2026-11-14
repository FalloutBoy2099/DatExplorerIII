namespace DatExplorerIII.ViewModels.Main
{
	using System;
	using System.Collections.Generic;
	using System.IO;
	using System.Linq;
	using System.Threading.Tasks;
	using Core;
	using Models.Archives;
	using Models.Graphics;
	using Models.Interface;
	using Services.Interface;
	using Services.Media;

	public sealed partial class MainViewModel
	{
		/// <summary>A picture that is exported, and the file it is written to.</summary>
		private readonly record struct PngExportItem(DatEntry Entry, String Target);

		/// <summary>True when something that can be exported as a picture is selected (the files, else the folder).</summary>
		private Boolean CanExportPng() => CanBrowse() && (SelectedItems.Count > 0 || SelectedFolder != null);

		/// <summary>
		/// Writes the selected pictures (or the ones of the selected folder and its subfolders) as PNG files in a folder, keeping the
		/// folders of the archive, or all in the same folder as the extraction does. A file that holds several pictures gives the first.
		/// </summary>
		internal async Task ExportPngAsync(Object? parameter)
		{
			if (CurrentDocument is not { } document)
				return;

			IEnumerable<DatEntry> source = SelectedItems.Count > 0
				? CollectEntries(document, SelectedItems)
				: SelectedFolder is { } folder ? document.Archive.GetEntriesUnder(folder.Path) : [];
			List<DatEntry> pictures = source.Where(entry => !entry.IsDamaged && PictureLoader.CanLoad(entry.Name)).ToList();
			if (pictures.Count == 0)
			{
				_dialogs.ShowMessage(Title, Loc.Get("Str.NothingToExportPng"), DialogIcon.Information);
				return;
			}

			String? destination = _dialogs.PickFolder(Loc.Get("Str.SelectDestination"), _settings.Data.LastExtractFolder);
			if (destination == null)
				return;

			_settings.Data.LastExtractFolder = destination;
			Boolean flat = ExtractMode == ExtractMode.Flat || (ExtractMode == ExtractMode.Ask && _settings.Data.ExtractFlat);
			Dictionary<DatEntry, String>? flatNames = flat ? DatArchive.GetFlatNames(pictures) : null;

			// Each picture has its own file; two pictures that would get the same name (a.frm and a.pcx) are told apart by a number.
			List<PngExportItem> items = [];
			List<String> failures = [];
			HashSet<String> taken = [with(StringComparer.OrdinalIgnoreCase)];
			foreach (DatEntry entry in pictures)
			{
				try
				{
					String target = Path.ChangeExtension(DatArchive.GetExtractionPath(destination, entry, String.Empty, flatNames?[entry]), ".png");
					String unique = target;
					for (Int32 number = 1; !taken.Add(unique); number++)
					{
						unique = Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)}_{number}.png");
					}

					items.Add(new PngExportItem(entry, unique));
				}
				catch (DatException)
				{
					failures.Add(entry.FullPath);
				}
			}

			Int32 existing = items.Count(item => File.Exists(item.Target));
			if (existing > 0 && !_dialogs.Confirm(Title, Loc.Format("Str.ExportPngOverwrite", existing), DialogIcon.Question))
				return;

			DatArchive archive = document.Archive;
			Int32 written = 0;
			Boolean completed = await RunBusyAsync(
				Loc.Get("Str.ExportingPng"),
				true,
				(progress, token) => Task.Run(
					() =>
					{
						Palette palette = PictureLoader.FindPalette(archive);
						for (Int32 i = 0; i < items.Count; i++)
						{
							token.ThrowIfCancellationRequested();
							PngExportItem item = items[i];
							progress.Report(new DatProgress(item.Entry.FullPath, i + 1, items.Count));
							try
							{
								PixelImage picture = PictureLoader.Load(item.Entry.Name, archive.ReadData(item.Entry), palette, token);
								Directory.CreateDirectory(Path.GetDirectoryName(item.Target)!);
								File.WriteAllBytes(item.Target, PngEncoder.Encode(picture));
								written++;
							}
							catch (Exception exception) when (exception is InvalidDataException or DatException or IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException or NotSupportedException)
							{
								failures.Add(item.Entry.FullPath);
							}
						}
					},
					token));

			if (completed)
			{
				StatusText = Loc.Format("Str.ExportedPng", written, pictures.Count);
				ReportFailures(Loc.Format("Str.ExportPngFailures", failures.Count), failures);
			}
		}
	}
}
