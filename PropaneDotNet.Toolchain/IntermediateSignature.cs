using PropaneDotNet.Core;
using System;

namespace PropaneDotNet.Toolchain
{
    internal sealed class IntermediateSignature
    {
        public IntermediateSignature(SignatureIndex index, TypeIndex returnType, ReadOnlySpan<TypeIndex> parameterTypes, BinaryKey key)
        {
            this.index = index;
            this.returnType = returnType;
            this.parameters = parameterTypes.ToArray();
            this.key = key;
        }
        public IntermediateSignature(IntermediateSignature other)
        {
            index = other.index;
            returnType = other.returnType;
            parameters = other.parameters.CloneArray();
            key = other.key;
            signatureType = other.signatureType;
            parameterSize = other.parameterSize;
        }

        public readonly SignatureIndex index;
        public readonly TypeIndex returnType;
        public readonly TypeIndex[] parameters;
        public readonly BinaryKey key;
        public TypeIndex signatureType = TypeIndex.Invalid;
        // Temporary data for linker
        public nuint parameterSize;

        public bool HasReturnValue => returnType != TypeIndex.Void;
    }
}