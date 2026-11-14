namespace DatExplorerIII.Formats.Movies
{
	using System;
	using System.Buffers.Binary;

	/// <summary>
	/// Reads bits from a Bink stream: 32-bit little-endian words consumed from least significant bit to most significant bit.
	/// </summary>
	internal struct BikBitReader
	{
		private readonly Byte[] _data;
		private readonly Int32 _end;
		private Int32 _offset;
		private UInt64 _buffer;
		private Int32 _bitsLeft;

		public BikBitReader(Byte[] data, Int32 offset, Int32 length)
		{
			_data = data;
			_offset = offset;
			_end = Math.Min(data.Length, offset + length);
			_buffer = 0;
			_bitsLeft = 0;
		}

		public Int32 BitsRemaining => (_end - _offset) * 8 + _bitsLeft;

		public UInt32 ReadBit()
		{
			EnsureBits(1);
			UInt32 bit = (UInt32)(_buffer & 1);
			_buffer >>= 1;
			_bitsLeft--;
			return bit;
		}

		public UInt32 ReadBits(Int32 count)
		{
			if (count <= 0)
				return 0;

			EnsureBits(count);
			UInt32 value = (UInt32)(_buffer & ((1UL << count) - 1));
			_buffer >>= count;
			_bitsLeft -= count;
			return value;
		}

		public Int32 ReadSignedBits(Int32 count)
		{
			if (count <= 0)
				return 0;

			UInt32 value = ReadBits(count);
			if (value == 0)
				return 0;

			return ReadBit() != 0 ? -(Int32)value : (Int32)value;
		}

		/// <summary>Reads a 29-bit Bink floating-point number (5-bit exponent, 23-bit mantissa, 1-bit sign).</summary>
		public Single ReadBinkFloat()
		{
			Int32 power = (Int32)ReadBits(5);
			UInt32 mantissa = ReadBits(23);
			Single value = MathF.ScaleB(mantissa, power - 23);
			return ReadBit() != 0 ? -value : value;
		}

		public void Align32()
		{
			Int32 discard = _bitsLeft & 31;
			if (discard > 0)
			{
				_buffer >>= discard;
				_bitsLeft -= discard;
			}
		}

		private void EnsureBits(Int32 needed)
		{
			while (_bitsLeft < needed)
			{
				UInt32 word = 0;
				if (_offset + 4 <= _end)
				{
					word = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_offset, 4));
					_offset += 4;
				}
				else if (_offset < _end)
				{
					Int32 shift = 0;
					while (_offset < _end)
					{
						word |= (UInt32)_data[_offset++] << shift;
						shift += 8;
					}
				}

				_buffer |= (UInt64)word << _bitsLeft;
				_bitsLeft += 32;
			}
		}
	}
}
