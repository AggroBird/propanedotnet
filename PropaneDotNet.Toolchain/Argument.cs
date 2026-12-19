using PropaneDotNet.Core;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Toolchain
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct PackedHeader
    {
        private const uint FlagMask = 0b11;
        private const int TypeOffset = 30;
        private const uint TypeMask = FlagMask << TypeOffset;
        private const int PrefixOffset = 28;
        private const uint PrefixMask = FlagMask << PrefixOffset;
        private const int ModifierOffset = 26;
        private const uint ModifierMask = FlagMask << ModifierOffset;
        private const int FunctionAddressFlagMaskOffset = 25;
        private const uint FunctionAddressFlagMask = 1 << FunctionAddressFlagMaskOffset;

        internal PackedHeader(ArgumentType type, uint index, bool functionAddressFlag, ArgumentPrefix prefix, ArgumentModifier modifier)
        {
            bits = index & Constants.IndexMax
             | ((uint)type & FlagMask) << TypeOffset
             | ((uint)prefix & FlagMask) << PrefixOffset
             | ((uint)modifier & FlagMask) << ModifierOffset
             | (functionAddressFlag ? FunctionAddressFlagMask : 0u);
        }
        internal PackedHeader(Header header, uint index) : this(header.Type, index, false, header.Prefix, header.Modifier)
        {

        }

        internal uint bits;

        public ArgumentType Type
        {
            readonly get
            {
                return (ArgumentType)((bits >> TypeOffset) & FlagMask);
            }
            set
            {
                bits = (bits & ~TypeMask) | ((uint)value & FlagMask) << TypeOffset;
            }
        }
        public ArgumentPrefix Prefix
        {
            readonly get
            {
                return (ArgumentPrefix)((bits >> PrefixOffset) & FlagMask);
            }
            set
            {
                bits = (bits & ~PrefixMask) | ((uint)value & FlagMask) << PrefixOffset;
            }
        }
        public ArgumentModifier Modifier
        {
            readonly get
            {
                return (ArgumentModifier)((bits >> ModifierOffset) & FlagMask);
            }
            set
            {
                bits = (bits & ~ModifierMask) | ((uint)value & FlagMask) << ModifierOffset;
            }
        }
        public uint Index
        {
            readonly get
            {
                return bits & Constants.IndexMax;
            }
            set
            {
                bits = (bits & ~Constants.IndexMax) | (value & Constants.IndexMax);
            }
        }
        internal TypeIndex ConstantType
        {
            get => (TypeIndex)Index;
            set => Index = (uint)value;
        }
        internal bool FunctionAddressFlag
        {
            get => (bits & FunctionAddressFlagMask) != 0;
            set
            {
                if (value)
                {
                    bits |= FunctionAddressFlagMask;
                }
                else
                {
                    bits &= ~FunctionAddressFlagMask;
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Argument
    {
        internal Argument(PackedHeader header, Literal literal = default)
        {
            this.header = header;
            this.literal = literal;
        }
        internal Argument(ArgumentType type, uint index, bool functionAddressFlag = false, ArgumentModifier modifier = ArgumentModifier.None, ArgumentPrefix prefix = ArgumentPrefix.None)
        {
            header = new(type, index, functionAddressFlag, prefix, modifier);
        }

        internal Argument(TypeIndex constantType, Literal literal)
        {
            header = new(ArgumentType.Constant, (uint)constantType, false, ArgumentPrefix.None, ArgumentModifier.None);
            this.literal = literal;
        }

        public static implicit operator Argument(sbyte i8) => new(TypeIndex.Int8, new Literal() { i8 = i8 });
        public static implicit operator Argument(byte u8) => new(TypeIndex.UInt8, new Literal() { u8 = u8 });
        public static implicit operator Argument(short i16) => new(TypeIndex.Int16, new Literal() { i16 = i16 });
        public static implicit operator Argument(ushort u16) => new(TypeIndex.UInt16, new Literal() { u16 = u16 });
        public static implicit operator Argument(int i32) => new(TypeIndex.Int32, new Literal() { i32 = i32 });
        public static implicit operator Argument(uint u32) => new(TypeIndex.UInt32, new Literal() { u32 = u32 });
        public static implicit operator Argument(long i64) => new(TypeIndex.Int64, new Literal() { i64 = i64 });
        public static implicit operator Argument(ulong u64) => new(TypeIndex.UInt64, new Literal() { u64 = u64 });
        public static implicit operator Argument(float f32) => new(TypeIndex.Float, new Literal() { f32 = f32 });
        public static implicit operator Argument(double f64) => new(TypeIndex.Double, new Literal() { f64 = f64 });
        public static implicit operator Argument(IntPtr vptr) => new(TypeIndex.VoidPointer, new Literal() { vptr = vptr });
        public static implicit operator Argument(UIntPtr vptr) => new(TypeIndex.VoidPointer, new Literal() { vptr = (IntPtr)vptr });

        public static implicit operator Argument(Constant constant) => new(constant.type, constant.literal);

        internal PackedHeader header;
        internal Literal literal;

        public readonly PackedHeader Header => header;
        public readonly Literal Literal => literal;

        public Argument Base => new(header.Type, header.Index, header.FunctionAddressFlag);

        public override string ToString()
        {
            string result;
            switch (header.Type)
            {
                case ArgumentType.Constant:
                    if (header.Prefix == ArgumentPrefix.SizeOf)
                    {
                        return $"sizeof(type<{header.Index}>)";
                    }
                    result = header.ConstantType switch
                    {
                        TypeIndex.Int8 => $"{literal.i8}i8",
                        TypeIndex.UInt8 => $"{literal.u8}u8",
                        TypeIndex.Int16 => $"{literal.i16}i16",
                        TypeIndex.UInt16 => $"{literal.u16}u16",
                        TypeIndex.Int32 => $"{literal.i32}i32",
                        TypeIndex.UInt32 => $"{literal.u32}u32",
                        TypeIndex.Int64 => $"{literal.i64}i64",
                        TypeIndex.UInt64 => $"{literal.u64}u64",
                        TypeIndex.Float => $"{literal.f32.ToString("G9", CultureInfo.InvariantCulture)}f32",
                        TypeIndex.Double => $"{literal.f64.ToString("G17", CultureInfo.InvariantCulture)}f64",
                        TypeIndex.VoidPointer => $"0x{literal.vptr:x}",
                        _ => "???",
                    };
                    return result;
                case ArgumentType.Stackvar:
                    result = header.Index == Constants.IndexMax ? "retval" : $"stack<{header.Index}>";
                    break;
                case ArgumentType.Parameter:
                    result = $"param<{header.Index}>";
                    break;
                case ArgumentType.Global:
                    if (header.FunctionAddressFlag)
                    {
                        result = $"function<{header.Index}>";
                    }
                    else
                    {
                        result = $"global<{header.Index}>";
                    }
                    break;
                default:
                    result = "unknown";
                    break;
            }
            switch (header.Modifier)
            {
                case ArgumentModifier.DirectField:
                    result = $"{result}.field<{literal.offset}>";
                    break;
                case ArgumentModifier.IndirectField:
                    result = $"{result}->field<{literal.offset}>";
                    break;
                case ArgumentModifier.Index:
                    result = $"{result}[{literal.index}]";
                    break;
            }
            switch (header.Prefix)
            {
                case ArgumentPrefix.Dereference:
                    result = $"*{result}";
                    break;
                case ArgumentPrefix.AddressOf:
                    result = $"&{result}";
                    break;
                case ArgumentPrefix.SizeOf:
                    result = $"sizeof({result})";
                    break;
            }
            return result;
        }


        public bool Equals(Argument other)
        {
            return header.bits == other.header.bits && literal.u64 == other.literal.u64;
        }
        public override bool Equals([NotNullWhen(true)] object? obj)
        {
            return obj is Argument other && Equals(other);
        }
        public override int GetHashCode()
        {
            return header.bits.GetHashCode() ^ literal.u64.GetHashCode();
        }

        public static bool operator ==(Argument lhs, Argument rhs)
        {
            return lhs.header.bits == rhs.header.bits && lhs.literal.u64 == rhs.literal.u64;
        }
        public static bool operator !=(Argument lhs, Argument rhs)
        {
            return lhs.header.bits != rhs.header.bits || lhs.literal.u64 != rhs.literal.u64;
        }


        public static StackVariableReference Stack(uint index) => new(index);
        public static ParameterReference Param(uint index) => new(index);
        public static GlobalReference Global(GlobalIndex index) => new((uint)index, false);
        public static GlobalReference Global(FunctionIndex index) => new((uint)index, true);
        public static ReturnValueReference Retval => new();

        public static Argument Dereference(PrefixableArgument prefixableArgument)
        {
            PackedHeader header = prefixableArgument.header;
            header.Prefix = ArgumentPrefix.Dereference;
            return new(header, prefixableArgument.literal);
        }
        public static Argument AddressOf(PrefixableArgument prefixableArgument)
        {
            PackedHeader header = prefixableArgument.header;
            header.Prefix = ArgumentPrefix.AddressOf;
            return new(header, prefixableArgument.literal);
        }
        public static Argument SizeOf(PrefixableArgument prefixableArgument)
        {
            PackedHeader header = prefixableArgument.header;
            header.Prefix = ArgumentPrefix.SizeOf;
            return new(header, prefixableArgument.literal);
        }
        public static Argument SizeOf(TypeIndex type)
        {
            return new(ArgumentType.Constant, (uint)type, prefix: ArgumentPrefix.SizeOf);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Constant
    {
        public static Constant NullPointer => new(TypeIndex.VoidPointer, new Literal() { vptr = IntPtr.Zero });

        public static implicit operator Constant(sbyte i8) => new(TypeIndex.Int8, new Literal() { i8 = i8 });
        public static implicit operator Constant(byte u8) => new(TypeIndex.UInt8, new Literal() { u8 = u8 });
        public static implicit operator Constant(short i16) => new(TypeIndex.Int16, new Literal() { i16 = i16 });
        public static implicit operator Constant(ushort u16) => new(TypeIndex.UInt16, new Literal() { u16 = u16 });
        public static implicit operator Constant(int i32) => new(TypeIndex.Int32, new Literal() { i32 = i32 });
        public static implicit operator Constant(uint u32) => new(TypeIndex.UInt32, new Literal() { u32 = u32 });
        public static implicit operator Constant(long i64) => new(TypeIndex.Int64, new Literal() { i64 = i64 });
        public static implicit operator Constant(ulong u64) => new(TypeIndex.UInt64, new Literal() { u64 = u64 });
        public static implicit operator Constant(float f32) => new(TypeIndex.Float, new Literal() { f32 = f32 });
        public static implicit operator Constant(double f64) => new(TypeIndex.Double, new Literal() { f64 = f64 });
        public static implicit operator Constant(IntPtr vptr) => new(TypeIndex.VoidPointer, new Literal() { vptr = vptr });
        public static implicit operator Constant(UIntPtr vptr) => new(TypeIndex.VoidPointer, new Literal() { vptr = (IntPtr)vptr });

        internal Constant(TypeIndex type, Literal literal)
        {
            this.type = type;
            this.literal = literal;
        }

        internal TypeIndex type;
        internal Literal literal;

        public override string ToString() => ((Argument)this).ToString();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct PrefixableArgument
    {
        internal PrefixableArgument(ArgumentType type, uint index, bool functionAddressFlag)
        {
            header = new(type, index, functionAddressFlag, ArgumentPrefix.None, ArgumentModifier.None);
        }
        internal PrefixableArgument(ArgumentType type, uint index, bool functionAddressFlag, ArgumentModifier modifier, OffsetIndex offset)
        {
            header = new(type, index, functionAddressFlag, ArgumentPrefix.None, modifier);
            literal = new() { offset = offset };
        }
        internal PrefixableArgument(ArgumentType type, uint index, bool functionAddressFlag, ArgumentModifier modifier, nint arrayIndex = 0)
        {
            header = new(type, index, functionAddressFlag, ArgumentPrefix.None, modifier);
            literal = new() { index = arrayIndex };
        }

        internal PackedHeader header;
        internal Literal literal;

        public static implicit operator Argument(PrefixableArgument prefixableArgument) => new(prefixableArgument.header, prefixableArgument.literal);

        public override string ToString() => ((Argument)this).ToString();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct StackVariableReference
    {
        internal StackVariableReference(uint index)
        {
            this.index = index;
        }

        internal uint index;

        public static implicit operator Argument(StackVariableReference value) => new(ArgumentType.Stackvar, value.index);
        public static implicit operator PrefixableArgument(StackVariableReference value) => new(ArgumentType.Stackvar, value.index, false);
        public PrefixableArgument GetFieldDirect(OffsetIndex offset) => new(ArgumentType.Stackvar, index, false, ArgumentModifier.DirectField, offset);
        public PrefixableArgument GetFieldIndirect(OffsetIndex offset) => new(ArgumentType.Stackvar, index, false, ArgumentModifier.IndirectField, offset);
        public PrefixableArgument this[nint offset] => new(ArgumentType.Stackvar, index, false, ArgumentModifier.Index, offset);

        public override string ToString() => ((Argument)this).ToString();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct ParameterReference
    {
        internal ParameterReference(uint index)
        {
            this.index = index;
        }

        internal uint index;

        public static implicit operator Argument(ParameterReference value) => new(ArgumentType.Parameter, value.index);
        public static implicit operator PrefixableArgument(ParameterReference value) => new(ArgumentType.Parameter, value.index, false);
        public PrefixableArgument GetFieldDirect(OffsetIndex offset) => new(ArgumentType.Parameter, index, false, ArgumentModifier.DirectField, offset);
        public PrefixableArgument GetFieldIndirect(OffsetIndex offset) => new(ArgumentType.Parameter, index, false, ArgumentModifier.IndirectField, offset);
        public PrefixableArgument this[nint offset] => new(ArgumentType.Parameter, index, false, ArgumentModifier.Index, offset);

        public override string ToString() => ((Argument)this).ToString();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct ReturnValueReference
    {
        public static implicit operator Argument(ReturnValueReference value) => new(ArgumentType.Stackvar, Constants.IndexMax);
        public static implicit operator PrefixableArgument(ReturnValueReference value) => new(ArgumentType.Stackvar, Constants.IndexMax, false);
        public PrefixableArgument GetFieldDirect(OffsetIndex offset) => new(ArgumentType.Stackvar, Constants.IndexMax, false, ArgumentModifier.DirectField, offset);
        public PrefixableArgument GetFieldIndirect(OffsetIndex offset) => new(ArgumentType.Stackvar, Constants.IndexMax, false, ArgumentModifier.IndirectField, offset);
        public PrefixableArgument this[nint offset] => new(ArgumentType.Stackvar, Constants.IndexMax, false, ArgumentModifier.Index, offset);

        public override string ToString() => ((Argument)this).ToString();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct GlobalReference
    {
        internal GlobalReference(uint index, bool functionAddressFlag)
        {
            this.index = index;
            this.functionAddressFlag = functionAddressFlag;
        }

        internal uint index;
        internal bool functionAddressFlag;

        public static implicit operator Argument(GlobalReference value) => new(ArgumentType.Global, value.index, value.functionAddressFlag);
        public static implicit operator PrefixableArgument(GlobalReference value) => new(ArgumentType.Global, value.index, value.functionAddressFlag);
        public PrefixableArgument GetFieldDirect(OffsetIndex offset) => new(ArgumentType.Global, index, functionAddressFlag, ArgumentModifier.DirectField, offset);
        public PrefixableArgument GetFieldIndirect(OffsetIndex offset) => new(ArgumentType.Global, index, functionAddressFlag, ArgumentModifier.IndirectField, offset);
        public PrefixableArgument this[nint offset] => new(ArgumentType.Global, index, functionAddressFlag, ArgumentModifier.Index, offset);

        public override string ToString() => ((Argument)this).ToString();
    }
}
