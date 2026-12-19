using PropaneDotNet.Core;
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace PropaneDotNet.Toolchain
{
    using Int8 = SByte;
    using UInt8 = Byte;

    [StructLayout(LayoutKind.Explicit, Pack = 4)]
    public struct Literal
    {
        [FieldOffset(0)]
        public Int8 i8;
        [FieldOffset(0)]
        public UInt8 u8;
        [FieldOffset(0)]
        public Int16 i16;
        [FieldOffset(0)]
        public UInt16 u16;
        [FieldOffset(0)]
        public Int32 i32;
        [FieldOffset(0)]
        public UInt32 u32;
        [FieldOffset(0)]
        public Int64 i64;
        [FieldOffset(0)]
        public UInt64 u64;
        [FieldOffset(0)]
        public Single f32;
        [FieldOffset(0)]
        public Double f64;
        [FieldOffset(0)]
        public IntPtr vptr;
        [FieldOffset(0)]
        public OffsetIndex offset;
        [FieldOffset(0)]
        public TypeIndex type;
        [FieldOffset(0)]
        public UIntPtr size;
        [FieldOffset(0)]
        public IntPtr index;
    }

    internal enum IntegerConversionResult
    {
        Success,
        IntegerOverflow,
        UnsignedNegation,
        InvalidIntegerType,
    }

    internal readonly struct Integer(bool negative, ulong value)
    {
        public const ulong Int8MaxNegativeValue = (ulong)Int8.MaxValue + 1;
        public const ulong Int16MaxNegativeValue = (ulong)Int16.MaxValue + 1;
        public const ulong Int32MaxNegativeValue = (ulong)Int32.MaxValue + 1;
        public const ulong Int64MaxNegativeValue = (ulong)Int64.MaxValue + 1;

        private readonly bool negative = negative;
        private readonly ulong value = value;

        public IntegerConversionResult TryConvert(TypeIndex destinationType, bool allowFloatingPoint, out Constant constant)
        {
            constant = default;
            switch (destinationType)
            {
                case TypeIndex.Int8:
                    if (negative ? (value > Int8MaxNegativeValue) : (value > (UInt64)Int8.MaxValue))
                    {
                        return IntegerConversionResult.IntegerOverflow;
                    }
                    constant = negative ? (value == Int8MaxNegativeValue ? Int8.MinValue : (Int8)(-(Int32)value)) : (Int8)value;
                    break;

                case TypeIndex.UInt8:
                    if (negative)
                    {
                        return IntegerConversionResult.UnsignedNegation;
                    }
                    if (negative ? (value > 0) : (value > (UInt64)UInt8.MaxValue))
                    {
                        return IntegerConversionResult.IntegerOverflow;
                    }
                    constant = (UInt8)value;
                    break;

                case TypeIndex.Int16:
                    if (negative ? (value > Int16MaxNegativeValue) : (value > (UInt64)Int16.MaxValue))
                    {
                        return IntegerConversionResult.IntegerOverflow;
                    }
                    constant = negative ? (value == Int16MaxNegativeValue ? Int16.MinValue : (Int16)(-(Int32)value)) : (Int16)value;
                    break;

                case TypeIndex.UInt16:
                    if (negative)
                    {
                        return IntegerConversionResult.UnsignedNegation;
                    }
                    if (negative ? (value > 0) : (value > (UInt64)UInt16.MaxValue))
                    {
                        return IntegerConversionResult.IntegerOverflow;
                    }
                    constant = (UInt16)value;
                    break;

                case TypeIndex.Int32:
                    if (negative ? (value > Int32MaxNegativeValue) : (value > (UInt64)Int32.MaxValue))
                    {
                        return IntegerConversionResult.IntegerOverflow;
                    }
                    constant = negative ? (value == Int32MaxNegativeValue ? Int32.MinValue : -(Int32)value) : (Int32)value;
                    break;

                case TypeIndex.UInt32:
                    if (negative)
                    {
                        return IntegerConversionResult.UnsignedNegation;
                    }
                    if (negative ? (value > 0) : (value > (UInt64)UInt32.MaxValue))
                    {
                        return IntegerConversionResult.IntegerOverflow;
                    }
                    constant = (UInt32)value;
                    break;

                case TypeIndex.Int64:
                    if (negative ? (value > Int64MaxNegativeValue) : (value > (UInt64)Int64.MaxValue))
                    {
                        return IntegerConversionResult.IntegerOverflow;
                    }
                    constant = negative ? (value == Int64MaxNegativeValue ? Int64.MinValue : -(Int64)value) : (Int64)value;
                    break;

                case TypeIndex.UInt64:
                    if (negative)
                    {
                        return IntegerConversionResult.UnsignedNegation;
                    }
                    constant = value;
                    break;

                case TypeIndex.Float:
                    if (!allowFloatingPoint)
                    {
                        return IntegerConversionResult.InvalidIntegerType;
                    }
                    constant = negative ? -((float)value) : (float)value;
                    break;

                case TypeIndex.Double:
                    if (!allowFloatingPoint)
                    {
                        return IntegerConversionResult.InvalidIntegerType;
                    }
                    constant = negative ? -((double)value) : (double)value;
                    break;

                default:
                    return IntegerConversionResult.InvalidIntegerType;
            }
            return IntegerConversionResult.Success;
        }
        public Constant Convert(TypeIndex destinationType, bool allowFloatingPoint)
        {
            switch (TryConvert(destinationType, allowFloatingPoint, out Constant constant))
            {
                case IntegerConversionResult.InvalidIntegerType:
                    throw new ArgumentException("Destination type must be an integer");
                case IntegerConversionResult.IntegerOverflow:
                    throw new ArgumentException("Integer overflow");
                case IntegerConversionResult.UnsignedNegation:
                    throw new ArgumentException($"Unable to negate unsigned integer type");
                default:
                    return constant;
            }
        }
        public static Integer FromConstant(Constant constant)
        {
            switch (constant.type)
            {
                case TypeIndex.Int8:
                    return constant.literal.i8 < 0 ? (constant.literal.i8 == Int8.MinValue ? new(true, Int8MaxNegativeValue) : new(true, (UInt64)(-constant.literal.i8))) : new(false, (ulong)constant.literal.i8);
                case TypeIndex.UInt8:
                    return new(false, constant.literal.u8);
                case TypeIndex.Int16:
                    return constant.literal.i16 < 0 ? (constant.literal.i16 == Int16.MinValue ? new(true, Int16MaxNegativeValue) : new(true, (UInt64)(-constant.literal.i16))) : new(false, (ulong)constant.literal.i16);
                case TypeIndex.UInt16:
                    return new(false, constant.literal.u16);
                case TypeIndex.Int32:
                    return constant.literal.i32 < 0 ? (constant.literal.i32 == Int32.MinValue ? new(true, Int32MaxNegativeValue) : new(true, (UInt64)(-constant.literal.i32))) : new(false, (ulong)constant.literal.i32);
                case TypeIndex.UInt32:
                    return new(false, constant.literal.u32);
                case TypeIndex.Int64:
                    return constant.literal.i64 < 0 ? (constant.literal.i64 == Int64.MinValue ? new(true, Int64MaxNegativeValue) : new(true, (UInt64)(-constant.literal.i64))) : new(false, (ulong)constant.literal.i64);
                case TypeIndex.UInt64:
                case TypeIndex.VoidPointer:
                    return new(false, constant.literal.u64);
                default:
                    throw new ArgumentException("Source type must be an integer");
            }
        }
    }

    internal static class LiteralUtility
    {
        private static void Advance(ref ReadOnlySpan<char> span, int len)
        {
            span = span.Slice(len, span.Length - len);
        }

        public static bool ParseNegate(ref ReadOnlySpan<char> str)
        {
            if (str.Length > 0)
            {
                switch (str[0])
                {
                    case '-':
                        Advance(ref str, 1);
                        return true;
                    case '+':
                        Advance(ref str, 1);
                        break;
                }
            }
            return false;
        }
        public static int ParseBase(ref ReadOnlySpan<char> str)
        {
            if (str.Length >= 2)
            {
                if (str[0] == '0')
                {
                    if (str[1] == 'x' || str[1] == 'X')
                    {
                        Advance(ref str, 2);
                        return 16;
                    }
                    if (str[1] == 'b' || str[1] == 'B')
                    {
                        Advance(ref str, 2);
                        return 2;
                    }
                }
            }
            return 10;
        }
        public static ulong ParseULong(ref ReadOnlySpan<char> str, int numBase = 10)
        {
            ReadOnlySpan<char> total = str;
            if (str.Length == 0)
            {
                throw new FormatException($"Invalid literal: '{total}'");
            }

            int literalLength = str.Length;
            for (int i = 0; i < str.Length; i++)
            {
                char c = str[i];
                if (numBase == 16 && Utility.IsHex(c)) continue;
                if (numBase >= 10 && Utility.IsDigit(c)) continue;
                if (numBase == 2 && Utility.IsBit(c)) continue;
                literalLength = i;
                break;
            }
            if (literalLength == 0)
            {
                throw new FormatException($"Invalid literal: '{total}'");
            }

            void StripLeadingZeros(ref ReadOnlySpan<char> str)
            {
                // Strip leading zeros
                int leadingZeroes = 0;
                for (int i = 0; i < literalLength; i++)
                {
                    if (str[i] == '0')
                    {
                        leadingZeroes++;
                    }
                    else
                    {
                        break;
                    }
                }
                if (leadingZeroes > 0)
                {
                    if (leadingZeroes == literalLength)
                    {
                        leadingZeroes--;
                    }
                    if (leadingZeroes > 0)
                    {
                        str = str.Slice(leadingZeroes);
                        literalLength -= leadingZeroes;
                    }
                }
            }

            ulong ulongValue = 0;
            if (numBase == 16)
            {
                StripLeadingZeros(ref str);

                // Check overflow
                if (literalLength > 16) throw new FormatException($"Integer overflow");

                ulong mul = 1;
                for (int i = literalLength - 1; i >= 0; i--)
                {
                    char c = str[i];
                    if (Utility.IsDigit(c)) ulongValue += ((ulong)c - '0') * mul;
                    if (Utility.IsLowercaseHex(c)) ulongValue += (((ulong)c - 'a') + 10) * mul;
                    if (Utility.IsUppercaseHex(c)) ulongValue += (((ulong)c - 'A') + 10) * mul;
                    mul *= 16;
                }
            }
            else if (numBase == 10)
            {
                StripLeadingZeros(ref str);

                // Check overflow
                const string ULongMax = "18446744073709551615";
                if (literalLength > ULongMax.Length)
                {
                    throw new FormatException($"Integer overflow");
                }
                if (literalLength == ULongMax.Length)
                {
                    for (int i = 0; i < literalLength; i++)
                    {
                        if (str[i] > ULongMax[i]) throw new FormatException($"Integer overflow");
                        if (str[i] < ULongMax[i]) break;
                    }
                }

                ulong mul = 1;
                for (int i = literalLength - 1; i >= 0; i--)
                {
                    char c = str[i];
                    ulongValue += ((ulong)c - '0') * mul;
                    mul *= 10;
                }
            }
            else if (numBase == 2)
            {
                StripLeadingZeros(ref str);

                // Check overflow
                if (literalLength > 64) throw new FormatException($"Integer overflow");

                ulong mul = 1;
                for (int i = literalLength - 1; i >= 0; i--)
                {
                    char c = str[i];
                    ulongValue += ((ulong)c - '0') * mul;
                    mul *= 2;
                }
            }
            Advance(ref str, literalLength);

            return ulongValue;
        }
        public static Constant ParseConstant(ReadOnlySpan<char> str, bool allowNegative = true, bool allowFloatingPoint = true)
        {
            if (str == Utility.NullKeyword)
            {
                return IntPtr.Zero;
            }
            ReadOnlySpan<char> total = str;
            bool negative = ParseNegate(ref str);
            if (negative && !allowNegative)
            {
                throw new FormatException("Negative literal not valid here");
            }
            if (str.Length > 0)
            {
                char c = str[0];
                if (c == '-' || c == '+')
                {
                    throw new FormatException($"Invalid literal: '{total}'");
                }
            }
            int numBase = ParseBase(ref str);
            if (numBase == 10)
            {
                bool isFloat = false;
                bool isExp = false;
                int end = str.Length;
                for (int i = 0; i < str.Length; i++)
                {
                    char c = str[i];
                    if (c == '.')
                    {
                        if (isFloat)
                        {
                            throw new FormatException($"Invalid literal: '{total}'");
                        }
                        isFloat = true;
                    }
                    else if (c == 'e' || c == 'E')
                    {
                        if (isExp)
                        {
                            throw new FormatException($"Invalid literal: '{total}'");
                        }
                        isFloat = true;
                        isExp = true;
                    }
                    else if (c == 'f' || c == 'F' || c == 'd' || c == 'D')
                    {
                        isFloat = true;
                        end = i;
                        break;
                    }
                }

                if (isFloat)
                {
                    if (!allowFloatingPoint)
                    {
                        throw new FormatException("Floating point literal not valid here");
                    }

                    TypeIndex floatType = TypeIndex.Double;
                    if (end != str.Length)
                    {
                        ReadOnlySpan<char> suffix = str.Slice(end);
                        switch (suffix[0])
                        {
                            case 'f':
                            case 'F':
                            {
                                if (suffix.Length == 1)
                                {
                                    floatType = TypeIndex.Float;
                                    break;
                                }

                                switch (suffix.Slice(1))
                                {
                                    case "32": floatType = TypeIndex.Float; break;
                                    case "64": floatType = TypeIndex.Double; break;
                                    default: throw new FormatException($"Invalid suffix: '{suffix}'");
                                }
                            }
                            break;

                            case 'd':
                            case 'D':
                                if (suffix.Length == 1)
                                {
                                    floatType = TypeIndex.Double;
                                    break;
                                }
                                throw new FormatException($"Invalid suffix: '{suffix}'");


                            default: throw new FormatException($"Invalid suffix: '{suffix}'");
                        }
                    }

                    if (floatType == TypeIndex.Float)
                    {
                        if (!float.TryParse(str.Slice(0, end), CultureInfo.InvariantCulture, out float floatValue))
                        {
                            throw new FormatException($"Invalid literal: '{total}'");
                        }
                        return negative ? -floatValue : floatValue;
                    }
                    else
                    {
                        if (!double.TryParse(str.Slice(0, end), CultureInfo.InvariantCulture, out double doubleValue))
                        {
                            throw new FormatException($"Invalid literal: '{total}'");
                        }
                        return negative ? -doubleValue : doubleValue;
                    }
                }
            }


            TypeIndex ParseIntegerSuffix(ReadOnlySpan<char> suffix)
            {
                if (suffix.Length > 0)
                {
                    switch (suffix[0])
                    {
                        case 'i':
                        case 'I':
                            switch (suffix.Slice(1))
                            {
                                case "8": return TypeIndex.Int8;
                                case "16": return TypeIndex.Int16;
                                case "32": return TypeIndex.Int32;
                                case "64": return TypeIndex.Int64;
                                default: throw new FormatException($"Invalid suffix: '{suffix}'");
                            }

                        case 'u':
                        case 'U':
                            if (suffix.Length == 1)
                            {
                                return TypeIndex.UInt32;
                            }
                            switch (suffix.Slice(1))
                            {
                                case "8": return TypeIndex.UInt8;
                                case "16": return TypeIndex.UInt16;
                                case "32": return TypeIndex.UInt32;
                                case "64": return TypeIndex.UInt64;
                                case "l": return TypeIndex.UInt64;
                                case "L": return TypeIndex.UInt64;
                                default: throw new FormatException($"Invalid suffix: '{suffix}'");
                            }

                        case 'l':
                        case 'L':
                            if (suffix.Length == 1)
                            {
                                return TypeIndex.Int64;
                            }
                            throw new FormatException($"Invalid suffix: '{suffix}'");

                        default:
                            throw new FormatException($"Invalid suffix: '{suffix}'");
                    }
                }
                return TypeIndex.Invalid;
            }

            ulong ulongValue = ParseULong(ref str, numBase);
            TypeIndex baseType = ParseIntegerSuffix(str);
            if (baseType == TypeIndex.Invalid)
            {
                if (ulongValue <= (negative ? Integer.Int32MaxNegativeValue : Int32.MaxValue))
                {
                    baseType = TypeIndex.Int32;
                }
                else if (!negative && ulongValue <= UInt32.MaxValue)
                {
                    baseType = TypeIndex.UInt32;
                }
                else if (ulongValue <= (negative ? Integer.Int64MaxNegativeValue : Int64.MaxValue))
                {
                    baseType = TypeIndex.Int64;
                }
                else
                {
                    baseType = TypeIndex.UInt64;
                }
            }

            return new Integer(negative, ulongValue).Convert(baseType, false);
        }

        public static bool TryImplicitConvert(TypeIndex destinationType, Constant constant, out Constant result)
        {
            if (destinationType <= TypeIndex.UInt64)
            {
                if (constant.type <= TypeIndex.UInt64)
                {
                    if (Integer.FromConstant(constant).TryConvert(destinationType, false, out result) == IntegerConversionResult.Success)
                    {
                        return true;
                    }
                }
            }
            else if (constant.type == TypeIndex.Int32 || BaseTypes.ImplicitConversionAllowed(destinationType, constant.type))
            {
                if (destinationType == TypeIndex.Double)
                {
                    if (constant.type == TypeIndex.Double)
                    {
                        result = constant.literal.f64;
                        return true;
                    }
                    else if (constant.type == TypeIndex.Float)
                    {
                        result = (double)constant.literal.f32;
                        return true;
                    }
                    else if (constant.type <= TypeIndex.UInt64)
                    {
                        result = Integer.FromConstant(constant).Convert(destinationType, true);
                        return true;
                    }
                }
                else if (destinationType == TypeIndex.Float)
                {
                    if (constant.type == TypeIndex.Float)
                    {
                        result = constant.literal.f32;
                        return true;
                    }
                    else if (constant.type <= TypeIndex.UInt64)
                    {
                        result = Integer.FromConstant(constant).Convert(destinationType, true);
                        return true;
                    }
                }
            }
            result = default;
            return false;
        }

        public static Constant ConvertIntegerToPointer(Constant constant)
        {
            switch (constant.type)
            {
                case TypeIndex.Int8: return (IntPtr)constant.literal.i8;
                case TypeIndex.UInt8: return (IntPtr)constant.literal.u8;
                case TypeIndex.Int16: return (IntPtr)constant.literal.i16;
                case TypeIndex.UInt16: return (IntPtr)constant.literal.u16;
                case TypeIndex.Int32: return (IntPtr)constant.literal.i32;
                case TypeIndex.UInt32: return (IntPtr)constant.literal.u32;
                case TypeIndex.Int64: return (IntPtr)constant.literal.i64;
                case TypeIndex.UInt64: return (IntPtr)constant.literal.u64;
                default: throw new ArgumentException("Literal type must be an integer");
            }
        }

        public static void ToString(this Literal literal, TypeIndex type, StringBuilder output)
        {
            void EnsureFloatingPoint(int start)
            {
                // A literal without '.' or an exponent parses back as an integer, which also drops the sign of -0
                for (int i = start; i < output.Length; i++)
                {
                    char c = output[i];
                    if (c == '.' || c == 'e' || c == 'E')
                    {
                        return;
                    }
                }
                output.Append(".0");
            }
            switch (type)
            {
                case TypeIndex.Int8:
                    output.Append(literal.i8);
                    break;
                case TypeIndex.UInt8:
                    output.Append(literal.u8);
                    break;
                case TypeIndex.Int16:
                    output.Append(literal.i16);
                    break;
                case TypeIndex.UInt16:
                    output.Append(literal.u16);
                    break;
                case TypeIndex.Int32:
                    output.Append(literal.i32);
                    break;
                case TypeIndex.UInt32:
                    output.Append(literal.u32);
                    break;
                case TypeIndex.Int64:
                    output.Append(literal.i64);
                    break;
                case TypeIndex.UInt64:
                    output.Append(literal.u64);
                    break;
                case TypeIndex.Float:
                    if (float.IsNaN(literal.f32))
                    {
                        output.Append(Utility.NaNKeyword);
                    }
                    else if (float.IsPositiveInfinity(literal.f32))
                    {
                        output.Append(Utility.InfKeyword);
                    }
                    else if (float.IsNegativeInfinity(literal.f32))
                    {
                        output.Append('-');
                        output.Append(Utility.InfKeyword);
                    }
                    else
                    {
                        int len = output.Length;
                        output.AppendFormat(CultureInfo.InvariantCulture, "{0:G9}", literal.f32);
                        EnsureFloatingPoint(len);
                        output.Append('f');
                    }
                    break;
                case TypeIndex.Double:
                    if (double.IsNaN(literal.f64))
                    {
                        output.Append(Utility.NaNKeyword);
                    }
                    else if (double.IsPositiveInfinity(literal.f64))
                    {
                        output.Append(Utility.InfKeyword);
                    }
                    else if (double.IsNegativeInfinity(literal.f64))
                    {
                        output.Append('-');
                        output.Append(Utility.InfKeyword);
                    }
                    else
                    {
                        int len = output.Length;
                        output.AppendFormat(CultureInfo.InvariantCulture, "{0:G17}", literal.f64);
                        EnsureFloatingPoint(len);
                    }
                    break;
                case TypeIndex.VoidPointer:
                    if (literal.u64 == 0)
                    {
                        output.Append(Utility.NullKeyword);
                    }
                    else
                    {
                        output.Append("0x");
                        if (BaseTypes.pointerSize == 4)
                        {
                            output.AppendFormat("{0:x}", literal.u32);
                        }
                        else
                        {
                            output.AppendFormat("{0:x}", literal.u64);
                        }
                    }
                    break;
                default:
                    throw new ArgumentException("Malformed constant type");
            }
        }
    }
}