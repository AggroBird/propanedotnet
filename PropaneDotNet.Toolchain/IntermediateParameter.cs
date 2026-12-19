using PropaneDotNet.Core;

namespace PropaneDotNet.Toolchain
{
    internal sealed class IntermediateParameter
    {
        public IntermediateParameter(IdentifierIndex identifier, ParameterIndex index, TypeIndex parameterType, FunctionIndex declaringFunction)
        {
            this.identifier = identifier;
            this.index = index;
            this.parameterType = parameterType;
            this.declaringFunction = declaringFunction;
        }
        public IntermediateParameter(IntermediateParameter other)
        {
            identifier = other.identifier;
            index = other.index;
            flags = other.flags;
            parameterType = other.parameterType;
            declaringFunction = other.declaringFunction;
        }

        public readonly IdentifierIndex identifier;
        public readonly ParameterIndex index;
        public TypeFlagsMask flags;
        public readonly TypeIndex parameterType;
        public readonly FunctionIndex declaringFunction;
    }
}