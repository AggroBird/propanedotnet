using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Core
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public readonly struct Version : IEquatable<Version>, IComparable<Version>
    {
        internal Version(ushort major, ushort minor, uint patch, Architecture architecture, Endianness endianness)
        {
            value = Pack(major, minor, patch, architecture, endianness);
        }

        internal static ulong Pack(ushort major, ushort minor, uint patch, Architecture architecture, Endianness endianness)
        {
            if (patch > 0xFFFFFF)
            {
                throw new OverflowException($"Patch number exceeds supported maximum: {0xFFFFFF}");
            }
            ulong value = 0;
            unsafe
            {
                byte* bytes = (byte*)&value;
                bytes[0] = (byte)((major >> 8) & 0xFF);
                bytes[1] = (byte)(major & 0xFF);
                bytes[2] = (byte)((minor >> 8) & 0xFF);
                bytes[3] = (byte)(minor & 0xFF);
                bytes[4] = (byte)((patch >> 16) & 0xFF);
                bytes[5] = (byte)((patch >> 8) & 0xFF);
                bytes[6] = (byte)(patch & 0xFF);
                bytes[7] = (byte)(((int)architecture << 4) | (int)endianness);
            }
            return value;
        }
        internal static void Unpack(ulong value, out ushort major, out ushort minor, out uint patch, out Architecture architecture, out Endianness endianness)
        {
            unsafe
            {
                byte* bytes = (byte*)&value;
                major = (ushort)(bytes[1] | (bytes[0] << 8));
                minor = (ushort)(bytes[3] | (bytes[2] << 8));
                patch = (uint)(bytes[6] | (bytes[5] << 8) | (bytes[4] << 16));
                architecture = (Architecture)(bytes[7] >> 4);
                endianness = (Endianness)(bytes[7] & 0xF);
            }
        }

        private readonly ulong value;

        public int CompareTo(Version other)
        {
            Unpack(value, out ushort lhsMajor, out ushort lhsMinor, out uint lhsPatch, out _, out _);
            Unpack(other.value, out ushort rhsMajor, out ushort rhsMinor, out uint rhsPatch, out _, out _);
            int major = lhsMajor.CompareTo(rhsMajor);
            if (major == 0)
            {
                int minor = lhsMinor.CompareTo(rhsMinor);
                if (minor == 0)
                {
                    return lhsPatch.CompareTo(rhsPatch);
                }
                return minor;
            }
            return major;
        }
        public bool Equals(Version other)
        {
            return value.Equals(other.value);
        }

        public override bool Equals([NotNullWhen(true)] object? obj)
        {
            return obj is Version other && Equals(other);
        }
        public override int GetHashCode()
        {
            return value.GetHashCode();
        }

        public static bool operator ==(Version left, Version right)
        {
            return left.Equals(right);
        }
        public static bool operator !=(Version left, Version right)
        {
            return !left.Equals(right);
        }

        public override string ToString()
        {
            Unpack(value, out var major, out var minor, out var patch, out var architecture, out var endianness);
            return $"{major}.{minor}.{patch} ({architecture} {endianness})";
        }
    }
}