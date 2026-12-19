using System;
using System.IO;

namespace PropaneDotNet.Core
{
    public sealed class PropaneAssembly
    {
        internal PropaneAssembly(byte[] data)
        {
            this.data = data;
        }

        private readonly byte[] data;

        public ReadOnlySpan<byte> GetData() => data;


        public static PropaneAssembly LoadFromMemory(ReadOnlySpan<byte> data)
        {
            AssemblyData.ValidateData(data);

            return new(data.ToArray());
        }
        public static PropaneAssembly LoadFromFile(string filePath)
        {
            return LoadFromMemory(File.ReadAllBytes(filePath));
        }
    }
}