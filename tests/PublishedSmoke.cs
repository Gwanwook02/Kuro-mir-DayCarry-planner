using System.Runtime.InteropServices;
using System.Text;

namespace PlannerQa;

internal sealed partial class PrivateDesktop
{
    // Exercise a copied release on the unshown desktop. Use only a fresh fixture directory.
    public static int SmokeTest(DirectoryInfo run)
    {
        using var log = new StreamWriter(Path.Combine(run.FullName,"published.txt")) { AutoFlush = true };
        void Check(bool ok, string name)
        {
            var message = (ok ? "PASS " : "FAIL ") + name;
            log.WriteLine(message);
            Console.WriteLine(message);
            if (!ok) throw new InvalidOperationException(name);
        }
        try
        {
            var release = Environment.GetEnvironmentVariable("DAYCARRY_QA_PUBLISH") ??
                Path.Combine(run.Parent!.Parent!.Parent!.FullName, "Planner","bin","Release","net10.0-windows","publish-folder-backup");
            var copy = Path.Combine(run.FullName, "배포본 검사");
            foreach (var file in Directory.EnumerateFiles(release,"*",SearchOption.AllDirectories))
            {
                var target = Path.Combine(copy,Path.GetRelativePath(release,file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file,target);
            }
            var exe = Path.Combine(copy,"MySchedule.exe");
            Check(File.Exists(exe) && File.Exists(Path.Combine(copy,"coreclr.dll")), "Copied package includes executable and runtime");
            var dir = Path.Combine(run.FullName, "임시 기록");
            var archive = new BackupArchive(dir);
            var destination = Directory.CreateDirectory(Path.Combine(run.FullName, "선택 폴더")).FullName;
            var password = Guid.NewGuid().ToString("N");
            using (var store = new PlannerStore(dir))
            {
                store.Update(d=>d.Put(new Idea(Guid.NewGuid(),"재시작 검사","유지")));
                new SecretStore(dir).Write("sync-settings-v1", new SyncPreferences
                {
                    BackupFolder = destination, Password = password
                });
            }
            var path = Path.Combine(dir,"planner.json");
            var before = File.ReadAllBytes(path);
            using var desktop = new PrivateDesktop();
            desktop.Launch(exe,dir,window =>
            {
                Check(SpinWait.SpinUntil(()=>archive.List().Count>0,15000), "Published app starts and performs automatic backup");
                var local = archive.List().Single();
                var external = Path.Combine(destination, Path.GetFileName(local.Path));
                Check(SpinWait.SpinUntil(()=>File.Exists(external),15000), "Published app stores automatic copy in the selected folder");
                Check(local.Encrypted && archive.Read(external, password).Ideas.Single().Body=="유지",
                    "Published folder backup can be decrypted and read");
                Thread.Sleep(800);
            },force:true);
            Check(before.SequenceEqual(File.ReadAllBytes(path)), "Forced exit leaves last committed file intact");
            desktop.Launch(exe,dir,window =>
            {
                Thread.Sleep(5000);
                Check(archive.List().Count==1 && Directory.GetFiles(destination, "*.daycarry").Length==1,
                    "Restart does not duplicate unchanged backup");
            });
            using (var check = new PlannerStore(dir))
                Check(check.Data.Ideas.Single().Body=="유지", "Restart and normal close release lock and preserve data");
            File.WriteAllText(path, """{"Version":1,"Journal":null}""");
            desktop.Launch(exe,dir,window =>
            {
                var cls = new StringBuilder(100);
                GetClassNameW(window,cls,cls.Capacity);
                Check(cls.ToString()=="#32770","Invalid data opens a handled warning on isolated desktop");
            },expectedExit:1);
            Check(File.ReadAllText(path)=="""{"Version":1,"Journal":null}""","Failed startup does not overwrite source");
            return 0;
        }
        catch(Exception e) { log.WriteLine(e); Console.WriteLine(e); return 1; }
    }

    private void Launch(string exe,string dir,Action<IntPtr> check,bool force=false,int expectedExit=0)
    {
        var startup = new StartupInfo { Size=Marshal.SizeOf<StartupInfo>(), Desktop=Name };
        var cmd = new StringBuilder($"\"{exe}\" --data-dir \"{dir}\"");
        if (!CreateProcessW(exe,cmd,IntPtr.Zero,IntPtr.Zero,false,0x08000000,IntPtr.Zero,
            Path.GetDirectoryName(exe)!,ref startup,out var child)) throw NativeError("Launch test copy");
        try
        {
            IntPtr window = IntPtr.Zero;
            bool Find()
            {
                if (WaitForSingleObject(child.Process,0)==0) throw new InvalidOperationException("Exited before creating a window");
                EnumDesktopWindows(handle,(hwnd,_)=>{
                    GetWindowThreadProcessId(hwnd,out uint pid);
                    if(pid!=child.ProcessId || !IsWindowVisible(hwnd)) return true;
                    var title=new StringBuilder(128);
                    GetWindowTextW(hwnd,title,title.Capacity);
                    if(title.ToString()!="나만의 일정관리") return true;
                    window=hwnd;
                    return false;
                },IntPtr.Zero);
                return window!=IntPtr.Zero;
            }
            if(!SpinWait.SpinUntil(Find,20000)) throw new TimeoutException("Waiting for DayCarry window");
            check(window);
            if(WaitForSingleObject(child.Process,0)!=0x102) throw new InvalidOperationException("Test app quit unexpectedly");
            if(!force && (!PostMessageW(window,0x10,IntPtr.Zero,IntPtr.Zero) || WaitForSingleObject(child.Process,10000)!=0 ||
                   !GetExitCodeProcess(child.Process,out var code) || code!=expectedExit))
                throw new InvalidOperationException("Unexpected close result");
        }
        finally
        {
            if(WaitForSingleObject(child.Process,0)==0x102)
            {
                TerminateProcess(child.Process,125);
                WaitForSingleObject(child.Process,5000);
            }
            CloseHandle(child.Thread);
            CloseHandle(child.Process);
        }
    }
    private delegate bool WindowCallback(IntPtr window,IntPtr arg);
    [DllImport("user32")] private static extern bool EnumDesktopWindows(IntPtr desktop,WindowCallback callback,IntPtr arg);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int GetWindowTextW(IntPtr window,StringBuilder text,int max);
    [DllImport("user32",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int GetClassNameW(IntPtr window,StringBuilder text,int max);
    [DllImport("user32",ExactSpelling=true)] private static extern bool PostMessageW(IntPtr window,uint msg,IntPtr w,IntPtr l);
}
