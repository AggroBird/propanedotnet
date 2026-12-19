using System;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Runtime
{
    internal sealed class HostAllocatorWin : HostAllocator
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_INFO
        {
            public ushort wProcessorArchitecture;
            public ushort wReserved;
            public uint dwPageSize;
            public IntPtr lpMinimumApplicationAddress;
            public IntPtr lpMaximumApplicationAddress;
            public IntPtr dwActiveProcessorMask;
            public uint dwNumberOfProcessors;
            public uint dwProcessorType;
            public uint dwAllocationGranularity;
            public ushort wProcessorLevel;
            public ushort wProcessorRevision;
        }

        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READONLY = 0x02;
        private const uint PAGE_READWRITE = 0x04;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void GetSystemInfo(out SYSTEM_INFO lpSystemInfo);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFree(IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtect(IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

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

            SYSTEM_INFO sysInfo;
            GetSystemInfo(out sysInfo);
            if (sysInfo.dwPageSize == 0)
            {
                throw new InvalidOperationException("Failed to get page size");
            }
            size = ((size + (sysInfo.dwPageSize - 1)) / sysInfo.dwPageSize) * sysInfo.dwPageSize;
            IntPtr memory = VirtualAlloc(0, size, MEM_COMMIT, PAGE_READWRITE);
            if (memory == IntPtr.Zero)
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

            if (!VirtualProtect(memory.address, memory.size, PAGE_READONLY, out uint lpflOldProtect))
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

            if (!VirtualFree(memory.address, 0, MEM_RELEASE))
            {
                throw new InvalidOperationException($"Failed to release host memory (Error code: {Marshal.GetLastPInvokeError()})");
            }
        }
    }
}