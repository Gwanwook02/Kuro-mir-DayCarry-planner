using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace PlannerQa;

internal sealed partial class PrivateDesktop : IDisposable
{
    public string Name { get; } = "PlannerQA_" + Guid.NewGuid().ToString("N");
    private readonly IntPtr handle;

    public PrivateDesktop()
    {
        // Read/write this desktop's windows and menus. There is no switch-desktop access.
        handle = CreateDesktopW(Name, null, IntPtr.Zero, 0, 0xC7, IntPtr.Zero);
        if (handle == IntPtr.Zero) throw NativeError("CreateDesktop");
    }

    public static void VerifyChild(string expected)
    {
        var name = new StringBuilder(256);
        if (!GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), 2, name, name.Capacity * 2, out _))
            throw NativeError("Read worker desktop name");
        if (!expected.StartsWith("PlannerQA_", StringComparison.Ordinal) || name.ToString() != expected)
            throw new InvalidOperationException("The worker must run on the suite's private desktop.");
    }

    public int Run(string scenario)
    {
        var exe = Environment.ProcessPath!;
        var command = new StringBuilder($"\"{exe}\" --case {scenario} {Name}");
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = Name };
        if (!CreateProcessW(exe, command, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero,
                AppContext.BaseDirectory, ref startup, out var child)) throw NativeError("Start isolated worker");
        try
        {
            var status = WaitForSingleObject(child.Process, 40_000);
            if (status == 0x102)
            {
                if (!TerminateProcess(child.Process, 124)) throw NativeError("Stop timed-out QA worker");
                WaitForSingleObject(child.Process, 5000);
                return 124;
            }
            if (status != 0 || !GetExitCodeProcess(child.Process, out var code)) throw NativeError("Wait for worker");
            return (int)code;
        }
        finally { CloseHandle(child.Thread); CloseHandle(child.Process); }
    }

    public void Dispose() => CloseDesktop(handle);
    private static Exception NativeError(string op) => new Win32Exception(Marshal.GetLastWin32Error(), op + " failed");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public short ShowWindow, ReservedCount;
        public IntPtr ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr CreateDesktopW(string name, string? device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32", SetLastError = true)] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32", SetLastError = true)] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(IntPtr value, int index, StringBuilder buffer, int size, out int needed);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processSecurity,
        IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInfo result);
    [DllImport("kernel32", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr process, uint ms);
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32", SetLastError = true)] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr value);
}
