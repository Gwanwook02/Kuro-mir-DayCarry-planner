using System.Security.AccessControl;
using System.Security.Principal;

namespace PlannerQa;

internal static class SecurityChecks
{
    internal static bool Restricted(string path)
    {
        var acl = new FileInfo(path).GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        var allowed = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Allow)
            .Select(r => r.IdentityReference.Value).ToHashSet();
        return acl.AreAccessRulesProtected && allowed.SetEquals([identity.User!.Value, "S-1-5-18"]);
    }

    public static void Run(Case c)
    {
        var dir = Path.GetDirectoryName(c.StorePath)!;
        var archive = new BackupArchive(dir);
        using var store = new PlannerStore(dir);
        var old = c.StorePath + ".tmp";
        File.WriteAllText(old, "unrelated");
        store.Update(d => d with { Ideas = [new Idea(Guid.NewGuid(), "기록", "테스트")] });
        c.Check(File.Exists(old) && File.ReadAllText(old) == "unrelated", "Save never overwrites a pre-existing temporary file");
        c.Check(Restricted(c.StorePath), "New planner file has a protected user and SYSTEM ACL");
        var saved = File.ReadAllBytes(c.StorePath);
        try
        {
            PrivateFiles.Write(c.StorePath, file =>
            {
                file.WriteByte(0);
                throw new IOException("Interrupted");
            }, overwrite: true);
        }
        catch (IOException) { }
        c.Check(File.ReadAllBytes(c.StorePath).SequenceEqual(saved) &&
            !Directory.EnumerateFiles(dir, "planner.json.*.tmp").Any(), "Interrupted writes preserve the original and clean up");
        var plain = archive.Create(store.Data, "수동");
        c.Check(Restricted(plain.Path), "New local backup uses private file permissions");
        var secret = new SecretStore(dir);
        var legacy = new SyncPreferences { BackupDrive = "previous" };
        secret.Write("sync-settings-v1", legacy);
        c.Check(Restricted(Directory.GetFiles(Path.Combine(dir, "Private")).Single()), "Credential container has private file permissions");
        using var service = new SyncService(store, () => false);
        c.Check(service.Settings.BackupDrive == null && service.Settings.PendingCopies.Length == 0 && service.Attention,
            "Legacy plaintext upload settings are suspended with notice");
        c.Check(secret.Read<SyncPreferences>("sync-settings-v1") is { BackupDrive: null, PendingCopies.Length: 0, History.Length: > 0 },
            "Suspension and notification survive restart");
        var target = Directory.CreateDirectory(Path.Combine(c.Folder, "private copy")).FullName;
        service.Configure(service.Settings with { BackupFolder = target, Password = "  " });
        c.Check(service.Settings.BackupFolder == null, "Blank passwords cannot enable folder copies");
        var password = Guid.NewGuid().ToString("N");
        var queue = new SyncPreferences { Password = password, BackupFolder = target, PendingCopies = ["old.daycarry"] };
        c.Check(!queue.ToString().Contains(password), "Sync settings do not print the backup password");
        secret.Write("sync-settings-v1", queue);
        using var reopened = new SyncService(store, () => false);
        reopened.Configure(reopened.Settings with { Password = password + "x" });
        c.Check(reopened.Settings.PendingCopies.Length == 0, "Changing the password drops pending copies");
        reopened.Configure(reopened.Settings with { Password = null });
        c.Check(reopened.Settings.BackupFolder == null, "Removing encryption disables folder copies");
        c.Check(archive.Read(plain.Path).Ideas.Single().Title == "기록", "Legacy plaintext restore remains available");

        var sample = Path.Combine(dir, "ambiguous.json");
        File.WriteAllText(sample, """{"Version":1,"Ideas":[{"Id":"bac94b36-3a30-41c4-a436-e63dee6ea32f","Title":"A","Title":"B","Body":""}]}""");
        try { archive.Read(sample); c.Check(false, "Reject duplicate nested keys"); }
        catch (InvalidDataException) { c.Check(true, "Reject duplicate nested keys"); }
    }
}
