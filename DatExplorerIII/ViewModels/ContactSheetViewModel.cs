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
		private Boolean _loading;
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

		/// <summary>
		/// The small picture; null until it is made (asking for it starts the work). The pictures are kept by the cache of the thumbnails,
		/// not by the item: one that was dropped from it is made again when it is shown again.
		/// </summary>
		public PixelImage? Thumbnail
		{
			get
			{
				if (_sheet.Cache.TryGet(Entry, out PixelImage? picture))
					return picture;

				if (!_loading && !_failed)
				{
					_loading = true;
					_ = LoadAsync();
				}

				return null;
			}
		}

		private async Task LoadAsync()
		{
			PixelImage? thumbnail = await _sheet.MakeThumbnailAsync(Entry);
			_loading = false;
			if (thumbnail == null)
			{
				// A sheet that was closed gave up the work: the picture did not fail.
				if (!_sheet.IsClosed)
					IsFailed = true;

				return;
			}

			OnPropertyChanged(nameof(Thumbnail));
		}
	}

	/// <summary>
	/// The pictures of a folder as small pictures side by side. Only the pictures that are shown are read, two at a time, so that a
	/// folder of thousands of pictures opens at once; a double click opens one in the viewer.
	/// </summary>
	public sealed class ContactSheetViewModel : ObservableObject, IDisposable
	{
		/// <summary>The largest side of a thumbnail, in pixels: the pictures are made this size and shown smaller when the user asks.</summary>
		public const Int32 ThumbnailSize = 160;

		public const Int32 MinimumDisplaySize = 64;

		private const Int32 DefaultDisplaySize = 112;

		private readonly DatArchive _archive;
		private readonly String _folder;
		private readonly Action<DatEntry> _open;
		private readonly SemaphoreSlim _gate = new(2);
		private readonly CancellationTokenSource _cancellation = new();
		private readonly Lazy<Palette> _palette;
		private readonly Dictionary<DatEntry, ContactSheetItem> _known = [];
		private List<DatEntry>? _direct;
		private List<DatEntry>? _under;
		private volatile Boolean _closed;
		private ContactSheetItem? _selectedItem;
		private IReadOnlyList<ContactSheetItem> _items = Array.Empty<ContactSheetItem>();
		private Boolean _includeSubfolders;
		private String _filter = String.Empty;
		private Int32 _displaySize = DefaultDisplaySize;

		/// <param name="folder">The folder of the archive whose pictures are shown ("" for the whole archive).</param>
		/// <param name="cache">Where the thumbnails are kept (the cache the program shares, unless given).</param>
		public ContactSheetViewModel(DatArchive archive, String folder, String title, Action<DatEntry> open, ThumbnailCache? cache = null)
		{
			Cache = cache ?? ThumbnailCache.Shared;
			_archive = archive;
			_folder = folder;
			_open = open;
			Title = title;
			_palette = new Lazy<Palette>(() => PictureLoader.FindPalette(archive), LazyThreadSafetyMode.ExecutionAndPublication);
			OpenCommand = new RelayCommand(Open, parameter => (parameter as ContactSheetItem ?? SelectedItem) != null);

			// A folder that holds pictures only in its subfolders starts with them shown.
			_includeSubfolders = Pictures(false).Count == 0;
			Refresh();
		}

		/// <summary>The pictures of a folder of an archive (and of its subfolders when asked), by folder then name.</summary>
		public static List<DatEntry> FindPictures(DatArchive archive, String folder, Boolean includeSubfolders)
		{
			IEnumerable<DatEntry> entries = includeSubfolders ? archive.GetEntriesUnder(folder) : archive.GetEntries(folder);
			return entries
				.Where(entry => !entry.IsDamaged && ThumbnailMaker.CanMake(entry.Name))
				.OrderBy(entry => entry.Directory, StringComparer.CurrentCultureIgnoreCase)
				.ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
				.ToList();
		}

		/// <summary>
		/// The pictures of the folder, found once for each way of looking (with the subfolders or not) and kept: the filter only picks
		/// among them, so that typing in it does not look through the archive again. They are the ones of the archive when the sheet opened.
		/// </summary>
		private List<DatEntry> Pictures(Boolean includeSubfolders)
		{
			if (includeSubfolders)
				return _under ??= FindPictures(_archive, _folder, true);

			return _direct ??= FindPictures(_archive, _folder, false);
		}

		public String Title { get; }

		/// <summary>True once the sheet is closed: nothing more is read for it.</summary>
		internal Boolean IsClosed => _closed;

		/// <summary>Where the thumbnails are kept.</summary>
		internal ThumbnailCache Cache { get; }

		/// <summary>How many pictures are shown.</summary>
		public String Caption => Loc.Format("Str.ContactSheetCount", Items.Count);

		/// <summary>The pictures that are shown: the ones that match the filter. It is a new list each time it changes.</summary>
		public IReadOnlyList<ContactSheetItem> Items
		{
			get => _items;
			private set
			{
				if (SetProperty(ref _items, value))
					OnPropertyChanged(nameof(Caption));
			}
		}

		/// <summary>Whether the pictures of the subfolders are shown too.</summary>
		public Boolean IncludeSubfolders
		{
			get => _includeSubfolders;
			set
			{
				if (SetProperty(ref _includeSubfolders, value))
					Refresh();
			}
		}

		/// <summary>Only the pictures whose name has this text in it are shown (the case does not matter).</summary>
		public String Filter
		{
			get => _filter;
			set
			{
				if (SetProperty(ref _filter, value ?? String.Empty))
					Refresh();
			}
		}

		/// <summary>The size the thumbnails are shown at, in pixels (from <see cref="MinimumDisplaySize"/> to <see cref="ThumbnailSize"/>).</summary>
		public Int32 DisplaySize
		{
			get => _displaySize;
			set
			{
				if (SetProperty(ref _displaySize, Math.Clamp(value, MinimumDisplaySize, ThumbnailSize)))
				{
					OnPropertyChanged(nameof(CellWidth));
					OnPropertyChanged(nameof(CellHeight));
					// The panel measures its items again when the list is a new one.
					Items = _items.ToList();
				}
			}
		}

		public Double CellWidth => _displaySize + 16;

		public Double CellHeight => _displaySize + 38;

		public ContactSheetItem? SelectedItem
		{
			get => _selectedItem;
			set => SetProperty(ref _selectedItem, value);
		}

		private void Refresh()
		{
			String filter = _filter.Trim();
			List<ContactSheetItem> items = [];
			foreach (DatEntry entry in Pictures(_includeSubfolders))
			{
				if (filter.Length > 0 && entry.Name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0)
					continue;

				// An item that was shown before keeps its thumbnail.
				if (!_known.TryGetValue(entry, out ContactSheetItem? item))
				{
					item = new ContactSheetItem(this, entry);
					_known[entry] = item;
				}

				items.Add(item);
			}

			Items = items;
			if (_selectedItem != null && !items.Contains(_selectedItem))
				SelectedItem = null;
		}

		/// <summary>Opens the picture (the parameter, or the selected one) in the viewer.</summary>
		public ICommand OpenCommand { get; }

		private void Open(Object? parameter)
		{
			if ((parameter as ContactSheetItem ?? SelectedItem) is { } item)
				_open(item.Entry);
		}

		/// <summary>Makes the thumbnail of a file; null when it cannot be made.</summary>
		internal async Task<PixelImage?> MakeThumbnailAsync(DatEntry entry)
		{
			if (_closed)
				return null;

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

							PixelImage picture = ThumbnailMaker.Make(entry.Name, _archive.ReadData(entry), _palette.Value, ThumbnailSize, token);
							Cache.Add(entry, picture);
							return picture;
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
			catch (Exception exception) when (exception is InvalidDataException or DatException or IOException or ArgumentException or IndexOutOfRangeException or NotSupportedException or ObjectDisposedException)
			{
				return null;
			}
		}

		/// <summary>
		/// Stops the reading of the pictures. The semaphore and the source of the cancellation are not disposed: a picture that is being
		/// made still releases the one and reads the other when it ends, and neither holds anything that needs to be freed.
		/// </summary>
		public void Dispose()
		{
			_closed = true;
			_cancellation.Cancel();
		}
	}
}
