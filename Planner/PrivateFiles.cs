using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Planner;

internal static class PrivateFiles
{
    // Set the ACL at creation, before writing even the first byte.
    internal static FileStream Create(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException("Windows 계정을 확인할 수 없습니다.");
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        if (!user.Equals(system))
            acl.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
        var file = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.ReadPermissions,
            FileShare.None, 4096, FileOptions.None, acl);
        try
        {
            if (!file.GetAccessControl().AreAccessRulesProtected)
                throw new UnauthorizedAccessException("Windows 파일 권한을 지원하는 저장 위치를 사용하세요.");
            return file;
        }
        catch
        {
            file.Dispose();
            File.Delete(path);
            throw;
        }
    }

    internal static void Write(string path, Action<FileStream> write, bool overwrite)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var file = Create(temp);
        try
        {
            using (file)
            {
                write(file);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
