using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;
using System.Text;
using TaoDBM.Core;

namespace TaoDBM.UI;

/// <summary>备份计划对话框：基于 BackupPlanner 生成未来 7 天备份槽位计划、下次执行时间与保留清理预览。
/// 纯只读计算，不执行任何备份或删除操作；清理清单仅为预览参考，实际执行由任务中心触发。</summary>
public static class BackupPlanDialog
{
    public static FrameworkElement BuildPanel(MainWindow owner, NodeInfo info)
    {
        var status = new TextBlock { FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap };
        // U088a：数字框只有 PlaceholderText，填值后标签消失——每框上方补常驻小字字段标签
        FrameworkElement Labeled(string text, FrameworkElement box) => new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = text, FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub },
                box,
            }
        };
        var fullBox = new TextBox { PlaceholderText = "如 168", Text = "168", MinWidth = 110 };
        var incrBox = new TextBox { PlaceholderText = "如 24", Text = "24", MinWidth = 110 };
        var retainBox = new TextBox { PlaceholderText = "如 3", Text = "3", MinWidth = 110 };
        var anchorBox = new TextBox { PlaceholderText = "起点 yyyy-MM-dd HH:mm，留空为现在", MinWidth = 220 };
        var output = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 280,
            FontFamily = new FontFamily("Consolas"),
            FontSize = AntTokens.FontMinor,
            Text = "填好策略后点「生成计划」。",
        };

        var runBtn = new Button { Content = "生成计划", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        runBtn.Click += (_, _) => Run(fullBox.Text, incrBox.Text, retainBox.Text, anchorBox.Text, output, status);

        // 发现153：挂到任务中心——策略合法即落 SqlScheduler 两条 Kind=backup 条目，到点由任务中心分派 BackupPlanRunner 执行
        var mountBtn = new Button
        {
            Content = "挂到任务中心（每 N 小时全量 / 每 M 小时增量）",
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
        };
        var schedList = new StackPanel { Spacing = 4 };
        var schedStatus = new TextBlock { FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap };

        mountBtn.Click += async (_, _) =>
        {
            try
            {
                int full = int.TryParse(fullBox.Text?.Trim(), out var f) ? f : 0;
                int incr = int.TryParse(incrBox.Text?.Trim(), out var i) ? i : 0;
                int retain = int.TryParse(retainBox.Text?.Trim(), out var r) ? r : 0;
                string policyJson = BackupPlanRunner.PolicyJson(full, incr, retain);   // 非法策略人话报错，不落调度
                string db = info.Db.Length > 0 ? info.Db : info.Profile.Database;
                var existing = SqlScheduler.List().Where(e => e.Kind == "backup" && e.Db == db).ToList();
                if (existing.Any(e => e.Name.Contains("全量", StringComparison.Ordinal)))
                {
                    schedStatus.Text = $"库 {db} 已有全量备份计划：先在下方列表删掉旧的再挂，避免重复备份。";
                    return;
                }
                var fullEntry = SqlScheduler.Add($"备份计划-全量-{db}", db, policyJson, full * 60, "backup");
                AppLog.Write($"[备份计划] 挂载 full entry={fullEntry.Id} db={db} every={full}h");
                if (incr > 0)
                {
                    var incrEntry = SqlScheduler.Add($"备份计划-增量-{db}", db, policyJson, incr * 60, "backup");
                    AppLog.Write($"[备份计划] 挂载 incr entry={incrEntry.Id} db={db} every={incr}h");
                }
                schedStatus.Text = $"已挂到任务中心：到点自动执行（全量每 {full} 小时{(incr > 0 ? $"，增量每 {incr} 小时" : "")}）。";
                RefreshSched(schedList, db, schedStatus);
            }
            catch (ArgumentException ex) { schedStatus.Text = ex.Message; }
            catch (Exception ex) { schedStatus.Text = HumanError.Say(ex, "挂载失败"); }
            await Task.CompletedTask;
        };

        RefreshSched(schedList, info.Db.Length > 0 ? info.Db : info.Profile.Database, schedStatus);

        static void Run(string fullText, string incrText, string retainText, string anchorText, TextBox output, TextBlock status)
        {
            try
            {
                int full = int.TryParse(fullText.Trim(), out var f) ? f : 0;
                int incr = int.TryParse(incrText.Trim(), out var i) ? i : 0;
                int retain = int.TryParse(retainText.Trim(), out var r) ? r : 0;
                if (full <= 0) { status.Text = "全量间隔必须大于 0。"; return; }
                if (retain < 0) { status.Text = "保留全量份数不能为负。"; return; }

                DateTimeOffset anchor = DateTimeOffset.Now;
                var t = anchorText.Trim();
                if (t.Length > 0)
                {
                    if (!DateTimeOffset.TryParseExact(t, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out anchor)
                        && !DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out anchor))
                    {
                        status.Text = "起点格式不对，用 yyyy-MM-dd HH:mm 或留空表示现在。";
                        return;
                    }
                }

                var policy = new BackupPolicy(full, Math.Max(incr, 0), retain, anchor);
                var now = DateTimeOffset.Now;
                var slots = BackupPlanner.Schedule(policy, now, now.AddDays(7));

                var sb = new StringBuilder();
                sb.AppendLine($"未来 7 天共 {slots.Count} 个备份槽位：");
                foreach (var s in slots.Take(40))
                    sb.AppendLine($"  {s.At:yyyy-MM-dd HH:mm}  {s.Kind}");
                if (slots.Count > 40) sb.AppendLine($"  …（其余 {slots.Count - 40} 个省略）");

                var next = BackupPlanner.NextRun(policy, now);
                sb.AppendLine(next is null ? "下次执行：无" : $"下次执行：{next:yyyy-MM-dd HH:mm}");

                var existing = BackupPlanner.Schedule(policy, now.AddDays(-30), now);
                var prune = BackupPlanner.Prune(existing, policy);
                sb.AppendLine();
                sb.AppendLine($"保留清理预览（按过去 30 天槽位演示）：保留全量 {prune.RetainedFulls} 份、增量 {prune.RetainedIncrs} 份，过期 {prune.Expired.Count} 个：");
                foreach (var e in prune.Expired.Take(10))
                    sb.AppendLine($"  过期 {e.Kind}：{e.At:yyyy-MM-dd HH:mm}");

                output.Text = sb.ToString();
                status.Text = "计划已生成。挂到任务中心后到点自动执行。";   // 发现153：文案归真
            }
            catch (Exception ex)
            {
                status.Text = HumanError.Say(ex, "生成失败");
            }
        }

        var row1 = new FlowPanel { Spacing = 8 };
        row1.Children.Add(Labeled("全量间隔（小时）", fullBox));
        row1.Children.Add(Labeled("增量间隔（小时）", incrBox));
        row1.Children.Add(Labeled("保留全量份数", retainBox));
        var row2 = new FlowPanel { Spacing = 8 };
        row2.Children.Add(anchorBox);
        row2.Children.Add(runBtn);

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = "生成未来 7 天的备份槽位计划与保留清理预览；挂到任务中心后到点自动执行（执行走任务中心分派，结果落备份账）。",
            FontSize = AntTokens.FontMinor,
            Foreground = Ant.TextSub,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(row1);
        panel.Children.Add(row2);
        panel.Children.Add(output);
        panel.Children.Add(mountBtn);   // 发现153：挂到任务中心
        panel.Children.Add(schedStatus);
        panel.Children.Add(new ScrollViewer { Content = schedList, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(BuildHistoryTable(info.Db.Length > 0 ? info.Db : info.Profile.Database));   // 发现302原型：历史执行表
        panel.Children.Add(status);
        return panel;
    }

    /// <summary>发现153：已挂备份计划列表（Kind=backup），带停用 / 启用 / 删除，操作落 AppLog。
    /// 发现302原型：计划条目改卡片式——名称行＋状态徽标＋元信息行，一眼看清启用状态与下次执行。</summary>
    private static void RefreshSched(StackPanel list, string db, TextBlock status)
    {
        list.Children.Clear();
        var entries = SqlScheduler.List().Where(e => e.Kind == "backup" && e.Db == db).ToList();
        if (entries.Count == 0)
        {
            list.Children.Add(new TextBlock
            {
                Text = "还没有挂载备份计划。填好策略后点「挂到任务中心」。",
                FontSize = AntTokens.FontMinor,
                Foreground = Ant.TextSub,
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }
        foreach (var e in entries)
        {
            // 发现302原型：计划卡片——名称＋状态徽标，元信息行（频率 · 下次执行）
            var card = new Border
            {
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusLg),
                BorderThickness = new Thickness(1),
                BorderBrush = Ant.Border,
                Background = (Brush?)Application.Current.Resources["AntCard"],
            };
            var col = new StackPanel { Spacing = 4 };
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            nameRow.Children.Add(new TextBlock
            {
                Text = e.Name,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FontSize = AntTokens.FontBody,
                VerticalAlignment = VerticalAlignment.Center,
            });
            nameRow.Children.Add(MakeBadge(e.Enabled ? "启用" : "已停用", e.Enabled));
            col.Children.Add(nameRow);
            col.Children.Add(new TextBlock
            {
                Text = $"每 {e.IntervalMinutes / 60.0:0.#} 小时 · 下次 {e.NextRunAt:MM-dd HH:mm}",
                FontSize = AntTokens.FontMinor,
                Foreground = Ant.TextSub,
                TextWrapping = TextWrapping.Wrap,
            });
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var toggleBtn = new Button
            {
                Content = e.Enabled ? "停用" : "启用",
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
                Padding = new Thickness(10, 2, 10, 2),
                FontSize = AntTokens.FontMinor,
            };
            var delBtn = new Button
            {
                Content = "删除",
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
                Padding = new Thickness(10, 2, 10, 2),
                FontSize = AntTokens.FontMinor,
                Foreground = Ant.Error,
            };
            var entryId = e.Id;
            var wasEnabled = e.Enabled;
            toggleBtn.Click += (_, _) =>
            {
                SqlScheduler.Update(entryId, null, null, null, null, !wasEnabled);
                AppLog.Write($"[备份计划] {(wasEnabled ? "停用" : "启用")} entry={entryId}");
                status.Text = wasEnabled ? "已停用：到点不再执行，可再启用。" : "已启用：到点恢复自动执行。";
                RefreshSched(list, db, status);
            };
            delBtn.Click += (_, _) =>
            {
                SqlScheduler.Delete(entryId);
                AppLog.Write($"[备份计划] 删除 entry={entryId}");
                status.Text = "已删除该备份计划。";
                RefreshSched(list, db, status);
            };
            btnRow.Children.Add(toggleBtn);
            btnRow.Children.Add(delBtn);
            col.Children.Add(btnRow);
            card.Child = col;
            list.Children.Add(card);
        }
    }

    /// <summary>发现302原型：状态徽标——正常绿 / 停用红，圆角胶囊样式。</summary>
    private static Border MakeBadge(string text, bool ok)
    {
        return new Border
        {
            Padding = new Thickness(8, 1, 8, 1),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusBadge),
            Background = ok ? (Brush?)Ant.SuccessBg : (Brush?)Ant.ErrorBg,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = AntTokens.FontCaption,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ok ? (Brush?)Ant.Success : (Brush?)Ant.Error,
            },
        };
    }

    /// <summary>发现302原型：历史执行表（最近 5 次）——开始时间 · 类型 · 体积 · 结果，结果列带红绿圆点。</summary>
    private static UIElement BuildHistoryTable(string db)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock
        {
            Text = "历史执行（最近 5 次）",
            FontSize = AntTokens.FontCaption,
            Foreground = Ant.TextSub,
        });
        var entries = BackupHistory.All().Where(h => h.Db == db).Take(5).ToList();
        if (entries.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "还没有执行记录；手动备份或到点自动执行后在这里回看。",
                FontSize = AntTokens.FontMinor,
                Foreground = Ant.TextSub,
                TextWrapping = TextWrapping.Wrap,
            });
            return panel;
        }

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        string[] headers = { "开始时间", "类型", "体积", "结果" };
        for (int c = 0; c < 4; c++)
        {
            var head = new TextBlock
            {
                Text = headers[c],
                FontSize = AntTokens.FontMinor,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Ant.TextSub,
            };
            head.SetValue(Grid.ColumnProperty, c);
            var headCell = new Border
            {
                Padding = new Thickness(0, 4, 0, 4),
                Background = Ant.HeadBg,
                Child = head,
            };
            Grid.SetColumn(headCell, c);
            grid.Children.Add(headCell);
        }
        for (int r = 0; r < entries.Count; r++)
        {
            var e = entries[r];
            grid.RowDefinitions.Add(new RowDefinition());
            var time = new TextBlock { Text = e.Time, FontSize = AntTokens.FontMinor, FontFamily = new FontFamily("Consolas") };
            var kind = new TextBlock { Text = e.Kind, FontSize = AntTokens.FontMinor };
            var size = new TextBlock { Text = e.SizeBytes > 0 ? Core.HumanSize.Of(e.SizeBytes) : "—", FontSize = AntTokens.FontMinor, FontFamily = new FontFamily("Consolas") };
            var resultRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = e.Ok ? Ant.Success : Ant.Error, VerticalAlignment = VerticalAlignment.Center };
            var msg = e.Ok ? "成功" : $"失败：{e.Message.Split('\n')[0].Trim()}";
            if (msg.Length > 40) msg = msg[..40] + "…";
            resultRow.Children.Add(dot);
            resultRow.Children.Add(new TextBlock { Text = msg, FontSize = AntTokens.FontMinor, TextWrapping = TextWrapping.Wrap });
            var cells = new Microsoft.UI.Xaml.UIElement[] { time, kind, size, resultRow };
            for (int c = 0; c < 4; c++)
            {
                var cell = new Border { Padding = new Thickness(0, 4, 0, 4), Child = cells[c] };
                Grid.SetColumn(cell, c);
                Grid.SetRow(cell, r + 1);
                grid.Children.Add(cell);
            }
        }
        panel.Children.Add(grid);
        return panel;
    }
}