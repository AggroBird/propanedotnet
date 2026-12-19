using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace PropaneDotNet.Core
{
    public enum ArgumentType : byte
    {
        Stackvar = 0,
        Parameter,
        Global,
        Constant,
    }

    public enum ArgumentPrefix : byte
    {
        None = 0,
        Dereference,
        AddressOf,
        SizeOf,
    }

    public enum ArgumentModifier : byte
    {
        None = 0,
        DirectField,
        IndirectField,
        Index,
    }

    [Flags]
    public enum ArgumentInlineFlags : byte
    {
        None = 0,
        Zero = 1,
        Packed = 2,
    }

    public enum ConstantType : byte
    {
        Int8,
        UInt8,
        Int16,
        UInt16,
        Int32,
        UInt32,
        Int64,
        UInt64,
        Float,
        Double,
        Pointer,
        TypeSize,
    }

    public readonly struct Header
    {
        private const byte FlagMask = 0b11;
        private const byte ConstantTypeMask = 0b1111;
        private const int TypeOffset = 6;
        private const int PrefixOffset = 4;
        private const int ModifierOffset = 2;
        private const int ConstantTypeOffset = 2;

        internal Header(ArgumentType type, ArgumentPrefix prefix, ArgumentModifier modifier, ArgumentInlineFlags inlineFlags)
        {
            bits = (byte)(
             ((uint)type & FlagMask) << TypeOffset |
             ((uint)prefix & FlagMask) << PrefixOffset |
             ((uint)modifier & FlagMask) << ModifierOffset |
             ((uint)inlineFlags & FlagMask));
        }
        internal Header(ArgumentType type, ConstantType constantType, ArgumentInlineFlags inlineFlags)
        {
            bits = (byte)(
             ((uint)type & FlagMask) << TypeOffset |
             ((uint)constantType & ConstantTypeMask) << ConstantTypeOffset |
             ((uint)inlineFlags & FlagMask));
        }

        private readonly byte bits;

        public readonly ArgumentType Type => (ArgumentType)((bits >> TypeOffset) & FlagMask);
        public readonly ArgumentPrefix Prefix => (ArgumentPrefix)((bits >> PrefixOffset) & FlagMask);
        public readonly ArgumentModifier Modifier => (ArgumentModifier)((bits >> ModifierOffset) & FlagMask);
        public readonly ArgumentInlineFlags InlineFlags => (ArgumentInlineFlags)(bits & FlagMask);
        public readonly ConstantType ConstantType => (ConstantType)((bits >> ConstantTypeOffset) & ConstantTypeMask);
        public readonly ConstantType GetConstantType(out TypeIndex typeIndex)
        {
            ConstantType constantType = ConstantType;
            typeIndex = constantType switch
            {
                ConstantType.Pointer => TypeIndex.VoidPointer,
                ConstantType.TypeSize => BaseTypes.sizeType,
                _ => (TypeIndex)constantType,
            };
            return constantType;
        }
    }

    public enum IdentifierIndex : uint
    {
        Invalid = ~0u,
    }

    public enum TypeIndex : uint
    {
        Int8,
        UInt8,
        Int16,
        UInt16,
        Int32,
        UInt32,
        Int64,
        UInt64,
        Float,
        Double,
        VoidPointer,
        Void,

        Invalid = ~0u,
    }

    public enum FunctionIndex : uint
    {
        Invalid = ~0u,
    }

    public enum SignatureIndex : uint
    {
        Invalid = ~0u,
    }

    public enum FieldIndex : uint
    {
        Invalid = ~0u,
    }

    public enum ParameterIndex : uint
    {
        Invalid = ~0u,
    }

    public enum OffsetIndex : uint
    {
        Invalid = ~0u,
    }

    public enum GlobalIndex : uint
    {
        Invalid = ~0u,
    }

    public enum LabelIndex : uint
    {
        Invalid = ~0u,
    }

    public enum MetaIndex : uint
    {
        Invalid = ~0u,
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Block<T> where T : unmanaged
    {
        internal Block(uint offset, uint length)
        {
            this.offset = offset;
            this.length = length;
        }

        private uint offset;
        private uint length;

        public readonly ref T this[int index]
        {
            get
            {
                if ((uint)index >= length)
                {
                    throw new IndexOutOfRangeException(nameof(index));
                }
                return ref Unsafe.Add(ref GetReference(), index);
            }
        }
        public readonly int Length => (int)length;

        public readonly ReadOnlySpan<T> AsSpan()
        {
            if (length == 0)
            {
                return default;
            }
            return MemoryMarshal.CreateReadOnlySpan(ref GetReference(), (int)length);
        }
        private readonly ref T GetReference()
        {
            ref byte blockAddress = ref Unsafe.As<Block<T>, byte>(ref Unsafe.AsRef(in this));
            return ref Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref blockAddress, offset));
        }

        internal readonly unsafe T* GetPointer()
        {
            return (T*)Unsafe.AsPointer(ref GetReference());
        }

        public readonly T[] ToArray()
        {
            if (length == 0)
            {
                return Array.Empty<T>();
            }
            T[] result = new T[length];
            AsSpan().CopyTo(result);
            return result;
        }
    }

    [StructLayout(LayoutKind.Explicit, Pack = 4)]
    public struct GeneratedTypeInfo
    {
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct PointerInfo
        {
            public TypeIndex underlyingType;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct ArrayInfo
        {
            public TypeIndex underlyingType;
            public nuint arraySize;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct SignatureInfo
        {
            public SignatureIndex signatureIndex;
        }

        [FieldOffset(0)]
        public PointerInfo pointerInfo;
        [FieldOffset(0)]
        public ArrayInfo arrayInfo;
        [FieldOffset(0)]
        public SignatureInfo signatureInfo;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Field
    {
        public IdentifierIndex identifier;
        public TypeIndex type;
        public nuint offset;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Type
    {
        public IdentifierIndex identifier;
        public TypeIndex index;
        public TypeFlags flags;
        public GeneratedTypeInfo generatedTypeInfo;
        public Block<Field> fields;
        public TypeIndex pointerType;
        public nuint size;

        public bool IsBaseType => BaseTypes.IsBaseType(index);
        public bool IsPointerType => (flags & TypeFlags.IsPointerType) != TypeFlags.None;
        public bool IsArrayType => (flags & TypeFlags.IsArrayType) != TypeFlags.None;
        public bool IsSignatureType => (flags & TypeFlags.IsSignatureType) != TypeFlags.None;
        public bool IsGeneratedType => (flags & TypeFlags.IsGeneratedType) != TypeFlags.None;
        public uint Packing => ((uint)flags >> TypeFlagsMask.PackFlagOffset) & 0xF;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Parameter
    {
        public IdentifierIndex identifier;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Variable
    {
        public TypeIndex type;
        public nuint offset;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Function
    {
        public IdentifierIndex identifier;
        public FunctionIndex index;
        public TypeFlags flags;
        public SignatureIndex signature;
        public Block<byte> bytecode;
        public Block<uint> labels;
        public Block<Parameter> parameters;
        public Block<Variable> stack;
        public uint externalIndex;
        public nuint stackSize;

        public bool IsExternal => (flags & TypeFlags.IsExternal) != TypeFlags.None;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Signature
    {
        public SignatureIndex index;
        public TypeIndex returnType;
        public Block<Variable> parameters;
        public nuint parameterSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Offset
    {
        public OffsetIndex index;
        public TypeIndex parentType;
        public TypeIndex fieldType;
        public Block<ushort> address;
        public nuint offset;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct StringOffset
    {
        public StringOffset(uint offset, uint length)
        {
            this.offset = offset;
            this.length = length;
        }

        public uint offset;
        public uint length;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Global
    {
        public GlobalIndex index;
        public IdentifierIndex identifier;
        public TypeIndex type;
        public TypeFlags flags;
        public nuint offset;

        public bool IsConstant => (flags & TypeFlags.IsConstant) != TypeFlags.None;
    }

    [Flags]
    public enum InitializerFlags : uint
    {
        None = 0,
        IsPointer = 1,
        IsSizeOf = 2,
        ApplyOffset = 4,
        ApplyIndex = 8,
        Modifier = ApplyOffset | ApplyIndex,
    }

    [StructLayout(LayoutKind.Explicit, Pack = 4)]
    public struct Modifier
    {
        [FieldOffset(0)]
        public OffsetIndex offset;
        [FieldOffset(0)]
        public nint index;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct PointerInitializer
    {
        public GlobalIndex target;
        public Modifier modifier;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct SizeOfInitializer
    {
        public TypeIndex type;
    }

    [StructLayout(LayoutKind.Explicit, Pack = 4)]
    public struct InitializerData
    {
        [FieldOffset(0)]
        public PointerInitializer pointer;
        [FieldOffset(0)]
        public SizeOfInitializer sizeOf;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Initializer
    {
        public GlobalIndex global;
        public nuint offset;
        public InitializerFlags flags;
        public InitializerData data;

        public bool IsPointerInitializer => (flags & InitializerFlags.IsPointer) != InitializerFlags.None;
        public bool IsSizeOfInitializer => (flags & InitializerFlags.IsSizeOf) != InitializerFlags.None;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct AssemblyData
    {
        internal static unsafe ref readonly AssemblyData ValidateDataHeader(ReadOnlySpan<byte> data)
        {
            if (data.Length < sizeof(AssemblyData) + sizeof(uint))
            {
                throw new ArgumentException("Invalid assembly provided");
            }

            ref readonly AssemblyData dat = ref MemoryMarshal.AsRef<AssemblyData>(data);

            if (dat.header != Constants.assemblyHeaderConstant || MemoryMarshal.Cast<byte, uint>(data.Slice(data.Length - sizeof(uint)))[0] != Constants.footerConstant)
            {
                throw new ArgumentException("Invalid assembly provided");
            }

            if (dat.version != Platform.GetVersion())
            {
                throw new ArgumentException("Assembly was exported with a different toolchain version");
            }

            return ref dat;
        }
        public static void ValidateData(ReadOnlySpan<byte> data)
        {
            ValidateDataHeader(data);
        }
        public static void ValidateData(ReadOnlySpan<byte> data, PropaneRuntimeLibrary? runtimeLibrary)
        {
            if (ValidateDataHeader(data).runtimeHash != (runtimeLibrary == null ? 0 : runtimeLibrary.GetRuntimeHash()))
            {
                throw new ArgumentException("Assembly runtime library hash mismatch");
            }
        }

        internal uint header;
        public Version version;
        public Block<Type> types;
        public Block<Function> functions;
        public Block<Signature> signatures;
        public Block<Offset> offsets;
        public Block<Global> globals;
        public Block<byte> globalData;
        public Block<byte> constantData;
        public Block<Initializer> initializers;
        public Block<StringOffset> stringDataEntries;
        public Block<byte> stringData;
        public FunctionIndex entrypoint;
        public ulong runtimeHash;

        public string GetString(IdentifierIndex index)
        {
            if ((uint)index >= (uint)stringDataEntries.Length)
            {
                throw new IndexOutOfRangeException(nameof(index));
            }
            ref StringOffset entry = ref stringDataEntries[(int)index];
            return Encoding.UTF8.GetString(stringData.AsSpan().Slice((int)entry.offset, (int)entry.length));
        }
        public FunctionIndex DecodeFunctionAddress(IntPtr address)
        {
            FunctionIndex functionIndex = (FunctionIndex)((uint)address ^ unchecked((uint)Constants.FunctionIndexMask));
            if ((uint)functionIndex >= functions.Length)
            {
                return FunctionIndex.Invalid;
            }
            return functionIndex;
        }
    }
}