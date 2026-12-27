using System.IO;
using System.Text.Json;

namespace Planner;

internal record SyncReport(int Sent, int Received, int Conflicts = 0);

internal sealed class SyncEngine(PlannerStore store, SecretStore secrets, Action beforeChange)
{
    private static string Key(ICloudProvider provider) =>
        "baseline-v1/" + provider.DisplayName + "/" + provider.Identity;

    private static bool Equal(PlannerData x, PlannerData y) =>
        JsonSerializer.SerializeToUtf8Bytes(x, CloudJson.Options).AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(y, CloudJson.Options));

    // Only a successful pair of writes advances the common ancestor. A failed
    // upload or concurrent edit is compared with that same ancestor on retry.
    public async Task<SyncReport?> RunAsync(ICloudProvider provider, SyncScope scope,
        Func<MergeResult, IReadOnlyDictionary<string, ConflictChoice>?>? review,
        Func<bool> canApply, CancellationToken token)
    {
        if (!provider.Connected || string.IsNullOrWhiteSpace(provider.Identity) || scope == SyncScope.None)
            throw new InvalidOperationException("연결할 서비스와 동기화 항목을 확인하세요.");
        var key = Key(provider);
        var local = store.Data;
        var baseline = secrets.Read<PlannerData>(key);
        if (baseline == null && review == null)
            throw new InvalidOperationException("첫 동기화는 변경 내역 확인이 필요합니다.");
        baseline ??= new();
        CloudJson.Validate(local);
        CloudJson.Validate(baseline);
        var snapshot = await provider.ReadAsync(scope, token);
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(store.Data, local) || !canApply() || !provider.Connected || key != Key(provider))
                throw new InvalidOperationException("편집 또는 연결 변경으로 동기화를 보류했습니다. 다시 시도하세요.");
        }
        Check();
        CloudJson.Validate(snapshot.Data);
        // A missing file is not a valid instruction to delete all records at the other end.
        if ((!snapshot.Exists || !File.Exists(Path.Combine(store.DirectoryPath, "planner.json"))) &&
            !Equal(baseline, new PlannerData()))
        {
            if (review == null)
                throw new InvalidOperationException("동기화 파일이 없어 자동 반영을 중지했습니다. 변경 내역을 확인하세요.");
            baseline = new();
        }
        var result = SyncMerge.Compare(baseline, local, snapshot.Data, scope);
        var conflicts = result.Changes.Count(change => change.Conflict);
        if (review == null && conflicts > 0) return new(0, 0, conflicts);
        if (review != null)
        {
            var choices = review(result);
            if (choices == null) return null;
            if (conflicts > 0)
            {
                if (result.Changes.Any(c => c.Conflict && !choices.ContainsKey(c.Key)))
                    throw new InvalidOperationException("모든 충돌 항목에서 보관할 내용을 선택하세요.");
                result = SyncMerge.Compare(baseline, local, snapshot.Data, scope, choices);
                if (result.Changes.Any(c => c.Conflict))
                    throw new InvalidOperationException("추가 충돌이 발견되어 동기화를 보류했습니다.");
            }
        }
        Check();
        CloudJson.Validate(result.Remote);
        CloudJson.Validate(result.Local);
        CloudJson.Validate(result.Baseline);
        var writeLocal = !Equal(local, result.Local);
        var writeRemote = result.Changes.Any(change => change.Upload) && !Equal(snapshot.Data, result.Remote);
        if (writeLocal || writeRemote) beforeChange();
        if (writeRemote)
        {
            await provider.WriteAsync(snapshot, result.Remote, scope, token);
            Check();
        }
        if (writeLocal) store.Update(_ => result.Local);
        if (!Equal(baseline, result.Baseline) || review != null)
            secrets.Write(key, result.Baseline);
        return new(result.Changes.Count(c => c.Upload), result.Changes.Count(c => c.Download));
    }
}
