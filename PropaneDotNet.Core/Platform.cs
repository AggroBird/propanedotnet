using System;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Core
{
    public enum Architecture : byte
    {
        Unknown = 0,
        x32,
        x64,
    }

    public enum Endianness : byte
    {
        Unknown = 0,
        LittleEndian,
        BigEndian,
    }

    public static class Platform
    {
        [StructLayout(LayoutKind.Explicit, Pack = 4)]
        private struct Bytes
        {
            [FieldOffset(0)]
            public uint value;
            [FieldOffset(0)]
            public byte b0;
            [FieldOffset(1)]
            public byte b1;
            [FieldOffset(2)]
            public byte b2;
            [FieldOffset(3)]
            public byte b3;
        }

        public static Architecture GetArchitecture()
        {
            return IntPtr.Size switch
            {
                4 => Architecture.x32,
                8 => Architecture.x64,
                _ => Architecture.Unknown,
            };
        }
        public static Endianness GetEndianness()
        {
            Bytes bytes = new();
            bytes.b0 = 0x01;
            bytes.b1 = 0x02;
            bytes.b2 = 0x03;
            bytes.b3 = 0x04;
            return bytes.value switch
            {
                0x04030201u => Endianness.LittleEndian,
                0x01020304u => Endianness.BigEndian,
                _ => Endianness.Unknown,
            };
        }
        public static Version GetVersion()
        {
            return new(Constants.Major, Constants.Minor, Constants.Patch, GetArchitecture(), GetEndianness());
        }
    }
}