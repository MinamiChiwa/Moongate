// Copyright (c) 2026 MinamiChiwa（南千和）; MIT.
using MabiTool.Contracts;
using MabiTool.Modules.Inventory.Domain;

namespace MabiTool.Modules.Inventory.Adapters;

public sealed partial class InventoryHistoryStore
{
    /// <summary>
    /// 一个账户下全部角色的任务进度（见 <see cref="CharacterProgressView"/>）。读数来自各角色最近一次登录数据，保存在本地；
    /// 之后经过的重置、银币与魔族貢品的补充按 <paramref name="now"/> 推算，不需要重新登录。
    /// </summary>
    public CharacterProgressView Progress(string? accountId = null, DateTimeOffset? at = null)
    {
        var snapshot = state; var now = at ?? clock.GetUtcNow(); var workspace = snapshot.Workspace; var identity = workspace?.Identity;
        accountId ??= identity is null ? null : ResourceAccount(snapshot.Accounts, identity);
        var characters = (accountId is null ? null : snapshot.Accounts.GetValueOrDefault(accountId))?.Characters.Values.ToArray() ?? [];
        var live = workspace?.Current == true ? identity?.CharacterId : null;
        var latest = characters.Where(c => c.Progress is not null).MaxBy(c => c.Progress!.ObservedAt)?.Progress;
        var daily = CharacterResets.Next(now, latest?.Reading.DailyResetAt, CharacterTaskPeriod.Daily);
        var weekly = CharacterResets.Next(now, latest?.Reading.WeeklyResetAt, CharacterTaskPeriod.Weekly);
        // 各角色列出相同的项目：团本以最近一次读数为准（换期后开放的团本可能不同），其余取全部读数的并集。
        var rows = characters.SelectMany(c => c.Progress?.Reading.Tasks ?? [])
            .Where(task => !task.Key.StartsWith(CharacterTasks.RaidPrefix, StringComparison.Ordinal) || latest!.Reading.Tasks.Any(known => known.Key == task.Key))
            .DistinctBy(task => task.Key).ToList();
        if (rows.Count > 0) rows.Add(new(CharacterTasks.DeepDungeon, CharacterTaskPeriod.Daily, null, null, null, null, now));
        var order = rows.OrderBy(task => CharacterTasks.Order(task.Key)).ToArray();
        return new(accountId, snapshot.Revision, daily, weekly, characters
            .OrderByDescending(c => c.Identity.CharacterId == live).ThenBy(c => c.Identity.RawName, StringComparer.Ordinal).ThenBy(c => c.Identity.CharacterId, StringComparer.Ordinal)
            .Select(character =>
            {
                var silver = Refill(character.Resources?.GetValueOrDefault("silverCoin"), now);
                var tribute = Refill(character.Resources?.GetValueOrDefault("passDeep"), now);
                return new CharacterProgressItem(character.Identity.CharacterId, character.Identity.RawName, character.Identity.CharacterId == live,
                    character.Progress?.ObservedAt, silver, tribute, Gold(character),
                    character.Progress is { } progress ? order.Select(row => Task(row, progress, tribute, now)).ToArray() : []);
            }).ToArray());
    }

    // 金币在登录数据与变化消息里分付费与免费两项；没有逐项读数（旧数据）时取背包同步记下的总数。
    private static UInt64String? Gold(InventorySavedCharacter character)
    {
        ulong? Value(string key) => character.Resources?.GetValueOrDefault(key)?.Value?.Value;
        return Value("goldFree") is { } free ? new(free + (Value("goldPaid") ?? 0)) : character.Gold;
    }

    private static CharacterTaskView Task(CharacterTaskReading row, InventorySavedProgress progress, CharacterRefillView? tribute, DateTimeOffset now)
    {
        CharacterTaskView View(string state, int? done = null, int? total = null, int? left = null) => new(row.Key, row.Period, state, done, total, left, row.RawName);
        // 深層地下城没有次数，游戏以魔族貢品用完（不足 1）为完成（命令行 get_growth_guide 的说明）。
        if (row.Key == CharacterTasks.DeepDungeon) return tribute is null ? View("unread") : View(tribute.Value < 1 ? "done" : "open");
        var reading = progress.Reading.Tasks.FirstOrDefault(task => task.Key == row.Key);
        var expired = CharacterResets.Expired(progress, reading?.ObservedAt ?? progress.ObservedAt, row.Period, now);
        // 重置之后才出现的项目（新开放的团本）按未完成列出；同一期内没有读数的是该角色没有这一项。
        if (reading is null && !(expired && row.Total is not null)) return View("unread");
        if (expired) return View("open", 0, (reading ?? row).Total);
        return reading! switch
        {
            { Done: { } done, Total: { } total } => View(done >= total ? "done" : "open", Math.Min(done, total), total),
            { Left: { } left } => View(left == 0 ? "done" : "open", left: left),
            _ => View("unread"),
        };
    }

    /// <summary>
    /// 补充推算：上次补充时间起每满一个间隔加 1，只计读数之后的次数（读数已含之前的补充），到上限为止。
    /// </summary>
    private static CharacterRefillView? Refill(InventorySavedResource? resource, DateTimeOffset now)
    {
        if (resource is not { Value: { Value: <= 1_000_000_000 } saved }) return null;
        var value = (int)saved.Value; var cap = resource.RefillCap;
        CharacterRefillView View(int number, bool full, DateTimeOffset? next) => new(resource.Key, resource.RawName, number, cap, full, next);
        if (value >= cap) return View(value, true, null);
        if (resource.LastRefilledAt is not { } last || resource.RefillIntervalSeconds is not { } seconds) return View(value, false, null);
        var interval = TimeSpan.FromSeconds(seconds);
        long Count(DateTimeOffset moment) => moment <= last ? 0 : (moment - last).Ticks / interval.Ticks;
        var passed = Count(now); var gained = Math.Max(0, passed - Count(resource.ObservedAt ?? last));
        if (cap is null) return View(value, false, gained == 0 ? last + interval * (passed + 1) : null);
        value = (int)Math.Min(cap.Value, value + gained);
        return value >= cap ? View(value, true, null) : View(value, false, last + interval * (passed + 1));
    }

    /// <summary>同步帧带来的任务进度记在资源账户（<see cref="ResourceAccount"/>）下该角色的记录上，与角色级资源同处；本次没有读出时保留上一次的。</summary>
    private static void ApplyProgress(Dictionary<string, InventorySavedAccount> accounts, InventoryIdentity identity, InventoryFrame frame)
    {
        if (frame.Progress is not { } reading || !accounts.TryGetValue(ResourceAccount(accounts, identity), out var account) ||
            !account.Characters.TryGetValue(identity.CharacterId, out var character)) return;
        accounts[account.AccountId] = account with { Characters = new Dictionary<string, InventorySavedCharacter>(account.Characters, StringComparer.Ordinal)
            { [identity.CharacterId] = character with { Progress = new(frame.ObservedAt, reading) } } };
    }

    private static void ValidateProgress(InventoryFrame frame)
    {
        if (frame.Progress is not { } progress) return;
        static bool Bad(int? value) => value is < 0 or > 1000;
        if (frame.Kind.KnownValue == InventoryFrameKind.Invalidated || progress.Tasks is null || progress.Tasks.Count > CharacterTasks.MaximumTasks ||
            progress.Tasks.Any(task => task is null || !Token(task.Key, ':') || !Enum.IsDefined(task.Period) || Bad(task.Done) || Bad(task.Total) || Bad(task.Left) ||
                task.RawName is { } name && (name.Length is 0 or > 64 || name.Any(char.IsControl))) ||
            progress.Tasks.Select(task => task.Key).Distinct(StringComparer.Ordinal).Count() != progress.Tasks.Count)
            throw Rejected("progressInvalid", "任务进度字段无效");
    }
}

/// <summary>任务的重置时刻：登录数据给出时以它为准，没有时为台服的每日 06:00 与周一 06:00（UTC+8）。</summary>
internal static class CharacterResets
{
    private static readonly DateTimeOffset DefaultAnchor = new(2026, 1, 5, 6, 0, 0, TimeSpan.FromHours(8));
    private static TimeSpan Length(CharacterTaskPeriod period) => TimeSpan.FromDays(period == CharacterTaskPeriod.Daily ? 1 : 7);

    /// <summary>晚于 <paramref name="now"/> 的下一次重置；<paramref name="anchor"/> 是任意一次重置时刻（登录数据带的几十秒偏移按整分钟舍去）。</summary>
    public static DateTimeOffset Next(DateTimeOffset now, DateTimeOffset? anchor, CharacterTaskPeriod period)
    {
        var start = anchor is { } known ? new DateTimeOffset(known.UtcTicks - known.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero) : DefaultAnchor.ToUniversalTime();
        var length = Length(period).Ticks; var passed = now.UtcTicks - start.UtcTicks;
        var periods = passed / length - (passed % length < 0 ? 1 : 0) + 1;
        return new(start.UtcTicks + periods * length, TimeSpan.Zero);
    }

    /// <summary>读数之后已经过了一次重置。</summary>
    public static bool Expired(InventorySavedProgress progress, DateTimeOffset observedAt, CharacterTaskPeriod period, DateTimeOffset now) =>
        now >= ((period == CharacterTaskPeriod.Daily ? progress.Reading.DailyResetAt : progress.Reading.WeeklyResetAt) is { } known && known > observedAt
            ? known : Next(observedAt, null, period));
}
