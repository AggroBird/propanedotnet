using System;

namespace PropaneDotNet.Core
{
    internal static class Constants
    {
        private static unsafe uint MakeConstant(ReadOnlySpan<char> characters)
        {
            if (characters.Length != sizeof(uint))
            {
                throw new ArgumentException($"{sizeof(uint)} characters expected");
            }

            byte* bytes = stackalloc byte[sizeof(uint)];
            for (int i = 0; i < characters.Length; i++)
            {
                bytes[i] = (byte)characters[i];
            }
            return *(uint*)bytes;
        }

        internal const ushort Major = 1;
        internal const ushort Minor = 2;
        internal const uint Patch = 0;

        internal static readonly uint assemblyHeaderConstant = MakeConstant(['P', 'A', 'S', 'M']);
        internal static readonly uint intermediateHeaderConstant = MakeConstant(['P', 'I', 'N', 'T']);
        internal static readonly uint footerConstant = MakeConstant(['P', 'E', 'N', 'D']);

        internal const uint IndexMax = 0x3FFFFFu;
        internal const int MaxFunctionParameterCount = 255;
        internal const int MaxTypeFieldCount = 65535;

        internal const ulong FunctionIndexMask = 0x8E5428E78D397118;
    }
}