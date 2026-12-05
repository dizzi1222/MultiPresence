using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MultiPresence.Platform;

namespace MultiPresence.Platform
{
    /// <summary>Reading another process with process_vm_readv, which needs no root with ptrace_scope 0.</summary>
    internal static unsafe partial class ProcessMemory
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct IoVector
        {
            public void* Base;
            public nuint Length;
        }

        [LibraryImport("libc.so.6", EntryPoint = "process_vm_readv", SetLastError = true)]
        private static partial nint ProcessVmReadv(
            int pid, IoVector* local, nuint localCount, IoVector* remote, nuint remoteCount, nuint flags);

        /// <summary>Bytes read, or -1 with errno as the last P/Invoke error.</summary>
        public static nint Read(int pid, ulong address, void* buffer, nuint length)
        {
            var local = new IoVector { Base = buffer, Length = length };
            var remote = new IoVector { Base = (void*)address, Length = length };
            return ProcessVmReadv(pid, &local, 1, &remote, 1, 0);
        }

        public static bool TryRead(int pid, ulong address, Span<byte> destination)
        {
            fixed (byte* buffer = destination)
            {
                return Read(pid, address, buffer, (nuint)destination.Length) == destination.Length;
            }
        }

        /// <summary>SizeOfImage of the PE image loaded at an address, or null if there is none.</summary>
        public static int? TryReadImageSize(int pid, ulong imageBase)
        {
            Span<byte> header = stackalloc byte[0x40];
            if (!TryRead(pid, imageBase, header) || header[0] != 'M' || header[1] != 'Z')
            {
                return null;
            }

            var peOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[0x3C..]);
            Span<byte> value = stackalloc byte[4];
            if (peOffset > 0x10000 || !TryRead(pid, imageBase + peOffset + 0x50, value))
            {
                return null;
            }

            var size = BinaryPrimitives.ReadUInt32LittleEndian(value);
            return size is > 0 and <= int.MaxValue ? (int)size : null;
        }
    }
}

namespace MultiPresence
{
    /// <summary>
    /// The five kernel32 calls Hypervisor.cs makes, answered from Linux. Read-only: asking to
    /// open a process for writing fails, so Hypervisor falls back to a read-only session.
    /// </summary>
    internal static class NativeMethods
    {
        private const int ErrorNotPermitted = 1;
        private const int ErrorNoSuchProcess = 3;
        private const ulong KernelSpace = 0x8000_0000_0000;

        private static readonly ConditionalWeakTable<SafeProcessHandle, List<(ulong Start, ulong End, MemoryProtection Protect)>> Layouts = new();

        internal static SafeProcessHandle OpenProcess(ProcessAccess desiredAccess, bool inheritHandle, int processId)
        {
            const ProcessAccess writing = ProcessAccess.VirtualMemoryWrite | ProcessAccess.VirtualMemoryOperation;
            var error = (desiredAccess & writing) != 0
                ? ErrorNotPermitted
                : File.Exists($"/proc/{processId}/maps") ? 0 : ErrorNoSuchProcess;
            Marshal.SetLastPInvokeError(error);
            return new SafeProcessHandle(error == 0 ? processId : IntPtr.Zero, ownsHandle: false);
        }

        internal static unsafe bool ReadProcessMemory(
            SafeProcessHandle process, IntPtr baseAddress, void* buffer, nuint size, out nuint bytesRead)
        {
            var result = ProcessMemory.Read(PidOf(process), unchecked((ulong)baseAddress.ToInt64()), buffer, size);
            bytesRead = result > 0 ? (nuint)result : 0;
            return bytesRead == size;
        }

        internal static unsafe bool WriteProcessMemory(
            SafeProcessHandle process, IntPtr baseAddress, void* buffer, nuint size, out nuint bytesWritten)
        {
            bytesWritten = 0;
            Marshal.SetLastPInvokeError(ErrorNotPermitted);
            return false;
        }

        internal static bool VirtualProtectEx(
            SafeProcessHandle process, IntPtr address, nuint size, MemoryProtection newProtection, out MemoryProtection oldProtection)
        {
            oldProtection = MemoryProtection.NoAccess;
            Marshal.SetLastPInvokeError(ErrorNotPermitted);
            return false;
        }

        /// <summary>
        /// The region containing an address, as signature scans walk them from zero. Gaps are
        /// reported as free memory and adjacent readable mappings as one region, so a pattern
        /// split between two of them is still found.
        /// </summary>
        internal static nuint VirtualQueryEx(
            SafeProcessHandle process, IntPtr address, out MemoryBasicInformation information, nuint informationLength)
        {
            information = default;
            var query = unchecked((ulong)address.ToInt64());
            if (query == 0 || !Layouts.TryGetValue(process, out var layout))
            {
                layout = LayoutOf(PidOf(process));
                Layouts.AddOrUpdate(process, layout);
            }

            var low = 0;
            var high = layout.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (layout[middle].End > query)
                {
                    high = middle;
                }
                else
                {
                    low = middle + 1;
                }
            }

            if (low == layout.Count)
            {
                return 0;
            }

            var region = layout[low];
            var free = query < region.Start;
            var start = query & ~0xFFFUL;
            information.BaseAddress = unchecked((IntPtr)(long)start);
            information.RegionSize = (UIntPtr)((free ? region.Start : region.End) - start);
            information.State = free ? 0 : MemoryState.Commit;
            information.Protect = free ? MemoryProtection.NoAccess : region.Protect;
            return (nuint)Marshal.SizeOf<MemoryBasicInformation>();
        }

        private static List<(ulong Start, ulong End, MemoryProtection Protect)> LayoutOf(int pid)
        {
            var layout = new List<(ulong Start, ulong End, MemoryProtection Protect)>();
            foreach (var region in ProcFs.Maps(pid))
            {
                if (region.Start >= KernelSpace || region.Path.StartsWith("[vvar", StringComparison.Ordinal))
                {
                    continue;
                }

                var protect = region.Readable ? MemoryProtection.ReadOnly : MemoryProtection.NoAccess;
                if (layout.Count > 0 && layout[^1].End == region.Start && layout[^1].Protect == protect)
                {
                    layout[^1] = (layout[^1].Start, region.End, protect);
                }
                else
                {
                    layout.Add((region.Start, region.End, protect));
                }
            }

            return layout;
        }

        private static int PidOf(SafeProcessHandle process) => checked((int)process.DangerousGetHandle());
    }
}
