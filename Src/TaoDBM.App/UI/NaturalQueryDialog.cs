using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TaoDBM.Core;

namespace TaoDBM.UI;

/// <summary>自然语言问库（设计稿 §9）：中文问题 → 确定性解析成 SELECT → 人确认后才动库。
/// SQL 只读预览；「在编辑器打开」带去查询编辑器继续改；「直接执行」走 §7 危险拦截闸再执行。
/// 第三块接线（2026-11-20 23:29 老板令）：答案层序＝拒答层先行 → 记忆召回（喂过的题毫秒级命中）→
/// 规则层兜底 →（阶段 1）模型；对象锚定自动定位目标表（手选保留为兜底）；来源徽标可见可溯；
/// 出口校验引用表必须真实存在，不存在即打回；规则层结果经人工确认回写记忆（Record/Confirm）。
/// 解析不了的问题如实报原因，不猜测、不拼凑（P-3：纯本地，不调外部模型）。</summary>
public static class NaturalQueryDialog
{
    public static FrameworkElement BuildPanel(MainWindow owner, NodeInfo info)
    {
        var prov = info.Provider ?? ProviderFactory.Create(info.Profile);
        string db = info.Db.Length > 0 ? info.Db : info.Profile.Database;

        // 表选择：表节点直接带入；库节点列全表（审查黄5：表列表异步拉取后回填，先出骨架不再卡 UI 线程）
        List<string> tables = new();
        var tableBox = new ComboBox { MinWidth = 260, PlaceholderText = "选择要问的表", Header = "目标表" };   // 问库专项走查（2026-12-02 老板令）：走查脚本按 AutomationId 锚定
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(tableBox, "nlq-table");
        _ = FillTablesAsync();
        async Task FillTablesAsync()
        {
            List<string> fetched;
            try { fetched = await prov.GetChildren(db); }
            catch (Exception ex) { AppLog.Debug($"[问库] 表列表拉取失败：{ex.Message}"); fetched = new List<string>(); }   // 审查黄3：静默补痕
            tables.AddRange(fetched);
            foreach (var t in fetched) tableBox.Items.Add(t);
            if (info.Kind == NodeKind.Table && fetched.Contains(info.Name)) tableBox.SelectedItem = info.Name;
            else if (fetched.Count > 0) tableBox.SelectedIndex = 0;
        }

        var questionBox = new TextBox
        {
            Header = "你的问题（中文）",
            PlaceholderText = "例如：上个月金额最大的三笔订单是多少？",
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(questionBox, "nlq-question");

        // 来源徽标（记忆/规则/拒答/打回）：可见可溯，与问库界面稿 v3 徽标口径一致
        var sourceBadge = new TextBlock
        {
            FontSize = AntTokens.FontMinor,
            Foreground = Ant.TextSub,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(sourceBadge, "nlq-badge");

        var interpretText = new TextBlock { FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(interpretText, "nlq-interpret");
        var sqlBox = new TextBox
        {
            Header = "SQL 预览（只读，确认后再执行）",
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            FontSize = AntTokens.FontMinor,
            MinHeight = 64,
            AcceptsReturn = true,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(sqlBox, "nlq-sql");
        var resultHost = new StackPanel { Spacing = 6 };

        var openBtn = new Button { Content = "在编辑器打开", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), FontSize = AntTokens.FontMinor, IsEnabled = false };
        var runBtn = new Button { Content = "直接执行", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), FontSize = AntTokens.FontMinor, IsEnabled = false };
        var askBtn = new Button { Content = "问一下", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusPill), FontSize = AntTokens.FontMinor };
        // 人工闸：规则层结果经确认回写记忆（Record confirmed），下次相似问法走记忆毫秒级命中
        var rememberBtn = new Button { Content = "记入记忆", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), FontSize = AntTokens.FontMinor, IsEnabled = false, Visibility = Visibility.Collapsed };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(openBtn, "nlq-open");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(runBtn, "nlq-run");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(askBtn, "nlq-ask");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(rememberBtn, "nlq-remember");

        NLQueryResult? last = null;

        // 已连接对象 specs（表名级）：对象锚定定位与出口校验共用；列级信号由规则层取列后自然覆盖
        List<MultiTableSpec> Specs() => tables.Select(t => new MultiTableSpec(t, Array.Empty<ColumnSpec>())).ToList();

        void SetSource(string text, Microsoft.UI.Xaml.Media.SolidColorBrush color)
        {
            sourceBadge.Text = text.Length > 0 ? $"来源：{text}" : "";
            sourceBadge.Foreground = color;
        }

        askBtn.Click += async (_, _) =>
        {
            resultHost.Children.Clear();
            interpretText.Text = "";
            sqlBox.Text = "";
            openBtn.IsEnabled = false;
            runBtn.IsEnabled = false;
            rememberBtn.Visibility = Visibility.Collapsed;
            rememberBtn.IsEnabled = false;
            SetSource("", Ant.TextSub);
            var q = questionBox.Text?.Trim() ?? "";
            if (q.Length == 0)
            {
                interpretText.Text = "请先输入问题。";
                interpretText.Foreground = Ant.Warn;
                return;
            }

            // ① 拒答层先行：命中即拒，不进召回、不进规则层（B0 词表 v2，17 陷阱全命中零误伤）
            var refuse = QaRefuseLayer.Inspect(q);
            if (refuse.Refused)
            {
                SetSource("🛑 拒答", Ant.Error);
                interpretText.Text = refuse.Reply;
                interpretText.Foreground = Ant.Error;
                return;
            }

            // ② 记忆召回：喂过的题毫秒级命中（engine 过滤防跨方言误召回）
            if (QaRuntime.Memory.Recall(q, prov.Profile.Engine.ToString()) is { } hit)
            {
                SetSource($"记忆 · 相似度 {hit.Score:P0}", Ant.Success);
                interpretText.Text = "这道题喂过，直接从记忆出答案（毫秒级命中）。";
                interpretText.Foreground = Ant.TextSub;
                last = new NLQueryResult(true, hit.Entry.Sql, "记忆召回：相似问法已确认过答案。", "high");
                sqlBox.Text = hit.Entry.Sql;
                openBtn.IsEnabled = true;
                runBtn.IsEnabled = true;
                return;
            }

            // ③ 对象锚定：自动定位目标表（手选保留为兜底与覆盖手段）
            var located = QaSchemaLocator.Locate(q, Specs());
            if (located.Count > 0 && tables.Contains(located[0].Table.Name))
                tableBox.SelectedItem = located[0].Table.Name;

            if (tableBox.SelectedItem is not string table || table.Length == 0)
            {
                interpretText.Text = "没定位到目标表，请手动选择要问的表。";
                interpretText.Foreground = Ant.Warn;
                return;
            }
            List<ColumnSpec> cols;
            try { cols = await prov.GetColumns(db, table); }
            catch (Exception ex)
            {
                interpretText.Text = HumanError.Say(ex, "读取表结构失败");
                interpretText.Foreground = Ant.Warn;
                return;
            }

            // ④ 规则层兜底（阶段 1 未接模型层前，未喂养题走确定性解析）
            var r = NaturalLanguageQuery.Ask(q, table, cols, prov.Profile.Engine);
            if (!r.Ok)
            {
                SetSource("未命中", Ant.TextSub);
                interpretText.Text = "解析不了这个问题：" + r.UnsupportedReason;
                interpretText.Foreground = Ant.Warn;
                return;
            }

            // ⑤ 出口校验：SQL 引用的表必须真实存在，不存在即打回（防幻觉/限范围）
            var exit = QaSchemaLocator.ValidateExit(r.Sql, Specs());
            if (!exit.Ok)
            {
                SetSource("打回", Ant.Warn);
                interpretText.Text = "出口校验没过：" + exit.Reason;
                interpretText.Foreground = Ant.Warn;
                return;
            }

            last = r;
            SetSource("规则", Ant.Primary);
            interpretText.Text = $"{r.Interpretation}（把握：{(r.Confidence == "high" ? "较高" : "较低，请核对 SQL")}）";
            interpretText.Foreground = r.Confidence == "high" ? Ant.TextSub : Ant.Warn;
            sqlBox.Text = r.Sql;
            openBtn.IsEnabled = true;
            runBtn.IsEnabled = true;
            rememberBtn.Visibility = Visibility.Visible;
            rememberBtn.IsEnabled = true;
        };

        rememberBtn.Click += (_, _) =>
        {
            if (last is not { Ok: true } r) return;
            var q = questionBox.Text?.Trim() ?? "";
            var e = QaRuntime.Memory.Record(q, r.Sql, prov.Profile.Engine, "rule", confirmed: true, note: "问库面板人工确认回写");
            if (e is null)
            {
                SetSource("回写被拒", Ant.Warn);
                interpretText.Text = "这条没记入记忆（问题或答案含疑似凭据内容，按安全口径拒绝入库）。";
                interpretText.Foreground = Ant.Warn;
                return;
            }
            rememberBtn.IsEnabled = false;
            SetSource("已记入记忆", Ant.Success);
        };

        openBtn.Click += (_, _) =>
        {
            if (last is not { Ok: true } r) return;
            owner.OpenQueryTab(info, r.Sql);
        };

        runBtn.Click += (_, _) => _ = RunAsync();

        async Task RunAsync()
        {
            if (last is not { Ok: true } r || tableBox.SelectedItem is not string tbl) return;
            // 出口校验对接执行链：记忆/规则来源的 SQL 执行前同样过闸（引用表必须真实存在）
            var exit = QaSchemaLocator.ValidateExit(r.Sql, Specs());
            if (!exit.Ok)
            {
                resultHost.Children.Clear();
                resultHost.Children.Add(new TextBlock { Text = "出口校验没过：" + exit.Reason, FontSize = AntTokens.FontMinor, Foreground = Ant.Warn, TextWrapping = TextWrapping.Wrap });
                return;
            }
            var gate = await RiskySqlInterceptDialog.GateAsync(owner, prov, db, r.Sql);
            if (!gate.Proceed) return;
            try
            {
                var list = await prov.Execute(db, gate.SqlToRun);
                var qr = list.LastOrDefault();
                resultHost.Children.Clear();
                if (qr is null) return;
                if (qr.HasRows)
                {
                    resultHost.Children.Add(new TextBlock { Text = $"查询结果（{qr.Rows.Count} 行，{qr.Elapsed.TotalMilliseconds:F0} ms）：", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub });
                    resultHost.Children.Add(new ScrollViewer
                    {
                        MaxHeight = 260,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = GridBuilder.Build(qr, null, r.Sql, prov.EngineName),
                    });
                }
                else
                {
                    resultHost.Children.Add(new TextBlock { Text = qr.Message.Length > 0 ? qr.Message : "执行完成，没有返回行。", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap });
                }
            }
            catch (Exception ex)
            {
                resultHost.Children.Clear();
                resultHost.Children.Add(new TextBlock { Text = HumanError.Say(ex, "执行失败"), FontSize = AntTokens.FontMinor, Foreground = Ant.Error, TextWrapping = TextWrapping.Wrap });
            }
        }

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(tableBox);
        var qRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        questionBox.MinWidth = 420;
        qRow.Children.Add(questionBox);
        qRow.Children.Add(askBtn);
        qRow.VerticalAlignment = VerticalAlignment.Bottom;
        panel.Children.Add(qRow);
        var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        badgeRow.Children.Add(sourceBadge);
        badgeRow.Children.Add(interpretText);
        panel.Children.Add(badgeRow);
        panel.Children.Add(sqlBox);
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        btnRow.Children.Add(openBtn);
        btnRow.Children.Add(runBtn);
        btnRow.Children.Add(rememberBtn);
        panel.Children.Add(btnRow);
        // 对齐批：结果区上釉面卡底（随主题换肤），与原型卡片质感一致
        panel.Children.Add(new Border { Padding = new Thickness(10, 8, 10, 8), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusLg), BorderThickness = new Thickness(1), BorderBrush = Ant.Border, Background = (Microsoft.UI.Xaml.Media.Brush?)Microsoft.UI.Xaml.Application.Current.Resources["AntCard"], Child = resultHost });

        return new ScrollViewer { Content = panel, MaxHeight = 620, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
