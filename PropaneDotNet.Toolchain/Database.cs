using PropaneDotNet.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Toolchain
{
    internal struct DatabaseKey
    {
        public DatabaseKey(ReadOnlySpan<char> str)
        {
            offset = new(0, (uint)str.Length);
            hash = string.GetHashCode(str);
        }

        public StringOffset offset;
        public int hash;
        public bool isDatabaseKey;
    }

    internal sealed unsafe class Database<T> : IEqualityComparer<DatabaseKey>
    {
        bool IEqualityComparer<DatabaseKey>.Equals(DatabaseKey x, DatabaseKey y)
        {
            if (x.offset.length == y.offset.length && x.hash == y.hash)
            {
                ReadOnlySpan<char> lhs = x.isDatabaseKey ? GetStringData(x.offset) : new ReadOnlySpan<char>(queryPtr + (int)x.offset.offset, (int)x.offset.length);
                ReadOnlySpan<char> rhs = y.isDatabaseKey ? GetStringData(y.offset) : new ReadOnlySpan<char>(queryPtr + (int)y.offset.offset, (int)y.offset.length);
                return lhs.SequenceEqual(rhs);
            }
            return false;
        }

        int IEqualityComparer<DatabaseKey>.GetHashCode([DisallowNull] DatabaseKey obj)
        {
            return obj.hash;
        }

        public struct Entry(StringOffset offset, IdentifierIndex index)
        {
            public readonly StringOffset offset = offset;
            public readonly IdentifierIndex index = index;
            public T? value;

            public override string ToString()
            {
                return $"{index} => {value}";
            }
        }


        public Database()
        {
            identifierLookup = new(this);
        }
        public Database(Database<T> other)
        {
            identifierLookup = new(other.identifierLookup, this);
            entries = new(other.entries);
            stringData = new(other.stringData);
        }


        private readonly Dictionary<DatabaseKey, IdentifierIndex> identifierLookup;
        private readonly List<Entry> entries = new();
        private readonly StringWriter stringData = new();
        private char* queryPtr;


        public ref Entry GetOrCreateEntry(ReadOnlySpan<char> name)
        {
            return ref GetOrCreateEntry(name, out _);
        }
        public ref Entry GetOrCreateEntry(ReadOnlySpan<char> name, out bool created)
        {
            fixed (char* query = name)
            {
                DatabaseKey key = new(name);
                queryPtr = query;
                if (!identifierLookup.TryGetValue(key, out IdentifierIndex index))
                {
                    Utility.ValidateIdentifierName(name);
                    index = (IdentifierIndex)entries.Count;
                    Utility.ValidateIndexLimit(index);
                    int offset = stringData.Length;
                    stringData.Write(name);
                    key.offset.offset = (uint)offset;
                    key.isDatabaseKey = true;
                    identifierLookup[key] = index;
                    entries.Add(new(key.offset, index));
                    created = true;
                    return ref entries.GetRef(index);
                }
                created = false;
                return ref entries.GetRef(index);
            }
        }

        public ref Entry GetSafeEntryRef(IdentifierIndex identifier)
        {
            return ref entries.GetSafeRef(identifier);
        }

        public bool TryGetEntry(ReadOnlySpan<char> name, out Entry entry)
        {
            fixed (char* query = name)
            {
                DatabaseKey key = new(name);
                queryPtr = query;
                if (identifierLookup.TryGetValue(key, out IdentifierIndex identifier))
                {
                    entry = entries[(int)identifier];
                    return true;
                }
                entry = default;
                return false;
            }
        }
        public bool TryGetEntry(IdentifierIndex identifier, out Entry entry)
        {
            if (entries.IsValidIndex(identifier))
            {
                entry = entries[(int)identifier];
                return true;
            }
            entry = default;
            return false;
        }

        public ReadOnlySpan<char> GetName(IdentifierIndex identifier)
        {
            return GetStringData(entries.GetRef(identifier).offset);
        }
        private ReadOnlySpan<char> GetStringData(StringOffset offset)
        {
            return stringData.AsSpan((int)offset.offset, (int)offset.length);
        }

        public void ValidateIndex(IdentifierIndex identifier) => entries.ValidateIndex(identifier);

        public ReadOnlySpan<Entry> Entries => entries.AsSpan();
        public int Count => entries.Count;
    }
}