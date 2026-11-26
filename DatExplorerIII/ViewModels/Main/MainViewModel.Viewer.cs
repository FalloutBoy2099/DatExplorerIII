namespace DatExplorerIII.ViewModels.Main
{
	using System;
	using System.Collections.Generic;
	using System.Linq;
	using System.Threading.Tasks;
	using Core;
	using Models.Archives;
	using Models.Interface;
	using Services.Interface;
	using Services.Media;
	using Services.Platform;
	using ViewModels.Viewer;

	public sealed partial class MainViewModel
	{
		/// <summary>The selected file when it is a file the viewer can show.</summary>
		private DatEntry? SelectedViewableEntry => SelectedItems is [{ Entry: { } entry }] && FileViewers.IsViewable(entry.Name, _settings.Data.UnknownExtensionsAsText) ? entry : null;

		/// <summary>Whether the block of the folders (the tree) is shown.</summary>
		public Boolean IsTreeVisible
		{
			get => _settings.Data.TreeVisible;
			set
			{
				if (_settings.Data.TreeVisible != value)
				{
					_settings.Data.TreeVisible = value;
					OnPropertyChanged();
				}
			}
		}

		/// <summary>Whether the block of the files of the selected folder is shown.</summary>
		public Boolean IsFilesVisible
		{
			get => _settings.Data.FilesVisible;
			set
			{
				if (_settings.Data.FilesVisible != value)
				{
					_settings.Data.FilesVisible = value;
					OnPropertyChanged();
				}
			}
		}

		/// <summary>Whether the preview pane next to the list is shown.</summary>
		public Boolean IsPreviewVisible
		{
			get => _settings.Data.PreviewPaneVisible;
			set
			{
				if (_settings.Data.PreviewPaneVisible != value)
				{
					_settings.Data.PreviewPaneVisible = value;
					OnPropertyChanged();

					if (value)
					{
						UpdatePreview();
					}
					else
					{
						Preview.Clear(Loc.Get("Str.ViewerNoPreview"));
					}
				}
			}
		}

		private IEnumerable<DatArchive> OpenArchives() => Roots.Select(root => root.Document.Archive).ToList();

		/// <summary>Whether a line shows the limit between the folders, the files and the preview.</summary>
		public Boolean IsBlockSeparatorsVisible
		{
			get => _settings.Data.BlockSeparatorsVisible;
			set
			{
				if (_settings.Data.BlockSeparatorsVisible != value)
				{
					_settings.Data.BlockSeparatorsVisible = value;
					OnPropertyChanged();
				}
			}
		}

		/// <summary>Whether a frame is drawn around the window, so that its edge shows against a dark desktop.</summary>
		public Boolean IsWindowFrameVisible
		{
			get => _settings.Data.WindowFrameVisible;
			set
			{
				if (_settings.Data.WindowFrameVisible != value)
				{
					_settings.Data.WindowFrameVisible = value;
					Views.TitleBarTheme.IsWindowFrameVisible = value;
					Views.TitleBarTheme.ApplyToOpenWindows();
					OnPropertyChanged();
				}
			}
		}

		/// <summary>Whether a file opened while the program runs is opened in the running program (saved at once: the next launch reads it).</summary>
		public Boolean IsSingleInstance
		{
			get => _settings.Data.SingleInstance;
			set
			{
				if (_settings.Data.SingleInstance != value)
				{
					_settings.Data.SingleInstance = value;
					_settings.Save();
					OnPropertyChanged();
				}
			}
		}

		/// <summary>Whether a double click on a file the viewer can show opens it there.</summary>
		public Boolean DoubleClickOpensViewer
		{
			get => _settings.Data.DoubleClickOpensViewer;
			set
			{
				_settings.Data.DoubleClickOpensViewer = value;
				OnPropertyChanged();
				NotifyDoubleClick();
			}
		}

		/// <summary>Whether a double click on a file does nothing.</summary>
		public Boolean DoubleClickDisabled => _settings.Data.DoubleClickDisabled;

		public Boolean IsDoubleClickViewer => !DoubleClickDisabled && DoubleClickOpensViewer;

		public Boolean IsDoubleClickProgram => !DoubleClickDisabled && !DoubleClickOpensViewer;

		public Boolean IsDoubleClickNothing => DoubleClickDisabled;

		/// <summary>How many notches of the wheel of the mouse change the magnification of a picture by one step (1 to 3).</summary>
		public Int32 WheelNotches => Math.Clamp(_settings.Data.WheelNotchesPerZoom, 1, 3);

		public Boolean IsWheelNotches1 => WheelNotches == 1;

		public Boolean IsWheelNotches2 => WheelNotches == 2;

		public Boolean IsWheelNotches3 => WheelNotches == 3;

		private void SetWheelNotches(Int32 notches)
		{
			_settings.Data.WheelNotchesPerZoom = Math.Clamp(notches, 1, 3);
			OnPropertyChanged(nameof(WheelNotches));
			OnPropertyChanged(nameof(IsWheelNotches1));
			OnPropertyChanged(nameof(IsWheelNotches2));
			OnPropertyChanged(nameof(IsWheelNotches3));
		}

		/// <summary>Chooses what a double click on a file does: "Viewer", "Program" or "None".</summary>
		private void SetDoubleClick(String mode)
		{
			_settings.Data.DoubleClickDisabled = mode == "None";
			if (mode != "None")
				_settings.Data.DoubleClickOpensViewer = mode == "Viewer";

			OnPropertyChanged(nameof(DoubleClickOpensViewer));
			NotifyDoubleClick();
		}

		private void NotifyDoubleClick()
		{
			OnPropertyChanged(nameof(DoubleClickDisabled));
			OnPropertyChanged(nameof(IsDoubleClickViewer));
			OnPropertyChanged(nameof(IsDoubleClickProgram));
			OnPropertyChanged(nameof(IsDoubleClickNothing));
		}

		/// <summary>Shows the file of the selection in the preview pane.</summary>
		private void UpdatePreview()
		{
			if (!IsPreviewVisible || Busy.IsBusy)
				return;

			if (CurrentDocument is { } document && SelectedItems is [{ Entry: { } entry }])
			{
				_ = Preview.LoadAsync(document.Archive, entry);
			}
			else
			{
				Preview.Clear(Loc.Get("Str.ViewerNoPreview"));
			}
		}

		private async Task ViewSelectedItemAsync(Object? parameter)
		{
			if (SelectedViewableEntry is { } entry)
				await ViewEntryAsync(entry);
		}

		/// <summary>Shows the pictures of the selected folder as small pictures side by side (the window can add the ones of the subfolders).</summary>
		private void ShowContactSheet()
		{
			if (SelectedFolder is not { } folder)
				return;

			DatArchive archive = folder.Document.Archive;
			if (ContactSheetViewModel.FindPictures(archive, folder.Path, true).Count == 0)
			{
				_dialogs.ShowMessage(Title, Loc.Get("Str.ContactSheetEmpty"), DialogIcon.Information);
				return;
			}

			String name = folder.IsRoot ? folder.Name : "\\" + folder.Path;
			ContactSheetViewModel sheet = new(archive, folder.Path, Loc.Format("Str.ContactSheetTitle", name), entry => _ = ViewEntryAsync(archive, entry));
			_dialogs.ShowContactSheet(sheet);
		}

		/// <summary>Shows a file in a window of its own.</summary>
		private Task ViewEntryAsync(DatEntry entry)
		{
			return CurrentDocument is { } document ? ViewEntryAsync(document.Archive, entry) : Task.CompletedTask;
		}

		/// <summary>Shows a file from a given archive in a window of its own.</summary>
		private async Task ViewEntryAsync(DatArchive archive, DatEntry entry)
		{
			if (!Roots.Any(root => ReferenceEquals(root.Document.Archive, archive)))
				return;

			ViewerViewModel viewer = CreateViewer();
			_dialogs.ShowViewer(viewer);
			await viewer.LoadAsync(archive, entry);
		}
	}
}