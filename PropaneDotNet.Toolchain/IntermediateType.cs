using PropaneDotNet.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace PropaneDotNet.Toolchain
{
    internal struct TypeSizeInfo
    {
        public TypeSizeInfo(nuint size)
        {
            this.size = size;
            pack = (uint)size;
        }
        public TypeSizeInfo(nuint size, uint pack)
        {
            this.size = size;
            this.pack = pack;
        }

        public nuint size;
        public uint pack;
    }

    internal sealed class IntermediateType : IIntermediateDeclaration<IntermediateType.Definition>
    {
        internal sealed class Definition : IIntermediateDefinition
        {
            public GeneratedTypeInfo generatedTypeInfo;
            public FieldIndex[] fields = [];
            public uint desiredPacking;

            public bool TryGetFieldIndex(FieldIndex field, out ushort index)
            {
                for (int i = 0; i < fields.Length; i++)
                {
                    if (fields[i] == field)
                    {
                        index = (ushort)i;
                        return true;
                    }
                }
                index = default;
                return false;
            }
        }

        public IntermediateType(TypeIndex typeIndex)
        {
            identifier = IdentifierIndex.Invalid;
            this.index = typeIndex;
            arrayTypes = new();
        }
        public IntermediateType(IdentifierIndex identifier, TypeIndex typeIndex)
        {
            this.identifier = identifier;
            this.index = typeIndex;
            arrayTypes = new();
        }
        public IntermediateType(IdentifierIndex identifier, BaseTypeInfo baseTypeInfo, TypeIndex pointerUnderlyingType = TypeIndex.Invalid)
        {
            definition = new()
            {
                desiredPacking = (uint)baseTypeInfo.size
            };

            this.identifier = identifier;
            index = baseTypeInfo.typeIndex;
            flags = ExtendedTypeFlags.IsDefined;

            if (pointerUnderlyingType != TypeIndex.Invalid)
            {
                definition.generatedTypeInfo = new() { pointerInfo = new() { underlyingType = pointerUnderlyingType } };
                flags |= TypeFlags.IsPointerType;
            }

            arrayTypes = new();
            sizeInfo = new(baseTypeInfo.size);
        }
        public IntermediateType(IntermediateType other, bool copyDefinition)
        {
            identifier = other.identifier;
            index = other.index;
            flags = other.flags;
            pointerType = other.pointerType;
            arrayTypes = new(other.arrayTypes);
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
            generatedName = other.generatedName;
            sizeInfo = other.sizeInfo;
        }

        public static IntermediateType MakePointer(TypeIndex typeIndex, TypeIndex underlyingType)
        {
            IntermediateType result = new(typeIndex)
            {
                definition = new()
                {
                    generatedTypeInfo = new() { pointerInfo = new() { underlyingType = underlyingType } }
                },
            };
            result.flags |= TypeFlags.IsPointerType | (TypeFlags)ExtendedTypeFlags.IsDefined;
            return result;
        }
        public static IntermediateType MakeArray(TypeIndex typeIndex, TypeIndex underlyingType, nuint arraySize)
        {
            IntermediateType result = new(typeIndex)
            {
                definition = new()
                {
                    generatedTypeInfo = new() { arrayInfo = new() { underlyingType = underlyingType, arraySize = arraySize } }
                }
            };
            result.flags |= TypeFlags.IsArrayType | (TypeFlags)ExtendedTypeFlags.IsDefined;
            return result;
        }
        public static IntermediateType MakeSignature(TypeIndex typeIndex, SignatureIndex signatureIndex)
        {
            IntermediateType result = new(typeIndex)
            {
                definition = new()
                {
                    generatedTypeInfo = new() { signatureInfo = new() { signatureIndex = signatureIndex } }
                }
            };
            result.flags |= TypeFlags.IsSignatureType | (TypeFlags)ExtendedTypeFlags.IsDefined;
            return result;
        }
        public static IntermediateType CopyGeneratedType(IntermediateType copy)
        {
            IntermediateType result = new(copy.index)
            {
                definition = new()
                {
                    generatedTypeInfo = copy.definition!.generatedTypeInfo,
                },
                flags = copy.flags
            };
            return result;
        }

        public readonly IdentifierIndex identifier;
        public readonly TypeIndex index;
        public TypeFlagsMask flags;
        public TypeIndex pointerType = TypeIndex.Invalid;
        public readonly Dictionary<nuint, TypeIndex> arrayTypes;
        private Definition? definition;
        public string? generatedName = null;
        // Temporary data for linker
        public TypeSizeInfo sizeInfo = default;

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
            definition.generatedTypeInfo = srcDef.generatedTypeInfo;
            definition.fields = srcDef.fields.CloneArray();
            definition.desiredPacking = srcDef.desiredPacking;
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

        public bool IsBaseType => BaseTypes.IsBaseType(index);
    }
}