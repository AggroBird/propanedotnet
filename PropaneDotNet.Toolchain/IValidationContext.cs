using PropaneDotNet.Core;

namespace PropaneDotNet.Toolchain
{
    internal interface IValidationContext
    {
        TypeIndex GetStackvarType(ref PackedHeader header);
        TypeIndex GetParameterType(ref PackedHeader header);
        TypeIndex GetGlobalType(ref PackedHeader header);
        TypeIndex GetRetvalType();
        TypeIndex ApplyOffset(TypeIndex type, OffsetIndex offset);
        TypeIndex ApplyIndex(TypeIndex type, nint index);
    }
}