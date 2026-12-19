using PropaneDotNet.Core;
using System;
using System.Runtime.InteropServices;
using Version = PropaneDotNet.Core.Version;

namespace PropaneDotNet.Toolchain
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateFieldData
    {
        public IdentifierIndex identifier;
        public TypeFlags flags;
        public TypeIndex fieldType;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateSignatureData
    {
        public TypeIndex returnType;
        public Block<TypeIndex> parameters;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateOffsetData
    {
        public TypeIndex parentType;
        public TypeIndex fieldType;
        public Block<ushort> address;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateTypeDeclarationData
    {
        public IdentifierIndex identifier;
        public TypeFlags flags;
        public TypeIndex definition;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateTypeDefinitionData
    {
        public GeneratedTypeInfo generatedTypeInfo;
        public Block<IntermediateFieldData> fields;
        public uint desiredPacking;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateFunctionDeclarationData
    {
        public IdentifierIndex identifier;
        public TypeFlags flags;
        public SignatureIndex signature;
        public FunctionIndex definition;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateParameterData
    {
        public IdentifierIndex identifier;
        public TypeFlags flags;
        public TypeIndex parameterType;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateFunctionDefinitionData
    {
        public Block<IntermediateParameterData> parameters;
        public Block<byte> bytecode;
        public Block<TypeIndex> stack;
        public Block<uint> labels;
        public Block<UnresolvedIndex> unresolved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateGlobalDeclarationData
    {
        public IdentifierIndex identifier;
        public TypeIndex type;
        public TypeFlags flags;
        public GlobalIndex definition;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateGlobalDefinitionData
    {
        public Block<Argument> values;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct IntermediateData
    {
        internal static unsafe ref readonly IntermediateData ValidateDataHeader(ReadOnlySpan<byte> data)
        {
            if (data.Length < sizeof(IntermediateData) + sizeof(uint))
            {
                throw new ArgumentException("Invalid intermediate provided");
            }

            ref readonly IntermediateData dat = ref MemoryMarshal.AsRef<IntermediateData>(data);

            if (dat.header != Constants.intermediateHeaderConstant || MemoryMarshal.Cast<byte, uint>(data.Slice(data.Length - sizeof(uint)))[0] != Constants.footerConstant)
            {
                throw new ArgumentException("Invalid intermediate provided");
            }

            if (dat.version != Platform.GetVersion())
            {
                throw new ArgumentException("Intermediate was exported with a different toolchain version");
            }

            return ref dat;
        }
        public static unsafe void ValidateData(ReadOnlySpan<byte> data)
        {
            ValidateDataHeader(data);
        }


        internal uint header;
        public Version version;
        public Block<IntermediateSignatureData> signatures;
        public Block<IntermediateOffsetData> offsets;
        public Block<IntermediateTypeDeclarationData> typeDeclarations;
        public Block<IntermediateTypeDefinitionData> typeDefinitions;
        public Block<IntermediateFunctionDeclarationData> functionDeclarations;
        public Block<IntermediateFunctionDefinitionData> functionDefinitions;
        public Block<IntermediateGlobalDeclarationData> globalDeclarations;
        public Block<IntermediateGlobalDefinitionData> globalDefinitions;
        public Block<StringOffset> stringDataEntries;
        public Block<byte> stringData;
    }
}
