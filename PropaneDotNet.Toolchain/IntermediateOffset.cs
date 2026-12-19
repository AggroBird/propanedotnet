using PropaneDotNet.Core;
using System;

namespace PropaneDotNet.Toolchain
{
    internal sealed class IntermediateOffset
    {
        public IntermediateOffset(OffsetIndex offsetIndex, TypeIndex parentType, TypeIndex fieldType, ReadOnlySpan<ushort> address, BinaryKey key)
        {
            this.index = offsetIndex;
            this.parentType = parentType;
            this.fieldType = fieldType;
            this.address = address.ToArray();
            this.key = key;
        }
        public IntermediateOffset(IntermediateOffset other)
        {
            index = other.index;
            parentType = other.parentType;
            fieldType = other.fieldType;
            address = other.address.CloneArray();
            key = other.key;
            offset = other.offset;
        }

        public readonly OffsetIndex index;
        public readonly TypeIndex parentType;
        public readonly TypeIndex fieldType;
        public readonly ushort[] address;
        public readonly BinaryKey key;
        // Temporary data for linker
        public nuint offset;
    }
}