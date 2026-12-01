using MabiTool.Desktop.Controls.Tables;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Pages.Combat;

/// <summary>
/// 战斗明细窗口整场统一导出：把战斗概览（含副本总耗时）、伤害总表、正面效果时间占比、
/// 副本房间耗时与治疗明细合并为单张 UTF-8（带 BOM）CSV 表格。
/// </summary>
public static class CombatTableExport
{
    public static byte[] BuildCsvBytes(
        CombatPageModel model,
        IReadOnlyList<IReadOnlyList<string>> damageGrid,
        IReadOnlyList<IReadOnlyList<string>> uptimeGrid,
        IReadOnlyList<IReadOnlyList<string>> dungeonGrid,
        IReadOnlyList<IReadOnlyList<string>> healingGrid)
    {
        var lines = new List<IReadOnlyList<string>>();

        void AddSection(string title, Action fill)
        {
            if (lines.Count > 0) lines.Add([string.Empty]);
            lines.Add([title]);
            fill();
        }

        void AppendGrid(IReadOnlyList<IReadOnlyList<string>> grid, string emptyFallback)
        {
            if (grid.Count == 0)
            {
                if (emptyFallback.Length > 0) lines.Add([emptyFallback]);
                return;
            }
            lines.AddRange(grid);
            if (grid.Count == 1 && emptyFallback.Length > 0) lines.Add([emptyFallback]);
        }

        AddSection(UiText.Pick("[战斗概览]", "[戰鬥概覽]"), () =>
        {
            if (model.IsRecord)
            {
                lines.Add([UiText.Pick("记录名称", "紀錄名稱"), model.RecordLabel, model.RecordWhen]);
                if (model.RecordIncomplete) lines.Add([UiText.Pick("状态", "狀態"), UiText.Pick("数据不完整", "資料不完整")]);
            }
            else
            {
                var scopeName = model.ScopeWhole ? UiText.Pick("整场", "整場")
                    : model.ScopeSegment ? UiText.Pick("当前分段", "目前分段")
                    : UiText.Pick("定时测量", "定時測量");
                lines.Add([UiText.Pick("统计范围", "統計範圍"), scopeName, model.Scope.Title]);
            }
            if (model.Data.TargetDetail is { } target)
                lines.Add([UiText.Pick("选中目标", "選取目標"), target.Name, target.Damage, target.Contribution]);

            foreach (var kpi in model.Data.Kpis)
                lines.Add(kpi.Note.Length > 0 ? [kpi.Label, kpi.Value, kpi.Note] : [kpi.Label, kpi.Value]);

            if (model.Data.Break is { } brk)
            {
                lines.Add([
                    UiText.Pick("破防期间", "破防期間"),
                    UiText.Pick($"占比 {brk.Share}", $"佔比 {brk.Share}"),
                    UiText.Pick($"时长 {brk.Duration}", $"時長 {brk.Duration}"),
                    UiText.Pick($"伤害 {brk.Damage}", $"傷害 {brk.Damage}"),
                    $"DPS {brk.Dps}",
                    UiText.Pick($"次数 {brk.Intervals}", $"次數 {brk.Intervals}")
                ]);
            }

            if (model.HealingAvailable)
            {
                foreach (var tile in model.Data.Healing?.Tiles ?? [])
                    lines.Add(tile.Note.Length > 0 ? [tile.Label, tile.Value, tile.Note] : [tile.Label, tile.Value]);
            }
            else
            {
                lines.Add([UiText.Pick("治疗概览", "治療概覽"), UiText.Pick("未提供治疗数据", "未提供治療資料")]);
            }

            if (model.HasScopeDungeon && model.Data.ScopeDungeon is { } run)
            {
                var total = run.TotalDurationText(DateTimeOffset.Now);
                lines.Add([UiText.Pick("副本概览", "副本概覽"), run.Title, run.State,
                    UiText.Pick($"总耗时 {total}", $"總耗時 {total}"), model.ScopeDungeonHeader]);
            }
            else
            {
                lines.Add([UiText.Pick("副本概览", "副本概覽"),
                    model.ScopeDungeonEmpty.Length > 0 ? model.ScopeDungeonEmpty : UiText.Pick("不在副本中", "不在副本中")]);
            }
        });

        AddSection(model.ByTarget ? UiText.Pick("[伤害明细（按目标）]", "[傷害明細（按目標）]") : UiText.Pick("[伤害明细（按技能）]", "[傷害明細（按技能）]"), () =>
        {
            if (!model.ShowDetailContent)
            {
                lines.Add([model.RecordNote]);
                return;
            }
            AppendGrid(damageGrid, UiText.Pick("当前范围没有数据", "目前範圍沒有資料"));
        });

        AddSection(UiText.Pick("[正面效果时间占比]", "[正面效果時間佔比]"), () =>
        {
            if (model.HasUptime)
            {
                if (model.HasUptimeNote) lines.Add([model.UptimeNote]);
                AppendGrid(uptimeGrid, model.UptimeEmpty);
            }
            else
            {
                lines.Add([model.UptimeEmpty.Length > 0 ? model.UptimeEmpty : UiText.Pick("未读取", "未讀取")]);
            }
        });

        AddSection(UiText.Pick("[副本房间耗时]", "[副本房間耗時]"), () =>
        {
            if (model.HasScopeDungeon)
            {
                lines.Add([model.ScopeDungeonHeader]);
                AppendGrid(dungeonGrid, model.ScopeDungeonEmpty);
            }
            else
            {
                lines.Add([model.ScopeDungeonEmpty.Length > 0 ? model.ScopeDungeonEmpty : UiText.Pick("不在副本中", "不在副本中")]);
            }
        });

        AddSection(UiText.Pick("[治疗明细]", "[治療明細]"), () =>
        {
            if (model.HasHealingHeader) lines.Add([model.HealingHeader]);
            if (model.HasHealingNote) lines.Add([model.HealingNote]);
            if (model.HealingAvailable)
                AppendGrid(healingGrid, UiText.Pick("暂无治疗目标明细", "暫無治療目標明細"));
            else
                lines.Add([UiText.Pick("未提供治疗数据", "未提供治療資料")]);
        });

        return TableQuery.CsvDocumentBytes(lines);
    }
}
