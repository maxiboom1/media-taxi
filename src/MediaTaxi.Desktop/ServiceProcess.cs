using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32.SafeHandles;

namespace MediaTaxi.Desktop;

internal static class ServiceProcess
{
    public static bool WaitForExit(int processId,TimeSpan timeout)
    {
        var timer=Stopwatch.StartNew();
        do
        {
            var processes=Process.GetProcesses();
            try { if(!processes.Any(p=>p.Id==processId)) return true; }
            finally { foreach(var process in processes) process.Dispose(); }
            Thread.Sleep(100);
        } while(timer.Elapsed<timeout);
        return false;
    }
    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ServiceHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenSCManager(string? machine, string? database, int access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenService(ServiceHandle manager, string name, int access);
    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Type, State, Accepted, Win32Exit, ServiceExit, Checkpoint, WaitHint, ProcessId, Flags;
    }
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(ServiceHandle service, int infoLevel, out Status status, int length, out int needed);

    public static Process? Find(ServiceController service)
    {
        // ServiceController.ServiceHandle requests ALL_ACCESS. The operator intentionally
        // receives only query/start/stop, so open a query-only native handle instead.
        using var manager = OpenSCManager(null, null, 1);
        if (manager.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        using var handle = OpenService(manager, service.ServiceName, 4);
        if (handle.IsInvalid || !QueryServiceStatusEx(handle, 0, out var status, Marshal.SizeOf<Status>(), out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (status.ProcessId == 0) return null;
        try { return Process.GetProcessById(checked((int)status.ProcessId)); }
        catch (ArgumentException) { return null; }
    }
}
