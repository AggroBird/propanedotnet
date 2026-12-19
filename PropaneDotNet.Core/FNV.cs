using System;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Core
{
    internal static class FNV32
    {
        private const uint Offset = 2166136261u;
        private const uint Prime = 16777619u;

        public static uint Hash(ReadOnlySpan<byte> data)
        {
            return Append(Offset, data);
        }
        public static unsafe uint Hash<T>(T data) where T : unmanaged
        {
            return Append(Offset, new ReadOnlySpan<byte>(&data, sizeof(T)));
        }
        public static unsafe uint Hash<T>(ReadOnlySpan<T> data) where T : unmanaged
        {
            return Append(Offset, MemoryMarshal.Cast<T, byte>(data));
        }
        public static uint Append(uint hash, ReadOnlySpan<byte> data)
        {
            for (int i = 0; i < data.Length; i++)
            {
                hash ^= data[i];
                hash *= Prime;
            }
            return hash;
        }
        public static unsafe uint Append<T>(uint hash, T data) where T : unmanaged
        {
            return Append(hash, new ReadOnlySpan<byte>(&data, sizeof(T)));
        }
        public static unsafe uint Append<T>(uint hash, ReadOnlySpan<T> data) where T : unmanaged
        {
            return Append(hash, MemoryMarshal.Cast<T, byte>(data));
        }
    }

    internal static class FNV64
    {
        private const ulong Offset = 14695981039346656037ul;
        private const ulong Prime = 1099511628211ul;

        public static ulong Hash(ReadOnlySpan<byte> data)
        {
            return Append(Offset, data);
        }
        public static unsafe ulong Hash<T>(T data) where T : unmanaged
        {
            return Append(Offset, new ReadOnlySpan<byte>(&data, sizeof(T)));
        }
        public static unsafe ulong Hash<T>(ReadOnlySpan<T> data) where T : unmanaged
        {
            return Append(Offset, MemoryMarshal.Cast<T, byte>(data));
        }
        public static ulong Append(ulong hash, ReadOnlySpan<byte> data)
        {
            for (int i = 0; i < data.Length; i++)
            {
                hash ^= data[i];
                hash *= Prime;
            }
            return hash;
        }
        public static unsafe ulong Append<T>(ulong hash, T data) where T : unmanaged
        {
            return Append(hash, new ReadOnlySpan<byte>(&data, sizeof(T)));
        }
        public static unsafe ulong Append<T>(ulong hash, ReadOnlySpan<T> data) where T : unmanaged
        {
            return Append(hash, MemoryMarshal.Cast<T, byte>(data));
        }
    }
}