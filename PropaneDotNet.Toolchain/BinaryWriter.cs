using PropaneDotNet.Core;
using System;
using System.Buffers;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Toolchain
{
    internal static class BinaryKeyUtility
    {
        public static void AddPacked(this BinaryWriter writer, uint value)
        {
            ulong maxValue = value;
            if (maxValue <= byte.MaxValue >> 2)
            {
                writer.Write((byte)(maxValue << 2));
            }
            else if (maxValue <= ushort.MaxValue >> 2)
            {
                writer.Write((ushort)(maxValue << 2) | 1);
            }
            else if (maxValue <= uint.MaxValue >> 2)
            {
                writer.Write((uint)(maxValue << 2) | 2);
            }
            else
            {
                writer.Write((maxValue << 2) | 3);
            }
        }
        public static void AddPacked(this BinaryWriter writer, IndexType value) => AddPacked(writer, (uint)value);
        public static BinaryKey ToBinaryKey(this BinaryWriter writer) => new(writer.ToArray());


        public static BinaryKey MakeFromSignature(TypeIndex returnType, ReadOnlySpan<TypeIndex> parameterTypes, BinaryWriter? binaryWriter = null)
        {
            binaryWriter ??= new();
            binaryWriter.Clear();
            binaryWriter.AddPacked(returnType);
            foreach (var parameterType in parameterTypes)
            {
                binaryWriter.AddPacked(parameterType);
            }
            return binaryWriter.ToBinaryKey();
        }
        public static BinaryKey MakeFromOffset(TypeIndex parentType, ReadOnlySpan<ushort> address, BinaryWriter? binaryWriter = null)
        {
            binaryWriter ??= new();
            binaryWriter.Clear();
            binaryWriter.AddPacked(parentType);
            foreach (var index in address)
            {
                binaryWriter.AddPacked(index);
            }
            return binaryWriter.ToBinaryKey();
        }
    }

    internal sealed class BinaryWriter
    {
        public BinaryWriter(int capacity = 32)
        {
            bytes = new byte[capacity];
            length = 0;
        }

        private byte[] bytes;
        private int length;
        public int Length
        {
            get => length;
            set
            {
                if (value < 0)
                {
                    throw new ArgumentException("Length cannot be negative");
                }
                if (value > length)
                {
                    EnsureCapacity(value);
                }
                length = value;
            }
        }

        public void Write<T>(T value) where T : unmanaged
        {
            unsafe
            {
                int size = sizeof(T);
                EnsureCapacity(length + size);
                fixed (byte* ptr = bytes)
                {
                    *(T*)(ptr + length) = value;
                }
                length += size;
            }
        }
        public void Write<T>(ReadOnlySpan<T> value) where T : unmanaged
        {
            if (value.Length > 0)
            {
                unsafe
                {
                    int size = sizeof(T) * value.Length;
                    EnsureCapacity(length + size);
                    var casted = MemoryMarshal.Cast<T, byte>(value);
                    casted.CopyTo(bytes.AsSpan(length, size));
                    length += size;
                }
            }
        }
        public void Write<T>(Span<T> value) where T : unmanaged
        {
            Write((ReadOnlySpan<T>)value);
        }
        public void Write<T>(T[] values) where T : unmanaged
        {
            Write((ReadOnlySpan<T>)values);
        }
        public void Write(ConstantType type, Literal literal)
        {
            switch (type)
            {
                case ConstantType.Int8: Write(literal.i8); break;
                case ConstantType.UInt8: Write(literal.u8); break;
                case ConstantType.Int16: Write(literal.i16); break;
                case ConstantType.UInt16: Write(literal.u16); break;
                case ConstantType.Int32: Write(literal.i32); break;
                case ConstantType.UInt32: Write(literal.u32); break;
                case ConstantType.Int64: Write(literal.i64); break;
                case ConstantType.UInt64: Write(literal.u64); break;
                case ConstantType.Float: Write(literal.f32); break;
                case ConstantType.Double: Write(literal.f64); break;
                case ConstantType.Pointer: Write(literal.vptr); break;
                default: throw new ArgumentException("Invalid literal type");
            }
        }

        public void Clear(bool zero = false)
        {
            length = 0;

            if (zero)
            {
                bytes.AsSpan().Clear();
            }
        }

        public Memory<byte> AsMemory(int start = 0) => bytes.AsMemory(start, length - start);
        public Span<byte> AsSpan(int start = 0) => bytes.AsSpan(start, length - start);
        public Span<byte> AsSpan(int start, int length)
        {
            if (start < 0 || length < 0 || start + length > this.length)
            {
                throw new ArgumentOutOfRangeException();
            }
            return bytes.AsSpan(start, length);
        }
        public byte[] ToArray()
        {
            byte[] copy = new byte[length];
            bytes.AsSpan(0, length).CopyTo(copy);
            return copy;
        }

        private void EnsureCapacity(int required)
        {
            int capacity = bytes.Length;
            if (required > capacity)
            {
                do
                {
                    capacity <<= 1;
                }
                while (required > capacity);
                var newBytes = new byte[capacity];
                bytes.AsSpan(0, length).CopyTo(newBytes);
                bytes = newBytes;
            }
        }

        public void WritePackedUnsigned(uint integer)
        {
            if (integer < 64)
            {
                Write((byte)integer);
            }
            else if (integer < 16384)
            {
                Write(
                [
                    (byte)(((integer >> 8) & 0xFF) | (0b01 << 6)),
                    (byte)(integer & 0xFF),
                ]);
            }
            else if (integer < 4194304)
            {
                Write(
                [
                    (byte)(((integer >> 16) & 0xFF) | (0b10 << 6)),
                    (byte)((integer & 0xFF00) >> 8),
                    (byte)(integer & 0xFF),
                ]);
            }
            else
            {
                throw new OverflowException(nameof(integer));
            }
        }
        public void WritePackedSigned(int integer)
        {
            if (integer < 0)
            {
                if (integer >= -32)
                {
                    Write((byte)((integer & PackedInteger.SignedMask) | PackedInteger.SignBit));
                }
                else if (integer >= -8192)
                {
                    Write(
                    [
                        (byte)(((integer >> 8) & PackedInteger.SignedMask) | PackedInteger.SignBit | (0b01 << 6)),
                        (byte)(integer & 0xFF),
                    ]);
                }
                else if (integer >= -2097152)
                {
                    Write(
                    [
                        (byte)(((integer >> 16) & PackedInteger.SignedMask) | PackedInteger.SignBit | (0b10 << 6)),
                        (byte)((integer & 0xFF00) >> 8),
                        (byte)(integer & 0xFF),
                    ]);
                }
                else
                {
                    throw new OverflowException(nameof(integer));
                }
            }
            else
            {
                if (integer < 32)
                {
                    Write((byte)integer);
                }
                else if (integer < 8192)
                {
                    Write(
                    [
                        (byte)(((integer >> 8) & 0xFF) | (0b01 << 6)),
                        (byte)(integer & 0xFF),
                    ]);
                }
                else if (integer < 2097152)
                {
                    Write(
                    [
                        (byte)(((integer >> 16) & 0xFF) | (0b10 << 6)),
                        (byte)((integer >> 8) & 0xFF),
                        (byte)(integer & 0xFF),
                    ]);
                }
                else
                {
                    throw new OverflowException(nameof(integer));
                }
            }
        }
    }

    internal sealed class BinaryBufferWriter : IBufferWriter<byte>
    {
        private readonly BinaryWriter writer = new();
        private int offset = 0;

        public int Offset => offset;
        public int Length => writer.Length;

        public void Clear()
        {
            offset = 0;
            writer.Length = 0;
        }

        void IBufferWriter<byte>.Advance(int count)
        {
            offset += count;
        }
        Memory<byte> IBufferWriter<byte>.GetMemory(int sizeHint)
        {
            if (sizeHint > 0)
            {
                writer.Length = offset + sizeHint;
            }
            return writer.AsMemory(offset);
        }
        Span<byte> IBufferWriter<byte>.GetSpan(int sizeHint)
        {
            if (sizeHint > 0)
            {
                writer.Length = offset + sizeHint;
            }
            return writer.AsSpan(offset);
        }

        public ReadOnlySpan<byte> GetBytes() => writer.AsSpan();
    }
}