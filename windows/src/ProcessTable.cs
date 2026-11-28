using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LoadWatch
{
    // SystemProcessInformation is one system-wide snapshot, including protected service CPU times.
    // Keep the documented managed collector as a fallback if this NT interface is unavailable.
    sealed class ProcessTable : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct UnicodeString { public ushort Length, Maximum; public IntPtr Buffer; }

        // Prefix of SYSTEM_PROCESS_INFORMATION, through WorkingSetSize. Pointer-sized fields
        // preserve the ABI on x86, x64 and ARM64. Walk by NextEntryOffset, not struct size.
        [StructLayout(LayoutKind.Sequential)]
        struct Entry
        {
            public uint Next, Threads;
            public long PrivateWorkingSet;
            public uint HardFaults, PeakThreads;
            public ulong Cycles;
            public long Created, User, Kernel;
            public UnicodeString Image;
            public int BasePriority;
            public IntPtr Pid, Parent;
            public uint Handles, Session;
            public UIntPtr Key, PeakVirtual, Virtual;
            public uint Faults;
            public UIntPtr PeakWorkingSet, WorkingSet;
        }

        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int kind, IntPtr buffer, int size, out int used);

        internal struct Row
        {
            internal int Pid;
            internal long Start, Cpu, Memory;
            internal string Name;
        }

        IntPtr buffer;
        int capacity;
        static readonly int Prefix = Marshal.SizeOf(typeof(Entry));
        bool native = true;
        internal string Source { get { return native ? "system-process-table" : "process-handles"; } }

        internal List<Row> Read()
        {
            if (native)
            {
                try
                {
                    var rows = ReadSystemTable();
                    if (rows != null) return rows;
                }
                catch (EntryPointNotFoundException) { }
                catch (DllNotFoundException) { }
                native = false;
            }
            var fallback = new List<Row>();
            foreach (var process in Process.GetProcesses())
            using (process)
            {
                if (process.Id == 0) continue;
                try
                {
                    var r = new Row { Pid = process.Id, Name = process.ProcessName, Memory = process.WorkingSet64 };
                    try { r.Start = process.StartTime.ToFileTimeUtc(); r.Cpu = process.TotalProcessorTime.Ticks; }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                    fallback.Add(r);
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            return fallback;
        }

        List<Row> ReadSystemTable()
        {
            int needed = 0;
            while (true)
            {
                if (buffer == IntPtr.Zero || needed > capacity)
                {
                    long next = Math.Max(1024 * 1024L, needed + 128 * 1024L);
                    if (next > 128 * 1024 * 1024) return null;
                    Dispose();
                    capacity = (int)next;
                    buffer = Marshal.AllocHGlobal(capacity);
                }
                int status = NtQuerySystemInformation(5, buffer, capacity, out needed);
                if (status == 0) break;
                if (status != unchecked((int)0xc0000004)) return null; // STATUS_INFO_LENGTH_MISMATCH
                if (needed <= capacity) needed = capacity * 2;
            }

            var rows = new List<Row>();
            long begin = buffer.ToInt64();
            for (int offset = 0; offset <= needed - Prefix; )
            {
                var entry = (Entry)Marshal.PtrToStructure(IntPtr.Add(buffer, offset), typeof(Entry));
                if (entry.Pid != IntPtr.Zero)
                {
                    long nameOffset = entry.Image.Buffer.ToInt64() - begin;
                    if (entry.Image.Length % 2 != 0 || (entry.Image.Length > 0 && (nameOffset < 0 || nameOffset > needed - entry.Image.Length)))
                        return null;
                    string name = entry.Image.Length == 0 ? "PID " + entry.Pid.ToInt64() :
                        Marshal.PtrToStringUni(entry.Image.Buffer, entry.Image.Length / 2);
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                    rows.Add(new Row { Pid = entry.Pid.ToInt32(), Name = name, Start = entry.Created,
                        Cpu = entry.Kernel + entry.User, Memory = (long)entry.WorkingSet.ToUInt64() });
                }
                if (entry.Next == 0) return rows;
                if (entry.Next < Prefix || entry.Next > needed - offset) return null;
                offset += (int)entry.Next;
            }
            return null;
        }

        public void Dispose()
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            buffer = IntPtr.Zero;
        }
    }
}
