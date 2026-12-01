using System.Text.Json.Serialization;

namespace MabiTool.Contracts;

public sealed record StorageVolumeUsage(string VolumeId, UInt64String AvailableBytes, UInt64String ReservedBytes, int Reservations);
public sealed record StorageCategoryUsage(string Category, string Module, UInt64String Bytes, UInt64String ProtectedBytes,
    UInt64String? BudgetBytes, bool OverBudget, IReadOnlyList<string> ProtectionReasons);
/// <summary>
/// 存储用量。<see cref="TotalBytes"/> 为工具产生的记录与备份合计（数据库、备份、战斗记录、诊断、日志、缓存、临时文件、恢复副本与更新残留，
/// 不含用户主动保存的资产），<see cref="TotalBudgetBytes"/> 为合计上限（100 MiB），<see cref="DataRoot"/> 为本地数据根目录；旧宿主不提供这些项。
/// </summary>
public sealed record StorageUsageSnapshot(UInt64String Revision, DateTimeOffset MeasuredAt,
    IReadOnlyList<StorageCategoryUsage> Categories, IReadOnlyList<StorageVolumeUsage> Volumes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? TotalBytes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? TotalBudgetBytes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DataRoot = null);
/// <summary>
/// 清理请求。<see cref="All"/> 为真表示玩家主动清理：所选类别里全部未受保护的内容都进入候选；省略或为假时只取超出预算或到期的内容。
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StorageCleanupRequest(IReadOnlyList<string>? Categories = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? All = null);
public sealed record StorageCleanupCandidate(string Id, string Category, string Module, UInt64String SizeBytes, string Reason);
public sealed record StorageCleanupPlan(string Id, string Owner, UInt64String Revision, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, IReadOnlyList<StorageCleanupCandidate> Candidates, UInt64String ProtectedBytes,
    IReadOnlyList<string> BlockingReasons, string State = "planned");
public sealed record StorageCleanupItemResult(string Id, string State, UInt64String ReclaimedBytes, string? Reason);
public sealed record StorageCleanupResult(string PlanId, UInt64String Revision, DateTimeOffset CompletedAt,
    UInt64String ReclaimedBytes, IReadOnlyList<StorageCleanupItemResult> Items, string State = "completed");
public sealed record StorageChanged(string Owner, string PlanId, UInt64String Revision, string State,
    UInt64String ReclaimedBytes);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StorageBackupRequest;
public sealed record StorageSchemaVersion(string ModuleId, int Version);
public sealed record StorageBackupSummary(string Id, string Purpose, string State, DateTimeOffset CreatedAt,
    UInt64String SizeBytes, IReadOnlyList<StorageSchemaVersion> Schemas, bool Retained, UInt64String Revision);
public sealed record StorageBackupChanged(string Owner, StorageBackupSummary Backup);
public sealed record StorageDataCount(string Module, UInt64String Records);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StorageRestoreRequest(string BackupId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StorageMigrationRequest(string DirectorySelectionId);
public sealed record StorageDirectorySelectionSnapshot(string Id, string Owner, string Name, DateTimeOffset ExpiresAt);
public sealed record StorageMaintenancePlan(string Id, string Owner, string Kind, UInt64String Revision,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, StorageBackupSummary? Backup,
    IReadOnlyList<StorageDataCount> CurrentData, string? TargetName, string State = "planned");
public sealed record StorageMaintenanceResult(string PlanId, string Kind, string State, string RootId,
    string? BackupId, bool RolledBack);
public sealed record StorageMaintenanceChanged(string Owner, string OperationId, StorageMaintenanceResult Result);

public sealed record StorageModuleReference(string SourceModule, string ResourceId, string AssetId);
public sealed record StorageModuleDataSnapshot(string ModuleId, bool Enabled, UInt64String ConfigurationRevision,
    UInt64String Records, UInt64String Assets, UInt64String AssetBytes, IReadOnlyList<StorageModuleReference> References,
    IReadOnlyList<string> BlockingReasons);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StorageModuleDeletionRequest(string ModuleId);
public sealed record StorageModuleDeletionPlan(string Id, string Owner, UInt64String Revision, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, StorageModuleDataSnapshot Data, string State = "planned");
public sealed record StorageModuleDeletionResult(string PlanId, string ModuleId, UInt64String RemovedAssets,
    UInt64String RemovedAssetBytes, UInt64String DataRevision);
public sealed record StorageModuleDataChanged(string Owner, string OperationId, StorageModuleDeletionResult Result);
