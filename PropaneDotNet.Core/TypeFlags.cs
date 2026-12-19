using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Core
{
    [Flags]
    public enum TypeFlags : uint
    {
        None = 0,

        IsExternal = 1 << 0,

        IsPointerType = 1 << 8,
        IsArrayType = 1 << 9,
        IsSignatureType = 1 << 10,
        IsGeneratedType = (IsPointerType | IsArrayType | IsSignatureType),

        Pack1 = 1 << 12,
        Pack2 = 1 << 13,
        Pack4 = 1 << 14,
        Pack8 = 1 << 15,

        IsConstant = 1 << 16,
    }

    [Flags]
    internal enum ExtendedTypeFlags : uint
    {
        None = 0,

        IsDefined = 1 << 24,
        IsResolving = 1 << 25,
        IsResolved = 1 << 26,
        IsImport = 1 << 27,
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal readonly struct TypeFlagsMask
    {
        public const int PackFlagOffset = 12;

        public TypeFlagsMask(TypeFlags typeFlags)
        {
            value = (uint)typeFlags;
        }
        public TypeFlagsMask(ExtendedTypeFlags extendedTypeFlags)
        {
            value = (uint)extendedTypeFlags;
        }
        private TypeFlagsMask(uint value)
        {
            this.value = value;
        }

        public static implicit operator TypeFlagsMask(TypeFlags typeFlags) => new(typeFlags);
        public static implicit operator TypeFlagsMask(ExtendedTypeFlags typeFlags) => new((TypeFlags)typeFlags);
        public static implicit operator TypeFlags(TypeFlagsMask typeFlagsMask) => (TypeFlags)typeFlagsMask.value;

        public static TypeFlagsMask operator &(TypeFlagsMask lhs, TypeFlagsMask rhs) => new(lhs.value & rhs.value);
        public static TypeFlagsMask operator &(TypeFlagsMask lhs, TypeFlags rhs) => new(lhs.value & (uint)rhs);
        public static TypeFlagsMask operator &(TypeFlagsMask lhs, ExtendedTypeFlags rhs) => new(lhs.value & (uint)rhs);
        public static TypeFlagsMask operator |(TypeFlagsMask lhs, TypeFlagsMask rhs) => new(lhs.value | rhs.value);
        public static TypeFlagsMask operator |(TypeFlagsMask lhs, TypeFlags rhs) => new(lhs.value | (uint)rhs);
        public static TypeFlagsMask operator |(TypeFlagsMask lhs, ExtendedTypeFlags rhs) => new(lhs.value | (uint)rhs);

        public static bool operator ==(TypeFlagsMask lhs, TypeFlagsMask rhs) => lhs.value == rhs.value;
        public static bool operator !=(TypeFlagsMask lhs, TypeFlagsMask rhs) => lhs.value != rhs.value;

        public bool IsExternal => (this & TypeFlags.IsExternal) != TypeFlags.None;

        public bool IsPointerType => (this & TypeFlags.IsPointerType) != TypeFlags.None;
        public bool IsArrayType => (this & TypeFlags.IsArrayType) != TypeFlags.None;
        public bool IsSignatureType => (this & TypeFlags.IsSignatureType) != TypeFlags.None;
        public bool IsGeneratedType => (this & TypeFlags.IsGeneratedType) != TypeFlags.None;

        public uint Packing => (value >> PackFlagOffset) & 0xF;

        public bool IsConstant => (this & TypeFlags.IsConstant) != TypeFlags.None;

        internal bool IsDefined => (this & (TypeFlags)ExtendedTypeFlags.IsDefined) != TypeFlags.None;
        internal bool IsResolving => (this & (TypeFlags)ExtendedTypeFlags.IsResolving) != TypeFlags.None;
        internal bool IsResolved => (this & (TypeFlags)ExtendedTypeFlags.IsResolved) != TypeFlags.None;
        internal bool IsImport => (this & (TypeFlags)ExtendedTypeFlags.IsImport) != TypeFlags.None;

        public TypeFlagsMask Unresolved => (ExtendedTypeFlags)value & ~(ExtendedTypeFlags.IsResolving | ExtendedTypeFlags.IsResolved);

        private readonly uint value;

        public bool Equals(TypeFlagsMask other) => value == other.value;
        public override bool Equals([NotNullWhen(true)] object? obj) => obj is TypeFlagsMask other && Equals(other);
        public override int GetHashCode() => value.GetHashCode();
    }
}