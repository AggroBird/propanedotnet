using System;
using System.Runtime.CompilerServices;

namespace PropaneDotNet.Core
{
    public static class PackedInteger
    {
        internal const uint UnsignedMask = 0x3Fu;
        internal const int SignedMask = 0x1F;
        internal const int SignBit = 0x20;


        internal const uint UnsignedByteMax = 63;
        public const uint UnsignedMax = 4194303;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static unsafe uint ReadUnsigned(ref byte* data)
        {
            uint index = *data++;
            switch ((index >> 6) & 3)
            {
                case 0:
                    break;
                case 1:
                    index = ((index & UnsignedMask) << 8) | *data++;
                    break;
                case 2:
                    index = ((index & UnsignedMask) << 16) | ((uint)*data++ << 8) | *data++;
                    break;
                default:
                    throw new ArgumentException("Malformed packed integer format");
            }
            return index;
        }


        internal const int SignedByteMin = -32;
        internal const int SignedByteMax = 31;
        public const int SignedMin = -2097152;
        public const int SignedMax = 2097151;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static unsafe int ReadSigned(ref byte* data)
        {
            int index = *data++;
            int signBit = (index & SignBit) >> 5;
            switch ((index >> 6) & 3)
            {
                case 0:
                    index = (signBit << 31) | (index & SignedMask) | (0x7FFFFFE0 * signBit);
                    break;
                case 1:
                    index = (signBit << 31) | ((index & SignedMask) << 8) | (0x7FFFE000 * signBit) | *data++;
                    break;
                case 2:
                    index = (signBit << 31) | ((index & SignedMask) << 16) | (0x7FE00000 * signBit) | (*data++ << 8) | *data++;
                    break;
                default:
                    throw new ArgumentException("Malformed packed integer format");
            }
            return index;
        }
    }
}