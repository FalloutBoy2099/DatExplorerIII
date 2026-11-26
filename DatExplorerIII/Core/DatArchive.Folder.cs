namespace DatExplorerIII.Core
{
	using System;
	using System.Collections.Generic;
	using System.IO;
	using System.Linq;
	using Models.Archives;

	public sealed partial class DatArchive
	{
		/// <summary>The folder this archive was made from, until it is saved as a DAT file; null for an archive that is a file.</summary>
		private String? _sourceFolder;

		/// <summary>True while nothing was changed in an archive made from a folder (opening it is not a change to save).</summary>
		private Boolean _folderPristine;

		/// <summary>True when opened in read-only directory browsing mode (with .dat / .bos files mounted as folders).</summary>
		private Boolean _isReadOnlyFolder;

		private readonly List<DatArchive> _nestedArchives = [];

		private readonly List<String> _skippedFiles = [];

		/// <summary>
		/// True for an archive made from a folder: its files are read from the folder, and it can only be saved under another name
		/// (see <see cref="SaveAs"/>).
		/// </summary>
		public Boolean IsFolderBacked => _sourceFolder != null;

		/// <summary>The files and folders of the folder that cannot be stored in a DAT archive (a name that cannot be stored, a file larger than 2 GB, a folder that cannot be read).</summary>
		public IReadOnlyList<String> SkippedFiles => _skippedFiles;

		/// <summary>
		/// Opens a folder like a DAT archive: the files of the folder and of its sub folders are the files of the archive, and
		/// they are read from the disk. Nothing is copied until the archive is saved with <see cref="SaveAs"/>.
		/// </summary>
		/// <param name="folderPath">The folder (for instance one named master.dat that holds the files of a DAT).</param>
		/// <param name="format">The format the archive has when it is saved (it can be changed by <see cref="SaveAs"/>).</param>
		/// <param name="showHidden">False to leave out the folders that Windows hides, and those whose name starts with a dot.</param>
		/// <param name="expandArchives">True to mount valid .dat and .bos files inside the folder as read-only virtual folders.</param>
		/// <exception cref="DatException">The folder does not exist.</exception>
		public static DatArchive OpenFolder(String folderPath, DatFormat format = DatFormat.Fallout2, Boolean showHidden = true, Boolean expandArchives = false)
		{
			if (String.IsNullOrWhiteSpace(folderPath))
				throw new DatException(DatErrorKind.InvalidFileName, "The folder name is empty.");

			String full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
			if (!Directory.Exists(full))
				throw new DatException(DatErrorKind.FileNotFound, $"The folder '{full}' does not exist.", full);

			DatArchive archive = new(full, format) { _sourceFolder = full, _isReadOnlyFolder = expandArchives };
			archive.AddFolderContent(full, String.Empty, showHidden, expandArchives);
			archive._folderPristine = true;
			return archive;
		}

		private void AddFolderContent(String disk, String directory, Boolean showHidden, Boolean expandArchives)
		{
			// The listing gives the size and the attributes of each file and folder: the disk is not asked again for each of them.
			List<FileInfo> files;
			List<DirectoryInfo> folders;
			try
			{
				DirectoryInfo folderInfo = new(disk);
				files = folderInfo.EnumerateFiles().ToList();
				folders = folderInfo.EnumerateDirectories().ToList();
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				_skippedFiles.Add(directory.Length == 0 ? Path.GetFileName(disk) : directory);
				return;
			}

			foreach (FileInfo file in files.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase))
			{
				try
				{
					if (expandArchives && TryMountNestedArchive(file, directory))
						continue;

					AddFile(file, directory, file.Name);
				}
				catch (DatException)
				{
					_skippedFiles.Add(directory + file.Name);
				}
			}

			foreach (DirectoryInfo folderInfo in folders.OrderBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase))
			{
				String folder = folderInfo.FullName;
				String name = folderInfo.Name;

				// A hidden folder is left out, not skipped: the user chose not to see it.
				if (!showHidden && (name.StartsWith('.') || (folderInfo.Attributes & FileAttributes.Hidden) != 0))
					continue;

				// A link to a folder could lead back to where it is: it is not followed.
				if ((folderInfo.Attributes & FileAttributes.ReparsePoint) != 0)
				{
					_skippedFiles.Add(directory + name + '\\');
					continue;
				}

				try
				{
					ValidateName(name);
					AddFolder(directory + name);
				}
				catch (DatException)
				{
					_skippedFiles.Add(directory + name + '\\');
					continue;
				}

				AddFolderContent(folder, directory + name + '\\', showHidden, expandArchives);
			}
		}

		private Boolean TryMountNestedArchive(FileInfo file, String directory)
		{
			String extension = file.Extension;
			if (!extension.Equals(".dat", StringComparison.OrdinalIgnoreCase) &&
			    !extension.Equals(".bos", StringComparison.OrdinalIgnoreCase))
				return false;

			ValidateName(file.Name);
			DatArchive nested;
			try
			{
				nested = Open(file.FullName, DatOpenMode.Recover);
			}
			catch (DatException)
			{
				return false;
			}

			try
			{
				String mountDir = directory + file.Name;
				RegisterFolder(NormalizeDirectory(mountDir));

				foreach (String folder in nested.Folders)
					RegisterFolder(NormalizeDirectory(mountDir + '\\' + folder.TrimEnd('\\')));

				foreach (DatEntry inner in nested.Entries)
				{
					String targetDir = inner.Directory.Length == 0
						? mountDir + '\\'
						: mountDir + '\\' + inner.Directory;

					DatEntry mounted = new(targetDir, inner.Name)
					{
						UnpackedSize = inner.UnpackedSize,
						PackedSize = inner.PackedSize,
						IsCompressed = inner.IsCompressed,
						IsDamaged = inner.IsDamaged,
						Problem = inner.Problem,
						NestedSource = (nested, inner)
					};
					Register(mounted, fromDisk: true);
				}

				_nestedArchives.Add(nested);
			}
			catch
			{
				nested.Dispose();
				throw;
			}

			return true;
		}

		/// <summary>Remembers that the archive was changed: an archive made from a folder then has something to save.</summary>
		private void Touch()
		{
			_folderPristine = false;
		}
	}
}