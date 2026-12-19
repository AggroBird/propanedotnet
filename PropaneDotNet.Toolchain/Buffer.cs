using System;

namespace PropaneDotNet.Toolchain
{
    internal sealed class Buffer<T> where T : unmanaged
    {
        public Buffer(int length = 32)
        {
            if (length < 0)
            {
                throw new ArgumentException("Length cannot be negative");
            }
            data = new T[length < 32 ? 32 : length];
            this.length = length;
        }

        public Span<T> AsSpan(int start = 0) => data.AsSpan(start, length - start);
        public Span<T> AsSpan(int start, int length)
        {
            if (start < 0 || length < 0 || start + length > this.length)
            {
                throw new ArgumentOutOfRangeException();
            }
            return data.AsSpan(start, length);
        }

        public T this[int index]
        {
            set
            {
                if ((uint)index >= (uint)length)
                {
                    throw new IndexOutOfRangeException();
                }
                data[index] = value;
            }
            get
            {
                if ((uint)index >= (uint)length)
                {
                    throw new IndexOutOfRangeException();
                }
                return data[index];
            }
        }

        private T[] data;
        private int length;
        public int Length
        {
            get => length;
            set
            {

                int capacity = data.Length;
                if (value > capacity)
                {
                    do
                    {
                        capacity <<= 1;
                    }
                    while (value > capacity);
                    data = new T[capacity];
                }
                length = value;
            }
        }
    }
}