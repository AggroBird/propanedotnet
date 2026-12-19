
using System;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Runtime
{
    internal sealed class HostAllocatorMacOS : HostAllocator
    {
        private const int PROT_READ = 0x1;
        private const int PROT_WRITE = 0x2;
        private const int MAP_ANONYMOUS = 0x1000;
        private const int MAP_PRIVATE = 0x0002;
        private const IntPtr MAP_FAILED = -1;

        [DllImport("libSystem.dylib", SetLastError = true)]
        private static extern IntPtr mmap(IntPtr addr, nuint len, int prot, int flags, int fildes, long offset);
        [DllImport("libSystem.dylib", SetLastError = true)]
        private static extern int mprotect(IntPtr addr, nuint len, int prot);
        [DllImport("libSystem.dylib", SetLastError = true)]
        private static extern int munmap(IntPtr addr, nuint len);

        public override HostMemory Allocate(nuint size)
        {
            if (size == 0)
            {
                throw new ArgumentException("Size cannot be zero");
            }
            if (size > int.MaxValue)
            {
                throw new ArgumentException("Size exceeds supported maximum");
            }

            IntPtr memory = mmap(IntPtr.Zero, size, PROT_READ | PROT_WRITE, MAP_ANONYMOUS | MAP_PRIVATE, -1, 0);
            if (memory == MAP_FAILED)
            {
                throw new InvalidOperationException($"Failed to allocate host memory (Error code: {Marshal.GetLastPInvokeError()})");
            }
            return new(memory, size);
        }
        public override void Protect(HostMemory memory)
        {
            if (!memory)
            {
                throw new ArgumentException("Invalid memory provided");
            }

            if (mprotect(memory.address, memory.size, PROT_READ) != 0)
            {
                throw new InvalidOperationException($"Failed to mark host memory as protected (Error code: {Marshal.GetLastPInvokeError()})");
            }
        }
        public override void Free(HostMemory memory)
        {
            if (!memory)
            {
                throw new ArgumentException("Invalid memory provided");
            }

            if (munmap(memory.address, memory.size) != 0)
            {
                throw new InvalidOperationException($"Failed to release host memory (Error code: {Marshal.GetLastPInvokeError()})");
            }
        }
    }
}