using System.Text.Json;
using MabiTool.Contracts;
using MabiTool.Infrastructure;
using MabiTool.ModuleSdk;
using MabiTool.Modules.CombatObservation.Domain;

namespace MabiTool.Modules.CombatObservation.Adapters;

public sealed partial class CombatHistoryStore : IStorageMaintenanceParticipant
{
    private const string StorageKeyPrefix = "encounter/";
    string IStorageMaintenanceParticipant.Id => "combat-records";
    IReadOnlyList<(string Category, string Module)> IStorageMaintenanceParticipant.KnownCategories { get; } =
        [("combat-records", "combat-observation")];

    Task<IReadOnlyList<StorageManagedItem>> IStorageMaintenanceParticipant.InspectAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rows = database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT id,revision,closed,quality,favorite,started_at,bytes,timeline_bytes,CASE WHEN " + ActiveWorkspaceReference +
                " THEN 1 ELSE 0 END FROM combat_encounters ORDER BY started_at,rowid";
            using var reader = command.ExecuteReader();
            var list = new List<(string Id, string Revision, bool Closed, string Quality, bool Favorite, long StartedAt, long Bytes, bool ActiveWorkspace)>();
            while (reader.Read())
            {
                list.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2) == 1, reader.GetString(3),
                    reader.GetInt32(4) == 1, reader.GetInt64(5), reader.GetInt64(6) + reader.GetInt64(7), reader.GetInt32(8) == 1));
            }
            return list;
        });

        // 预算内是否可清理沿用战斗历史上限（100 场或 30 MiB）：先清理非收藏已结束的完整历史，再清理部分历史；
        // 收藏、未结束或正被活动工作区引用的记录始终受保护；总量超限或玩家主动全清则由 StorageControlStore 按保护状态筛选。
        var remainingCount = (long)rows.Count;
        var remainingBytes = rows.Sum(x => x.Bytes);
        var overBudgetIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.Where(x => x.Closed && !x.Favorite && !x.ActiveWorkspace)
                     .OrderBy(x => x.Quality == "confirmed" ? 0 : 1)
                     .ThenBy(x => x.StartedAt))
        {
            if (remainingCount <= limits.MaximumEncounters && remainingBytes <= limits.SoftBytes) break;
            overBudgetIds.Add(row.Id);
            remainingCount--;
            remainingBytes -= row.Bytes;
        }

        var items = new List<StorageManagedItem>(rows.Count);
        foreach (var row in rows)
        {
            var active = !row.Closed || row.ActiveWorkspace;
            string[] protection = active ? ["activeTask"] : row.Favorite ? ["favorite"] : [];
            var eligible = protection.Length == 0 && overBudgetIds.Contains(row.Id);
            items.Add(new(StorageKeyPrefix + row.Id, "combat-records", "combat-observation", row.Bytes,
                row.Revision + ":" + (row.Closed ? "1" : "0") + ":" + (row.Favorite ? "1" : "0"),
                DateTimeOffset.FromUnixTimeMilliseconds(row.StartedAt), eligible,
                "combatHistoryRetention", protection));
        }
        return Task.FromResult<IReadOnlyList<StorageManagedItem>>(items);
    }

    async Task<StorageDeletion> IStorageMaintenanceParticipant.DeleteAsync(StorageManagedItem expected,
        ActivityBarrier.MaintenanceLease maintenance, CancellationToken ct)
    {
        if (!expected.Key.StartsWith(StorageKeyPrefix, StringComparison.Ordinal))
            throw new StorageException("storage.pathRejected", "战斗记录清理身份无效");
        var id = expected.Key[StorageKeyPrefix.Length..];
        using var activity = database.Activities.EnterMaintenanceActivity(maintenance, "combat.storageCleanup");
        var deletion = await database.WriteMaintenanceAsync(maintenance, tx =>
        {
            var document = tx.Scalar("SELECT document FROM combat_encounters WHERE id=$id", ("$id", id)) as string;
            if (document is null) return new StorageDeletion(false, 0, "missing");
            var state = tx.Scalar(
                "SELECT revision || ':' || closed || ':' || favorite || ':' || (CASE WHEN " + ActiveWorkspaceReference +
                " THEN 1 ELSE 0 END) FROM combat_encounters WHERE id=$id", ("$id", id)) as string;
            if (state is null) return new StorageDeletion(false, 0, "missing");
            var parts = state.Split(':');
            var revision = parts[0];
            var closed = parts[1] == "1";
            var favorite = parts[2] == "1";
            var activeWorkspace = parts[3] == "1";
            if (!closed || activeWorkspace) return new StorageDeletion(false, 0, "activeTask");
            if (favorite) return new StorageDeletion(false, 0, "favorite");
            var liveRevision = revision + ":1:0";
            if (liveRevision != expected.Revision) return new StorageDeletion(false, 0, "changed");
            var size = (long)tx.Scalar("SELECT bytes+timeline_bytes FROM combat_encounters WHERE id=$id", ("$id", id))!;

            var value = JsonSerializer.Deserialize<CombatEncounter>(document, ContractJson.Options)!;
            var nextRev = new UInt64String(checked(value.Revision.Value + 1));
            Append(tx, "combat-closed", value.Id, nextRev, "combat.encounter.closed", new CombatEncounterClosed(
                value.Owner, value.ObservationId, value.Id, nextRev, value.Summary with { Revision = nextRev },
                value.Summary.BoundaryReason, Deleted: true));
            tx.Execute("DELETE FROM combat_encounters WHERE id=$id", ("$id", value.Id));

            var workspaceJson = tx.Scalar("SELECT workspace FROM combat_observations WHERE id=$id AND terminal=1 AND encounter_id=$encounter",
                ("$id", value.ObservationId), ("$encounter", value.Id)) as string;
            if (workspaceJson is not null)
            {
                var workspace = JsonSerializer.Deserialize<CombatWorkspace>(workspaceJson, ContractJson.Options)!;
                var nextWorkspaceRevision = new UInt64String(checked(workspace.Revision.Value + 1));
                var next = workspace with
                {
                    Encounter = null,
                    Revision = nextWorkspaceRevision,
                    BoundaryRevision = new(checked((workspace.BoundaryRevision ?? workspace.Revision).Value + 1)),
                    Observation = workspace.Observation with { Revision = nextWorkspaceRevision }
                };
                tx.Execute("UPDATE combat_observations SET revision=$r,workspace=$json,encounter_id=NULL WHERE id=$id",
                    ("$r", nextWorkspaceRevision.ToString()), ("$json", JsonSerializer.Serialize(next, ContractJson.Options)), ("$id", value.ObservationId));
            }
            AdvanceHistory(tx);
            tx.Execute("DELETE FROM combat_observations WHERE terminal=1 AND id NOT IN (SELECT observation_id FROM combat_encounters) AND id NOT IN (SELECT id FROM combat_observations ORDER BY updated_at DESC LIMIT 1)");
            return new StorageDeletion(true, size);
        }, ct);
        if (deletion.Deleted) EvictEncounterCaches(id);
        return deletion;
    }
}
