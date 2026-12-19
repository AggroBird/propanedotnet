using PropaneDotNet.Core;
using System;
using System.Diagnostics.CodeAnalysis;

namespace PropaneDotNet.Toolchain
{
    internal sealed class IntermediateGlobal : IIntermediateDeclaration<IntermediateGlobal.Definition>
    {
        internal sealed class Definition : IIntermediateDefinition
        {
            public Argument[] values = [];
        }

        public IntermediateGlobal(IdentifierIndex identifier, GlobalIndex index, TypeIndex type)
        {
            this.identifier = identifier;
            this.index = index;
            this.type = type;
        }
        public IntermediateGlobal(IntermediateGlobal other, bool copyDefinition)
        {
            identifier = other.identifier;
            index = other.index;
            type = other.type;
            flags = other.flags;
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
        }

        public readonly IdentifierIndex identifier;
        public readonly GlobalIndex index;
        public TypeIndex type;
        public TypeFlagsMask flags;
        private Definition? definition;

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
            definition = CreateDefinition();
            definition.values = srcDef.values.CloneArray();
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