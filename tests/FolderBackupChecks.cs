namespace PlannerQa;

internal static class FolderBackupChecks
{
    public static void Run(Case c) => Task.Run(() => Exercise(c)).GetAwaiter().GetResult();

    private static async Task Exercise(Case c)
    {
        var folder = Directory.CreateDirectory(Path.Combine(c.Folder, "선택한 백업 폴더")).FullName;
        var dir = Path.Combine(c.Folder, "기기 A");
        var password = Guid.NewGuid().ToString("N");
        using var store = new PlannerStore(dir);
        var entry = new Idea(Guid.NewGuid(), "백업 검증", "한글 복원");
        store.Update(d => d.Put(entry));
        // Reopen the service with settings written to its real Windows-protected store.
        using (var service = new SyncService(store, () => true))
        {
            service.Configure(service.Settings with { Password = password });
            service.SelectBackupFolder(folder);
            await service.CheckScheduleAsync();
            var local = service.Backups.List().Single();
            var file = Path.Combine(folder, Path.GetFileName(local.Path));
            c.Check(local.Kind == "자동" && local.Encrypted && File.Exists(file),
                "Scheduled backup writes an encrypted copy in the selected folder");
            if (!File.Exists(file)) return;
            c.Check(File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(local.Path)), "Selected folder contains the exact encrypted archive");
            bool blocked = false;
            try { service.Backups.Read(file, "incorrect-password"); } catch (InvalidDataException) { blocked = true; }
            c.Check(blocked, "A copied archive rejects a wrong password");
            service.Backups.CopyEncrypted(Path.GetFileName(file), folder, password, CancellationToken.None);
            c.Check(Directory.GetFiles(folder, "*.daycarry").Length == 1, "Retry recognizes an identical copy");
            var duplicate = Directory.CreateDirectory(folder + "-collision").FullName;
            File.WriteAllText(Path.Combine(duplicate, Path.GetFileName(file)), "Keep this content");
            blocked = false;
            try { service.Backups.CopyEncrypted(Path.GetFileName(file), duplicate, password, CancellationToken.None); }
            catch (InvalidDataException) { blocked = true; }
            c.Check(blocked && File.ReadAllText(Path.Combine(duplicate, Path.GetFileName(file))) == "Keep this content",
                "A colliding backup stays untouched");
            var plain = service.Backups.Create(store.Data, "검수");
            blocked = false;
            try { service.Backups.CopyEncrypted(Path.GetFileName(plain.Path), folder, password, CancellationToken.None); }
            catch (InvalidDataException) { blocked = true; }
            c.Check(blocked && !File.Exists(Path.Combine(folder, Path.GetFileName(plain.Path))), "Plaintext files are never copied");

            using var other = new PlannerStore(Path.Combine(c.Folder, "기기 B"));
            other.Update(d => d.Put(new Idea(Guid.NewGuid(),"복원 전","보존")));
            using var restore = new SyncService(other, () => false);
            restore.Restore(restore.Backups.Read(file, password), SyncScope.Ideas, RestoreMode.Overwrite);
            c.Check(other.Data.Ideas.Single().Id == entry.Id && other.Data.Ideas.Single().Body == "한글 복원", "Restore into a different data directory");
            c.Check(restore.Backups.Read(restore.Backups.List().Single().Path).Ideas.Single().Title == "복원 전",
                "Restore keeps a recovery archive of the previous records");

            Directory.Move(folder, folder + "-offline");
            await service.RunAsync("검수 백업", () => service.BackupAsync("수동"));
            c.Check(service.Backups.List().Count == 3 && service.Attention && !Directory.Exists(folder),
                "An unavailable selected folder leaves the local backup and a warning");
            Directory.Move(folder + "-offline", folder);
        }
        using (var reopened = new SyncService(store, () => true))
        {
            await reopened.CheckScheduleAsync();
            c.Check(Directory.GetFiles(folder, "*.daycarry").Length == 2, "An interrupted copy resumes after restart");
            c.Check(!Directory.EnumerateFiles(folder, "*.tmp").Any(), "Completed copies leave no partial file");
            reopened.Configure(reopened.Settings with { Password = null });
            await reopened.BackupAsync("수동");
            c.Check(Directory.GetFiles(folder, "*.daycarry").Length == 2, "Removing encryption prevents plaintext copies");
        }

        var old = Path.Combine(c.Folder, "이전 설정");
        using var migratedStore = new PlannerStore(old);
        new SecretStore(old).Write("sync-settings-v1", new Dictionary<string, object>
        {
            ["Provider"] = "Google Drive", ["BackupDrive"] = "retired-account", ["ApprovedTarget"] = "retired-account",
            ["Outbox"] = new[] { "old.daycarry" }, ["Password"] = password
        });
        using var migrated = new SyncService(migratedStore, () => true);
        c.Check(migrated.Settings.Provider == null && migrated.Settings.ApprovedTarget == null &&
            migrated.Settings.Password == password && migrated.Attention,
            "Upgrade turns off legacy Google Drive configuration");
    }
}
