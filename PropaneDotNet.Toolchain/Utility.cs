using PropaneDotNet.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace PropaneDotNet.Toolchain
{
    internal readonly struct IndexType(uint value) : IEquatable<IndexType>, IComparable<IndexType>
    {
        public const uint Invalid = ~0u;

        private readonly uint value = value;

        public static explicit operator int(IndexType indexType) => (int)indexType.value;
        public static implicit operator uint(IndexType indexType) => indexType.value;
        public static explicit operator IndexType(uint value) => new(value);

        public static implicit operator IndexType(IdentifierIndex index) => new((uint)index);
        public static implicit operator IndexType(TypeIndex index) => new((uint)index);
        public static implicit operator IndexType(FunctionIndex index) => new((uint)index);
        public static implicit operator IndexType(SignatureIndex index) => new((uint)index);
        public static implicit operator IndexType(FieldIndex index) => new((uint)index);
        public static implicit operator IndexType(ParameterIndex index) => new((uint)index);
        public static implicit operator IndexType(OffsetIndex index) => new((uint)index);
        public static implicit operator IndexType(GlobalIndex index) => new((uint)index);
        public static implicit operator IndexType(LabelIndex index) => new((uint)index);
        public static implicit operator IndexType(MetaIndex index) => new((uint)index);

        public static explicit operator IdentifierIndex(IndexType index) => (IdentifierIndex)index.value;
        public static explicit operator TypeIndex(IndexType index) => (TypeIndex)index.value;
        public static explicit operator FunctionIndex(IndexType index) => (FunctionIndex)index.value;
        public static explicit operator SignatureIndex(IndexType index) => (SignatureIndex)index.value;
        public static explicit operator FieldIndex(IndexType index) => (FieldIndex)index.value;
        public static explicit operator ParameterIndex(IndexType index) => (ParameterIndex)index.value;
        public static explicit operator OffsetIndex(IndexType index) => (OffsetIndex)index.value;
        public static explicit operator GlobalIndex(IndexType index) => (GlobalIndex)index.value;
        public static explicit operator LabelIndex(IndexType index) => (LabelIndex)index.value;
        public static explicit operator MetaIndex(IndexType index) => (MetaIndex)index.value;

        public override int GetHashCode() => value.GetHashCode();
        public override string ToString() => value.ToString();

        public override bool Equals([NotNullWhen(true)] object? obj)
        {
            return obj is IndexType other && Equals(other);
        }

        public bool Equals(IndexType other)
        {
            return value.Equals(other.value);
        }
        public int CompareTo(IndexType other)
        {
            return value.CompareTo(other.value);
        }
    }

    internal static class Utility
    {
        public const string NullKeyword = "null";
        public const string NaNKeyword = "nan";
        public const string InfKeyword = "inf";
        public const string NegInfKeyword = "-inf";

        public static bool IsDigit(char c)
        {
            return c >= '0' && c <= '9';
        }
        public static bool IsUppercaseHex(char c)
        {
            return c >= 'A' && c <= 'F';
        }
        public static bool IsLowercaseHex(char c)
        {
            return c >= 'a' && c <= 'f';
        }
        public static bool IsHex(char c)
        {
            return IsUppercaseHex(c) || IsLowercaseHex(c);
        }
        public static bool IsBit(char c)
        {
            return c == '0' || c == '1';
        }
        public static bool IsLiteral(char c)
        {
            return IsDigit(c) || c == '-';
        }
        public static bool IsLiteralKeyword(ReadOnlySpan<char> str)
        {
            return str == NullKeyword || str == NaNKeyword || str == InfKeyword || str == NegInfKeyword;
        }
        public static bool IsLiteral(ReadOnlySpan<char> str)
        {
            return str.Length > 0 && (IsLiteral(str[0]) || IsLiteralKeyword(str));
        }
        public static bool IsIdentifier(char c, bool allowNumbers)
        {
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_' || c == '$')
            {
                return true;
            }
            return (allowNumbers && c >= '0' && c <= '9');
        }
        public static bool IsIdentifier(ReadOnlySpan<char> str)
        {
            if (str.Length > 0 && IsIdentifier(str[0], false) && !IsLiteralKeyword(str))
            {
                for (int i = 1; i < str.Length; i++)
                {
                    if (!IsIdentifier(str[i], true))
                    {
                        return false;
                    }
                }
                return true;
            }
            return false;
        }

        public static void ValidateIdentifierName(ReadOnlySpan<char> str)
        {
            if (!IsIdentifier(str))
            {
                throw new FormatException($"'{str}' is not a valid identifier");
            }
        }

        public static Span<T> AsSpan<T>(this List<T> list)
        {
            return CollectionsMarshal.AsSpan(list);
        }
        public static T[] CloneArray<T>(this T[] array)
        {
            return (T[])array.Clone();
        }

        public static void ValidateIndexLimit(IndexType index)
        {
            if (index > Constants.IndexMax)
            {
                throw new OverflowException($"Index exceeds supported maximum ({index}/{Constants.IndexMax})");
            }
        }
        public static bool IsValidIndex<T>(this List<T> list, IndexType index)
        {
            return index < (uint)list.Count;
        }
        public static void ValidateIndex<T>(this List<T> list, IndexType index)
        {
            if (index >= (uint)list.Count)
            {
                throw new IndexOutOfRangeException($"Invalid index provided");
            }
        }
        public static bool IsValidIndex<T>(this Buffer<T> buffer, IndexType index) where T : unmanaged
        {
            return index < (uint)buffer.Length;
        }
        public static void ValidateIndex<T>(this Buffer<T> buffer, IndexType index) where T : unmanaged
        {
            if (index >= (uint)buffer.Length)
            {
                throw new IndexOutOfRangeException($"Invalid index provided");
            }
        }

        public static T Get<T>(this List<T> list, IndexType index)
        {
            return list[(int)index];
        }
        public static ref T GetRef<T>(this List<T> list, IndexType index)
        {
            return ref CollectionsMarshal.AsSpan(list)[(int)index];
        }
        public static T GetSafe<T>(this List<T> list, IndexType index)
        {
            list.ValidateIndex(index);
            return list[(int)index];
        }
        public static ref T GetSafeRef<T>(this List<T> list, IndexType index)
        {
            list.ValidateIndex(index);
            return ref CollectionsMarshal.AsSpan(list)[(int)index];
        }

        public static T Get<T>(this Buffer<T> buffer, IndexType index) where T : unmanaged
        {
            return buffer[(int)index];
        }
        public static ref T GetRef<T>(this Buffer<T> buffer, IndexType index) where T : unmanaged
        {
            return ref buffer.AsSpan()[(int)index];
        }

        public static Value GetSafe<Key, Value>(this Dictionary<Key, Value> dict, Key key) where Key : notnull
        {
            if (!dict.TryGetValue(key, out var value))
            {
                throw new IndexOutOfRangeException($"Invalid index provided");
            }
            return value;
        }

        public static Value GetOrCreate<Key, Value>(this Dictionary<Key, Value> dict, Key key) where Value : new() where Key : notnull
        {
            if (!dict.TryGetValue(key, out var value))
            {
                dict[key] = value = new();
            }
            return value;
        }

        public static void InitializeTranslateBuffer(this Buffer<IndexType> buffer, int length)
        {
            buffer.Length = length;
            buffer.AsSpan().Fill(new(IndexType.Invalid));
        }

        public static bool IsNullConstant(Argument argument)
        {
            return argument.header.Type == ArgumentType.Constant && argument.literal.vptr == 0;
        }

        public static void AppendLine(this StringBuilder stringBuilder, char c)
        {
            stringBuilder.Append(c);
            stringBuilder.AppendLine();
        }
        public static void AppendSingleIndent(this StringBuilder stringBuilder)
        {
            stringBuilder.Append("    ");
        }
        public static void AppendDoubleIndent(this StringBuilder stringBuilder)
        {
            stringBuilder.Append("        ");
        }

        public static ConstantType GetConstantType(TypeIndex typeIndex)
        {
            if (typeIndex == TypeIndex.VoidPointer)
            {
                return ConstantType.Pointer;
            }
            else if (typeIndex < TypeIndex.VoidPointer)
            {
                return (ConstantType)typeIndex;
            }
            else
            {
                throw new ArgumentException("Malformed type index");
            }
        }
    }
}