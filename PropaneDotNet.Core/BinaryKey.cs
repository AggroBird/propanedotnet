using System;

namespace PropaneDotNet.Core
{
    internal readonly struct BinaryKey : IEquatable<BinaryKey>, IComparable<BinaryKey>
    {
        public BinaryKey(ReadOnlySpan<byte> bytes)
        {
            this.bytes = bytes.ToArray();
            hashcode = (int)FNV32.Hash(bytes);
        }

        private readonly byte[] bytes;
        private readonly int hashcode;

        public readonly bool Equals(BinaryKey other)
        {
            if (hashcode.Equals(other.hashcode))
            {
                if (bytes == null || other.bytes == null)
                {
                    return ReferenceEquals(bytes, other.bytes);
                }
                return bytes.AsSpan().SequenceEqual(other.bytes);
            }
            return false;
        }
        public readonly override bool Equals(object? obj)
        {
            return obj is BinaryKey other && Equals(other);
        }
        public readonly override int GetHashCode()
        {
            return hashcode;
        }

        public int CompareTo(BinaryKey other)
        {
            int hashCompare = hashcode.CompareTo(other.hashcode);
            if (hashCompare == 0)
            {
                return bytes.AsSpan().SequenceCompareTo(other.bytes);
            }
            return hashCompare;
        }
    }
}