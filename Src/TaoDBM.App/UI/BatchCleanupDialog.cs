using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaoDBM.Core;

namespace TaoDBM.UI;

/// <summary>批量清理对话框：为删除类操作生成小批量分批计划（行数估算+逐批 SQL），
/// 默认先执行少量批次验证。执行走 DraftOps 逐条勾选确认，不静默删数据。</summary>
public static class BatchCleanupDialog
{
    public static FrameworkElement BuildPanel(MainWindow owner, NodeInfo info)
    {
        var prov = info.Provider ?? ProviderFactory.Create(info.Profile);
        var db = CurrentDb(info);
        var tableBox = new TextBox { PlaceholderText = "表名（当前库）", MinWidth = 160 };
        var whereBox = new TextBox { PlaceholderText = "WHERE 条件（留空=全表）", MinWidth = 280 };
        var pkBox = new TextBox { PlaceholderText = "主键列（如 id）", MinWidth = 140 };
        var batchBox = new TextBox { PlaceholderText = "每批行数（默认 1000）", MinWidth = 160 };
        var report = new StackPanel { Spacing = 8 };
        var status = new TextBlock { FontSize = AntTokens.FontMinor, Foreground = Ant.Error, TextWrapping = TextWrapping.Wrap };

        var planBtn = new Button { Content = "生成分批计划", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        var execBtn = new Button { Content = "按批执行（草稿确认）", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), IsEnabled = false };
        var runAllBtn = new Button { Content = "一次跑完（二次确认）", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), IsEnabled = false };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(execBtn, "BatchNext");   // 格12：走查 S79 锚点
        // 覆盖补充批（2026-12-07 穷极覆盖令）：表名/主键/计划按钮补置文锚点（断言清单第7项）
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(tableBox, "batch-table");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(pkBox, "batch-pk");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(planBtn, "batch-plan");
        BatchCleanupPlan? plan = null;
        int nextBatch = 0;   // 格12：下一批序号（0 基）
        long doneRows = 0;   // 格12：累计已清理行数（按批大小估算）

        async Task ExecOneAsync()
        {
            var idx = nextBatch;
            var drafts = new List<string> { plan!.BatchSqls[idx] };
            DraftOps.ConfirmExecute(owner, prov, $"批量清理 {plan.Table}（第 {idx + 1}/{plan.TotalBatches} 批草稿）", drafts, status);
            nextBatch++;
            doneRows += Math.Min(plan.BatchSize, Math.Max(0, plan.EstimatedRows - doneRows));
            AppLog.Write($"[清理] 批={nextBatch}/{plan.TotalBatches} rows={doneRows}");   // 走查 S79 实效断言锚点
            if (nextBatch >= plan.BatchSqls.Count)
            {
                execBtn.Content = $"已完成 {plan.TotalBatches} 批";
                execBtn.IsEnabled = false;
                runAllBtn.IsEnabled = false;
                status.Text = $"已完成 {plan.TotalBatches} 批，累计约 {doneRows} 行。";
            }
            else
            {
                execBtn.Content = $"继续下一批 ({nextBatch + 1}/{plan.TotalBatches})";
                status.Text = $"已执行 {nextBatch}/{plan.TotalBatches} 批，累计约 {doneRows} 行：复核行数后再继续。";
            }
        }

        planBtn.Click += async (_, _) =>
        {
            var table = (tableBox.Text ?? "").Trim();
            var pk = (pkBox.Text ?? "").Trim();
            if (table.Length == 0) { status.Text = "请填写表名。"; return; }
            if (pk.Length == 0) { status.Text = "请填写主键列：分批删除必须按主键推进。"; return; }
            if (db.Length == 0) { status.Text = "当前连接没有可用库，请从库节点使用本功能。"; return; }
            status.Text = "估算行数（只读 COUNT）…";
            report.Children.Clear();
            try
            {
                var where = (whereBox.Text ?? "").Trim();
                var whereSql = where.Length == 0 ? "" : " WHERE " + where;
                long est = await ScalarLong(prov, db, $"SELECT COUNT(*) FROM {prov.Quote(table)}{whereSql}");
                int batch = int.TryParse((batchBox.Text ?? "").Trim(), out var b) && b > 0 ? b : 1000;
                plan = BatchCleanup.Plan(table, where.Length == 0 ? null : where, pk, est, batch, prov.Profile.Engine);
                if (plan.BatchSqls.Count == 0) { status.Text = "估算行数为 0，没有可清理的数据。"; return; }
                nextBatch = 0;
                doneRows = 0;
                execBtn.IsEnabled = true;
                execBtn.Content = "按批执行（草稿确认）";
                runAllBtn.IsEnabled = true;
                AddSection(report, $"表 {table}：约 {est} 行待清理，共 {plan.TotalBatches} 批 × {batch} 行");
                AddLine(report, $"首批语句：{plan.BatchSqls[0]}");
                AddLine(report, "执行策略：默认每次执行 1 批，跑完复核行数再继续；全部语句都要逐条勾选确认。");
                status.Text = "计划就绪：确认无误后点「按批执行」。";
            }
            catch (Exception ex) { status.Text = HumanError.Say(ex, "计划失败"); }
            await Task.CompletedTask;
        };
        execBtn.Click += async (_, _) =>
        {
            if (plan is null || plan.BatchSqls.Count == 0) { status.Text = "请先生成分批计划。"; return; }
            if (nextBatch >= plan.BatchSqls.Count) return;
            await ExecOneAsync();
        };
        // 格12：「一次跑完」循环执行剩余全部批次，需二次确认；保留逐条勾选确认口径，不绕过 DraftOps。
        runAllBtn.Click += async (_, _) =>
        {
            if (plan is null || plan.BatchSqls.Count == 0 || nextBatch >= plan.BatchSqls.Count) return;
            var confirm = new ContentDialog
            {
                Title = "一次跑完剩余批次",
                Content = new TextBlock { Text = $"将连续执行第 {nextBatch + 1}–{plan.TotalBatches} 批（每批仍逐条勾选确认），长事务与锁表风险自担。确定继续？", TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "继续执行",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = owner.Content.XamlRoot,
            };
            if (await confirm.ShowThemedAsync() != ContentDialogResult.Primary) return;
            while (nextBatch < plan.BatchSqls.Count) await ExecOneAsync();
        };

        var row1 = new FlowPanel { Spacing = 8 };
        row1.Children.Add(tableBox); row1.Children.Add(whereBox); row1.Children.Add(pkBox); row1.Children.Add(batchBox);
        var row2 = new FlowPanel { Spacing = 8 };
        row2.Children.Add(planBtn); row2.Children.Add(execBtn); row2.Children.Add(runAllBtn);

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = "危险操作：删除类语句全部走草稿逐条确认；分批执行降低长事务与锁表风险，默认首批一小步。",
            TextWrapping = TextWrapping.Wrap, Foreground = Ant.Error, FontSize = AntTokens.FontMinor,
        });
        panel.Children.Add(row1);
        panel.Children.Add(row2);
        // 对齐批：执行报告区上釉面卡底（随主题换肤），与原型卡片质感一致
        panel.Children.Add(new Border { Padding = new Thickness(10, 8, 10, 8), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusLg), BorderThickness = new Thickness(1), BorderBrush = Ant.Border, Background = (Microsoft.UI.Xaml.Media.Brush?)Microsoft.UI.Xaml.Application.Current.Resources["AntCard"], Child = new ScrollViewer { Content = report, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        panel.Children.Add(status);

        return panel;
    }

    private static string CurrentDb(NodeInfo info)
    {
        if (info.Db.Length > 0) return info.Db;
        if (info.Profile.Database.Length > 0) return info.Profile.Database;
        return "";
    }

    private static async Task<long> ScalarLong(IDbProvider prov, string db, string sql)
    {
        var rs = await prov.Execute(db, sql);
        if (rs.Count == 0 || rs[0].Rows.Count == 0) return 0;
        var v = rs[0].Rows[0][0];
        return v is null ? 0 : long.TryParse(v.ToString(), out var n) ? n : 0;
    }

    private static void AddLine(StackPanel p, string text, Brush? brush = null, int indent = 0)
    {
        p.Children.Add(new TextBlock
        {
            Text = text, FontSize = AntTokens.FontMinor, Margin = new Thickness(indent * 16, 0, 0, 0),
            TextWrapping = TextWrapping.Wrap, Foreground = brush ?? Ant.TextSub,
            FontFamily = new FontFamily("Consolas"),
        });
    }

    private static void AddSection(StackPanel p, string title)
    {
        p.Children.Add(new TextBlock
        {
            Text = title, FontSize = AntTokens.FontBody, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Ant.Primary, Margin = new Thickness(0, 6, 0, 0),
        });
    }
}
