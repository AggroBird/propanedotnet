using System;

namespace PropaneDotNet.Runtime
{
    public readonly struct HostMemory(IntPtr address, nuint size)
    {
        public readonly IntPtr address = address;
        public readonly nuint size = size;

        public unsafe Span<byte> AsSpan()
        {
            return new((void*)address, (int)size);
        }

        public static implicit operator bool(HostMemory hostMemory)
        {
            return hostMemory.address != IntPtr.Zero;
        }
    }

    public abstract class HostAllocator
    {
        internal static HostAllocator GetPlatformDefault()
        {
            if (OperatingSystem.IsWindows())
            {
                return new HostAllocatorWin();
            }
            else if (OperatingSystem.IsMacOS())
            {
                return new HostAllocatorMacOS();
            }
            else if (OperatingSystem.IsLinux())
            {
                return new HostAllocatorLinux();
            }
            else
            {
                throw new NotSupportedException("Failed to get default host allocator for platform");
            }
        }

        public abstract HostMemory Allocate(nuint size);
        public abstract void Protect(HostMemory memory);
        public abstract void Free(HostMemory memory);
    }
}