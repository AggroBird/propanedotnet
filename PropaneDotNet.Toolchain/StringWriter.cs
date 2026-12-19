using System;

namespace PropaneDotNet.Toolchain
{
    internal sealed class StringWriter
    {
        public StringWriter(int capacity = 32)
        {
            data = new char[capacity];
            length = 0;
        }
        public StringWriter(StringWriter other)
        {
            data = other.data.CloneArray();
            length = other.data.Length;
        }

        private char[] data;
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

        public void Write(ReadOnlySpan<char> value)
        {
            if (value.Length > 0)
            {
                unsafe
                {
                    int size = value.Length;
                    EnsureCapacity(length + size);
                    value.CopyTo(data.AsSpan(length, size));
                    length += size;
                }
            }
        }
        public void Write(Span<char> value)
        {
            Write((ReadOnlySpan<char>)value);
        }
        public void Write(char[] values)
        {
            Write((ReadOnlySpan<char>)values);
        }

        public void Clear()
        {
            length = 0;
        }

        public Span<char> AsSpan(int start = 0) => data.AsSpan(start, length - start);
        public Span<char> AsSpan(int start, int length)
        {
            if (start < 0 || length < 0 || start + length > this.length)
            {
                throw new ArgumentOutOfRangeException();
            }
            return data.AsSpan(start, length);
        }


        public char[] ToArray()
        {
            char[] copy = new char[length];
            data.AsSpan(0, length).CopyTo(copy);
            return copy;
        }

        private void EnsureCapacity(int required)
        {
            int capacity = data.Length;
            if (required > capacity)
            {
                do
                {
                    capacity <<= 1;
                }
                while (required > capacity);
                var newData = new char[capacity];
                data.AsSpan(0, length).CopyTo(newData);
                data = newData;
            }
        }
    }
}