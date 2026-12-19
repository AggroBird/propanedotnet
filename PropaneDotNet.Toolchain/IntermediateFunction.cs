using PropaneDotNet.Core;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Toolchain
{
    internal enum UnresolvedType : byte
    {
        Function,
        Global,
        Offset,
        Type,
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct UnresolvedIndex : IEquatable<UnresolvedIndex>
    {
        public UnresolvedIndex(UnresolvedType type, IndexType index)
        {
            bits = ((uint)type << 30) | index;
        }

        private uint bits;

        public UnresolvedType Type => (UnresolvedType)(bits >> 30);
        public IndexType Index => new(bits & Constants.IndexMax);

        public bool Equals(UnresolvedIndex other)
        {
            return bits == other.bits;
        }

        public override bool Equals([NotNullWhen(true)] object? obj)
        {
            return obj is UnresolvedIndex other && bits == other.bits;
        }
        public override int GetHashCode()
        {
            return bits.GetHashCode();
        }
    }

    internal sealed class IntermediateFunction : IIntermediateDeclaration<IntermediateFunction.Definition>
    {
        internal sealed class Definition : IIntermediateDefinition
        {
            public ParameterIndex[] parameters = [];
            public byte[] bytecode = [];
            public TypeIndex[] stack = [];
            public uint[] labels = [];
            public UnresolvedIndex[] unresolved = [];
        }

        public IntermediateFunction(IdentifierIndex identifier, FunctionIndex index, SignatureIndex signature)
        {
            this.identifier = identifier;
            this.index = index;
            this.signature = signature;
            symbolConstant = GlobalIndex.Invalid;
            patchedLabels = [];
        }
        public IntermediateFunction(IntermediateFunction other, bool copyDefinition)
        {
            identifier = other.identifier;
            index = other.index;
            flags = other.flags;
            signature = other.signature;
            symbolConstant = other.symbolConstant;
            if (other.definition != null)
            {
                if (copyDefinition)
                {
                    CopyDefinition(other.definition);
                }
                else
                {
                    flags &= ~ExtendedTypeFlags.IsDefined;
                }
            }
            stackSize = other.stackSize;
            bytecodeOffset = other.bytecodeOffset;
            bytecodeLength = other.bytecodeLength;
            patchedLabels = other.patchedLabels;
        }

        public readonly IdentifierIndex identifier;
        public readonly FunctionIndex index;
        public TypeFlagsMask flags;
        public SignatureIndex signature;
        public GlobalIndex symbolConstant;
        private Definition? definition;
        // Temporary data for linker
        public nuint stackSize;
        public int bytecodeOffset;
        public int bytecodeLength;
        public uint[] patchedLabels;

        public Definition CreateDefinition()
        {
            if (definition != null)
            {
                throw new InvalidOperationException();
            }
            definition = new();
            return definition;
        }
        public Definition CopyDefinition(in Definition srcDef)
        {
            var definition = CreateDefinition();
            definition.parameters = srcDef.parameters;
            definition.bytecode = srcDef.bytecode.CloneArray();
            definition.stack = srcDef.stack.CloneArray();
            definition.labels = srcDef.labels.CloneArray();
            definition.unresolved = srcDef.unresolved.CloneArray();
            return definition;
        }
        public bool TryGetDefinition([NotNullWhen(true)] out Definition? definition)
        {
            definition = this.definition;
            return definition != null;
        }
        public Definition GetDefinitionSafe()
        {
            return definition ?? throw new NullReferenceException(nameof(definition));
        }
    }
}