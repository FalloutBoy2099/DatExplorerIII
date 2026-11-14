namespace DatExplorerIII.Services.Media
{
	using System;
	using System.Collections.Generic;
	using Models.Archives;
	using Models.Graphics;

	/// <summary>
	/// The thumbnails that were made lately, so that a contact sheet that is opened again, or scrolled back, does not read and decode the
	/// pictures again. The oldest ones are dropped when the pictures take more memory than the limit. A thumbnail belongs to a file as it
	/// is in its archive (the object of the file), so a file that is replaced does not show the old picture. Any thread can use it.
	/// </summary>
	public sealed class ThumbnailCache
	{
		/// <summary>The default limit of the memory of the pictures: 64 megabytes, about 650 thumbnails of 160 pixels.</summary>
		public const Int64 DefaultLimitBytes = 64L * 1024 * 1024;

		private readonly Object _lock = new();
		private readonly Int64 _limit;
		private readonly Dictionary<DatEntry, LinkedListNode<(DatEntry Entry, PixelImage Picture)>> _nodes = [with(ReferenceEqualityComparer.Instance)];
		private readonly LinkedList<(DatEntry Entry, PixelImage Picture)> _order = new();
		private Int64 _bytes;

		public ThumbnailCache(Int64 limitBytes = DefaultLimitBytes)
		{
			_limit = limitBytes;
		}

		/// <summary>The cache the program shares between its contact sheets.</summary>
		public static ThumbnailCache Shared { get; } = new();

		/// <summary>How many thumbnails are kept.</summary>
		public Int32 Count
		{
			get
			{
				lock (_lock)
				{
					return _nodes.Count;
				}
			}
		}

		/// <summary>How much memory the pictures take.</summary>
		public Int64 Bytes
		{
			get
			{
				lock (_lock)
				{
					return _bytes;
				}
			}
		}

		/// <summary>The thumbnail of a file when it is kept; it becomes the most recent one.</summary>
		public Boolean TryGet(DatEntry entry, out PixelImage? picture)
		{
			lock (_lock)
			{
				if (_nodes.TryGetValue(entry, out LinkedListNode<(DatEntry Entry, PixelImage Picture)>? node))
				{
					_order.Remove(node);
					_order.AddFirst(node);
					picture = node.Value.Picture;
					return true;
				}
			}

			picture = null;
			return false;
		}

		/// <summary>Keeps the thumbnail of a file, and drops the oldest ones while the memory is over the limit (the newest one is always kept).</summary>
		public void Add(DatEntry entry, PixelImage picture)
		{
			lock (_lock)
			{
				if (_nodes.Remove(entry, out LinkedListNode<(DatEntry Entry, PixelImage Picture)>? existing))
				{
					_order.Remove(existing);
					_bytes -= existing.Value.Picture.Pixels.Length;
				}

				_nodes[entry] = _order.AddFirst((entry, picture));
				_bytes += picture.Pixels.Length;
				while (_bytes > _limit && _order.Count > 1)
				{
					LinkedListNode<(DatEntry Entry, PixelImage Picture)> oldest = _order.Last!;
					_order.RemoveLast();
					_nodes.Remove(oldest.Value.Entry);
					_bytes -= oldest.Value.Picture.Pixels.Length;
				}
			}
		}

		public void Clear()
		{
			lock (_lock)
			{
				_nodes.Clear();
				_order.Clear();
				_bytes = 0;
			}
		}
	}
}
