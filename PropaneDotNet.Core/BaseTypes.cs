using System;

namespace PropaneDotNet.Core
{
    using Int8 = SByte;
    using UInt8 = Byte;

    public readonly struct BaseTypeInfo(string identifier, TypeIndex typeIndex, nuint size, System.Type systemType)
    {
        public readonly string identifier = identifier;
        public readonly TypeIndex typeIndex = typeIndex;
        public readonly nuint size = size;
        public readonly System.Type systemType = systemType;
    }

    public static class BaseTypes
    {
        public static readonly nuint pointerSize = (nuint)nuint.Size;
        public static readonly TypeIndex offsetType = pointerSize == 4 ? TypeIndex.Int32 : TypeIndex.Int64;
        public static readonly TypeIndex sizeType = pointerSize == 4 ? TypeIndex.UInt32 : TypeIndex.UInt64;

        public static bool IsIntegral(TypeIndex type)
        {
            return type < TypeIndex.Float;
        }
        public static bool IsUnsigned(TypeIndex type)
        {
            return IsIntegral(type) && (((uint)type & 1) == 1);
        }
        public static bool IsFloatingPoint(TypeIndex type)
        {
            return type == TypeIndex.Float || type == TypeIndex.Double;
        }
        public static bool IsArithmetic(TypeIndex type)
        {
            return type <= TypeIndex.Double;
        }

        private static readonly BaseTypeInfo[] baseTypeInfo =
        [
            new("byte", TypeIndex.Int8, 1, typeof(Int8)),
            new("ubyte", TypeIndex.UInt8, 1, typeof(UInt8)),
            new("short", TypeIndex.Int16, 2, typeof(Int16)),
            new("ushort", TypeIndex.UInt16, 2, typeof(UInt16)),
            new("int", TypeIndex.Int32, 4, typeof(Int32)),
            new("uint", TypeIndex.UInt32, 4, typeof(UInt32)),
            new("long", TypeIndex.Int64, 8, typeof(Int64)),
            new("ulong", TypeIndex.UInt64, 8, typeof(UInt64)),
            new("float", TypeIndex.Float, 4, typeof(Single)),
            new("double", TypeIndex.Double, 8, typeof(Double)),
            new("void*", TypeIndex.VoidPointer, pointerSize, typeof(IntPtr)),
            new("void", TypeIndex.Void, 0, typeof(void)),
        ];

        public static ReadOnlySpan<BaseTypeInfo> BaseTypeInfo => baseTypeInfo;
        public static int BaseTypeCount => baseTypeInfo.Length;

        public static bool IsBaseType(TypeIndex typeIndex)
        {
            return (uint)typeIndex < (uint)baseTypeInfo.Length;
        }
        public static BaseTypeInfo GetBaseTypeInfo(TypeIndex typeIndex)
        {
            return baseTypeInfo[(int)typeIndex];
        }


        public static bool ImplicitConversionAllowed(TypeIndex destination, TypeIndex operand)
        {
            // Types must be pointer or arithmetic
            if (destination > TypeIndex.VoidPointer || operand > TypeIndex.VoidPointer)
                return false;

            // Same types
            if (destination == operand)
                return true;

            // No pointer conversions
            if (destination == TypeIndex.VoidPointer)
                return operand == TypeIndex.VoidPointer;

            // Upcast to double
            if (destination == TypeIndex.Double)
                return operand <= TypeIndex.Double;

            // Upcast to float
            if (destination == TypeIndex.Float)
                return operand <= TypeIndex.Float;

            // Upcast to same signed type
            if (IsUnsigned(destination))
                return IsUnsigned(operand) && operand <= destination;

            // Upcast to bigger int type
            return operand <= destination;
        }
        public static bool ExplicitConversionAllowed(TypeIndex destination, TypeIndex operand)
        {
            // Types must be pointer or arithmetic
            if (destination > TypeIndex.VoidPointer || operand > TypeIndex.VoidPointer)
                return false;

            // No same types
            return destination != operand;
        }
        public static bool ComparisonConversionAllowed(TypeIndex lhs, TypeIndex rhs, out TypeIndex upcast)
        {
            upcast = lhs;

            // Types must be arithmetic
            if (lhs >= TypeIndex.VoidPointer || rhs >= TypeIndex.VoidPointer) return false;

            if (lhs != rhs)
            {
                bool sameSign = IsUnsigned(lhs) == IsUnsigned(rhs);
                if (lhs == TypeIndex.Double || rhs == TypeIndex.Double)
                    upcast = TypeIndex.Double;
                else if (lhs == TypeIndex.Float || rhs == TypeIndex.Float)
                    upcast = TypeIndex.Float;
                else if (lhs <= TypeIndex.Int32 && rhs <= TypeIndex.Int32)
                    upcast = TypeIndex.Int32;
                else if (lhs <= TypeIndex.UInt32 && rhs <= TypeIndex.UInt32 && sameSign)
                    upcast = TypeIndex.UInt32;
                else if (lhs <= TypeIndex.Int64 && rhs <= TypeIndex.Int64)
                    upcast = TypeIndex.Int64;
                else if (sameSign)
                    upcast = (TypeIndex)Math.Max((uint)lhs, (uint)rhs);
                else
                    return false;
            }
            else
            {
                // Minimum of int for comparisons
                upcast = (TypeIndex)Math.Max((uint)upcast, (uint)TypeIndex.Int32);
            }

            return true;
        }
        public static bool ArithmeticAllowed(OpCode op, TypeIndex lhs, TypeIndex rhs)
        {
            // Check arithmetic opcode
            if (op < OpCode.Not || op > OpCode.Or)
                return false;

            if (op == OpCode.Lsh || op == OpCode.Rsh)
            {
                // Special shift rules
                return IsIntegral(lhs) && IsIntegral(rhs);
            }

            if (!ImplicitConversionAllowed(lhs, rhs))
                return false;

            // No bitwise on floats
            if ((op == OpCode.Not || (op >= OpCode.And && op <= OpCode.Or)) && (!IsIntegral(lhs) || !IsIntegral(rhs)))
                return false;

            // No negate on unsigned types
            if (op == OpCode.Neg && IsUnsigned(lhs))
                return false;

            // No unary from different types
            if (lhs != rhs && op >= OpCode.Not && op <= OpCode.Neg)
                return false;

            return true;
        }
        public static bool ComparisonAllowed(OpCode op, TypeIndex lhs, TypeIndex rhs, out TypeIndex upcast)
        {
            upcast = lhs;

            // Check comparison opcode
            if (op < OpCode.Ceq || op > OpCode.Cnz)
                return false;

            // Check valid comparison
            if (!ComparisonConversionAllowed(lhs, rhs, out upcast))
                return false;

            // No zero cmp for unequal types
            if (lhs != rhs && op >= OpCode.Cze && op <= OpCode.Cnz)
                return false;

            return true;
        }
    }
}