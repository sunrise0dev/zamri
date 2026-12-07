using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Zamri
{
    /// <summary>Вызовы Windows API: список процессов, пауза и продолжение, маршрут в интернет.</summary>
    internal static class Native
    {
        public struct ProcInfo
        {
            public int Pid;
            public int ParentPid;
            public string Path;      // null, если путь недоступен (системные процессы)
            public long Created;     // время запуска (FILETIME), защищает от повторно использованных PID
        }

        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint PROCESS_SUSPEND_RESUME = 0x0800;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW", SetLastError = true)]
        private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW", SetLastError = true)]
        private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(IntPtr hProcess, out long creation, out long exit, out long kernel, out long user);

        [DllImport("ntdll.dll")]
        private static extern int NtSuspendProcess(IntPtr processHandle);

        [DllImport("ntdll.dll")]
        private static extern int NtResumeProcess(IntPtr processHandle);

        [DllImport("iphlpapi.dll")]
        private static extern int GetBestInterface(uint dwDestAddr, out uint pdwBestIfIndex);

        /// <summary>Все процессы с родителем, путём и временем запуска.</summary>
        public static List<ProcInfo> Snapshot()
        {
            var result = new List<ProcInfo>();
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == INVALID_HANDLE_VALUE || snap == IntPtr.Zero) return result;
            try
            {
                var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                if (!Process32First(snap, ref entry)) return result;
                do
                {
                    int pid = (int)entry.th32ProcessID;
                    if (pid <= 4) continue;   // Idle и System
                    var info = new ProcInfo { Pid = pid, ParentPid = (int)entry.th32ParentProcessID };
                    IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                    if (h != IntPtr.Zero)
                    {
                        var sb = new StringBuilder(1024);
                        int size = sb.Capacity;
                        if (QueryFullProcessImageName(h, 0, sb, ref size)) info.Path = sb.ToString(0, size);
                        if (GetProcessTimes(h, out long created, out _, out _, out _)) info.Created = created;
                        CloseHandle(h);
                    }
                    result.Add(info);
                } while (Process32Next(snap, ref entry));
            }
            finally
            {
                CloseHandle(snap);
            }
            return result;
        }

        /// <summary>Время запуска процесса или 0, если процесса уже нет.</summary>
        public static long CreationTime(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return 0;
            try { return GetProcessTimes(h, out long c, out _, out _, out _) ? c : 0; }
            finally { CloseHandle(h); }
        }

        public static bool Suspend(int pid) => SuspendResume(pid, true);
        public static bool Resume(int pid) => SuspendResume(pid, false);

        private static bool SuspendResume(int pid, bool suspend)
        {
            IntPtr h = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (h == IntPtr.Zero) return false;   // например, процесс запущен от администратора
            try { return (suspend ? NtSuspendProcess(h) : NtResumeProcess(h)) == 0; }
            finally { CloseHandle(h); }
        }

        /// <summary>Номер сетевого интерфейса, через который идёт трафик к адресу 1.1.1.1.</summary>
        public static int BestInterfaceIndex()
        {
            byte[] bytes = { 1, 1, 1, 1 };
            uint dest = BitConverter.ToUInt32(bytes, 0);
            return GetBestInterface(dest, out uint index) == 0 ? (int)index : -1;
        }
    }
}
