using PropaneDotNet.Core;

namespace PropaneDotNet.Toolchain
{
    internal sealed class IntermediateField
    {
        public IntermediateField(IdentifierIndex identifier, FieldIndex index, TypeIndex fieldType, TypeIndex declaringType)
        {
            this.identifier = identifier;
            this.index = index;
            this.fieldType = fieldType;
            this.declaringType = declaringType;
        }
        public IntermediateField(IntermediateField other)
        {
            identifier = other.identifier;
            index = other.index;
            flags = other.flags;
            fieldType = other.fieldType;
            declaringType = other.declaringType;
            offset = other.offset;
        }

        public readonly IdentifierIndex identifier;
        public readonly FieldIndex index;
        public TypeFlagsMask flags;
        public readonly TypeIndex fieldType;
        public readonly TypeIndex declaringType;
        // Temporary data for linker
        public nuint offset;
        public TypeSizeInfo sizeInfo;
    }
}