namespace DatExplorerIII.ViewModels
{
	using System;
	using System.Collections.Generic;
	using System.IO;
	using System.Linq;
	using System.Threading;
	using System.Threading.Tasks;
	using System.Windows.Input;
	using Core;
	using Formats.Graphics;
	using Infrastructure;
	using Models.Archives;
	using Models.Graphics;
	using Services.Interface;
	using Services.Media;
	using Services.Platform;

	/// <summary>A picture of a contact sheet. Its thumbnail is made when it is first asked for, that is when the item is shown.</summary>
	public sealed class ContactSheetItem : ObservableObject
	{
		private readonly ContactSheetViewModel _sheet;
		private PixelImage? _thumbnail;
		private Boolean _started;
		private Boolean _failed;

		public ContactSheetItem(ContactSheetViewModel sheet, DatEntry entry)
		{
			_sheet = sheet;
			Entry = entry;
		}

		public DatEntry Entry { get; }

		public String Name => Entry.Name;

		public String ToolTip => Entry.FullPath + Environment.NewLine + SizeFormatter.Format(Entry.UnpackedSize);

		/// <summary>True when the file could not be read as a picture.</summary>
		public Boolean IsFailed
		{
			get => _failed;
			private set => SetProperty(ref _failed, value);
		}

		/// <summary>The small picture; null until it is made (asking for it starts the work).</summary>
		public PixelImage? Thumbnail
		{
			get
			{
				if (!_started)
				{
					_started = true;
					_ = LoadAsync();
				}

				return _thumbnail;
			}
		}

		private async Task LoadAsync()
		{
			PixelImage? thumbnail = await _sheet.MakeThumbnailAsync(Entry);
			if (thumbnail == null)
			{
				IsFailed = true;
				return;
			}

			_thumbnail = thumbnail;
			OnPropertyChanged(nameof(Thumbnail));
		}
	}

	/// <summary>
	/// The pictures of a folder as small pictures side by side. Only the pictures that are shown are read, two at a time, so that a
	/// folder of thousands of pictures opens at once; a double click opens one in the viewer.
	/// </summary>
	public sealed class ContactSheetViewModel : ObservableObject, IDisposable
	{
		/// <summary>The largest side of a thumbnail, in pixels.</summary>
		public const Int32 ThumbnailSize = 112;

		private readonly DatArchive _archive;
		private readonly Action<DatEntry> _open;
		private readonly SemaphoreSlim _gate = new(2);
		private readonly CancellationTokenSource _cancellation = new();
		private readonly Lazy<Palette> _palette;
		private ContactSheetItem? _selectedItem;

		public ContactSheetViewModel(DatArchive archive, IReadOnlyList<DatEntry> pictures, String title, Action<DatEntry> open)
		{
			_archive = archive;
			_open = open;
			Title = title;
			Items = pictures.Select(entry => new ContactSheetItem(this, entry)).ToList();
			Caption = Loc.Format("Str.ContactSheetCount", pictures.Count);
			_palette = new Lazy<Palette>(FindPalette, LazyThreadSafetyMode.ExecutionAndPublication);
			OpenCommand = new RelayCommand(Open, parameter => (parameter as ContactSheetItem ?? SelectedItem) != null);
		}

		public String Title { get; }

		public String Caption { get; }

		public IReadOnlyList<ContactSheetItem> Items { get; }

		public ContactSheetItem? SelectedItem
		{
			get => _selectedItem;
			set => SetProperty(ref _selectedItem, value);
		}

		/// <summary>Opens the picture (the parameter, or the selected one) in the viewer.</summary>
		public ICommand OpenCommand { get; }

		private void Open(Object? parameter)
		{
			if ((parameter as ContactSheetItem ?? SelectedItem) is { } item)
				_open(item.Entry);
		}

		/// <summary>The palette of the sprites of Fallout: color.pal of the archive, else the one the program holds.</summary>
		private Palette FindPalette()
		{
			DatEntry? file = _archive.Entries.FirstOrDefault(entry => !entry.IsDamaged && entry.Name.Equals("color.pal", StringComparison.OrdinalIgnoreCase));
			if (file != null)
			{
				try
				{
					return PaletteReader.Read(_archive.ReadData(file));
				}
				catch (Exception exception) when (exception is InvalidDataException or DatException or IOException)
				{
					// The palette of the game is used.
				}
			}

			return DefaultPalette.Palette;
		}

		/// <summary>Makes the thumbnail of a file; null when it cannot be made.</summary>
		internal async Task<PixelImage?> MakeThumbnailAsync(DatEntry entry)
		{
			CancellationToken token = _cancellation.Token;
			try
			{
				await _gate.WaitAsync(token);
				try
				{
					return await Task.Run(
						() =>
						{
							if (entry.IsDamaged || entry.UnpackedSize > PreviewLimits.For(entry.Name))
								return null;

							return ThumbnailMaker.Make(entry.Name, _archive.ReadData(entry), _palette.Value, ThumbnailSize);
						},
						token);
				}
				finally
				{
					_gate.Release();
				}
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (Exception exception) when (exception is InvalidDataException or DatException or IOException or ArgumentException or IndexOutOfRangeException or NotSupportedException)
			{
				return null;
			}
		}

		public void Dispose()
		{
			_cancellation.Cancel();
			_cancellation.Dispose();
			_gate.Dispose();
		}
	}
}
