using System;
using System.IO;

namespace PropaneDotNet.Toolchain
{
    public static class PropaneTextFormat
    {
        public static PropaneIntermediate Parse(ReadOnlySpan<char> text, ReadOnlySpan<PropaneIntermediate> import = default)
        {
            return new PTFParser(text, import).Finalize();
        }
        public static PropaneIntermediate Parse(ReadOnlySpan<char> text, params PropaneIntermediate[] import)
        {
            return new PTFParser(text, import).Finalize();
        }

        public static void Export(PropaneIntermediate intermediate, Stream output)
        {
            using (PTFExporter exporter = new(intermediate, output))
            {

            }
        }
    }
}