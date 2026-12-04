using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TaoDBM.Core;

namespace TaoDBM.UI;

/// <summary>结果网格右键菜单（批次E，2026-11-20 老板令「全覆盖」）：列头/单元格右键 →
/// 「分析本列」（计数/非空/去重/TopN，数值列附 min/max/avg，CellAnalysis 纯逻辑 LogicTest 已覆盖）→
/// 「钉住到看板」（KanbanPinStore 持久化，可设定时刷新间隔，到期重跑由任务中心/流式底座承接）。
/// 整改二批 #03（2026-11-23）：数据单元格追加「复制该行 / 复制该单元格 / 复制全部」，
/// TSV 格式（ResultGridOps，Excel 可直贴），单次上限 10000 行。
/// 本类只挂菜单与弹层，不碰主窗口逻辑；sourceSql 为空（浏览页等无归属语句）时只出分析与复制。</summary>
public static class ResultGridMenu
{
    /// <summary>给表头或行单元格挂右键菜单；host 须已入可视树（XamlRoot 就绪）。
    /// rowIdx 非空＝数据单元格（追加复制项）；空＝表头（只分析/钉住）。
    /// 整改三批三-10（2026-11-24 老板令「抓紧时间」）：owner/info 齐备时追加设计助手两入口——
    /// 图表规范（本结果快照预填）与表单构建（当前连接上下文），免开对话框再找入口。
    /// P0 就地编辑（2026-11-25）：onEditRow/onDeleteRow 提供时追加「编辑该行（弹窗）/删除该行」——
    /// 单击行不再弹编辑窗后，弹窗全口径从右键进。
    /// 修红（2026-12-01 老板质问「行编辑还是弹窗」定谳）：原「✎ 就地编辑」名不副实——接的是 onEditRow 整行弹窗。
    /// 现拆两条通道：onCellEdit 提供「✎ 就地编辑」（双击同口径，TextBox 原地改）；onEditRow 改挂「▤ 编辑该行（弹窗）」。
    /// onSetCellNull 同批接通：右键「∅ 置为 NULL」由空壳改直提 NULL（WorkTab 侧 UPDATE，留痕账同口径）。</summary>
    public static void Attach(FrameworkElement host, QueryResult r, int colIdx, string? sourceSql, string? engine, int? rowIdx = null,
        MainWindow? owner = null, NodeInfo? info = null, Action<int>? onEditRow = null, Action<int>? onDeleteRow = null,
        Action<int, int, Border>? onCellEdit = null, Action<int, int>? onSetCellNull = null)
    {
        if (colIdx < 0 || colIdx >= r.Columns.Count) return;
        var menu = new MenuFlyout();
        if (rowIdx is int ri)
        {
            // 原型205：复制分组（含 JSON/CSV/SQL/Markdown 一级直达）——分组间加分隔线
            // 全站图标批（2026-12-03 老板令）：命中动词家族的符号前缀（📋/▦/🗄/✎/▤/🗑）摘除，统一换左置图标；「{ }」「∅」为格式/语义标记保留
            menu.Items.Add(MenuItem("复制", () => CopyCell(r, ri, colIdx)));
            menu.Items.Add(MenuItem("{ } 复制为 JSON", () => CopyAsJson(r, ri, colIdx)));
            menu.Items.Add(MenuItem("复制为 CSV", () => CopyRows(r, new[] { ri })));
            menu.Items.Add(MenuItem("复制为 SQL INSERT", () => CopyAsInsert(r, new[] { ri }, engine)));
            menu.Items.Add(new MenuFlyoutSeparator());
            // 原型205：单元格分组——置 NULL / 就地编辑 / 按此值筛选
            // 修红 2026-12-01：「✎ 就地编辑」改接 onCellEdit（与双击同口径，TextBox 原地改）；
            // 整行弹窗保留为「编辑该行（弹窗）」（大字段/二进制列的编辑入口）
            menu.Items.Add(MenuItem("∅ 置为 NULL", () => SetCellNull(r, ri, colIdx, onSetCellNull)));
            if (onCellEdit != null) menu.Items.Add(MenuItem("就地编辑", () => onCellEdit(ri, colIdx, (Border)host)));
            menu.Items.Add(new MenuFlyoutSeparator());
            // 原型205：行分组
            if (onEditRow != null) menu.Items.Add(MenuItem("编辑该行（弹窗）", () => onEditRow(ri)));
            menu.Items.Add(MenuItem("删除该行", () => onDeleteRow?.Invoke(ri)));
            if (onEditRow != null || onDeleteRow != null)
                menu.Items.Add(new MenuFlyoutSeparator());
        }
        menu.Items.Add(MenuItem("分析本列", () => ShowAnalysis(host, r, colIdx, owner)));
        if (!string.IsNullOrWhiteSpace(sourceSql))
        {
            // 页签化对账批：钉住到看板的定时刷新轻选择改右键菜单内联子菜单，不再弹窗打断
            // 全站图标批：钉=图钉 E718、定时刷新间隔=时钟 E823
            var pinSub = new MenuFlyoutSubItem { Text = "钉住到看板" };
            ButtonIcons.Apply(pinSub);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(pinSub, "Menu_钉住到看板");
            foreach (var (label, interval) in new[]
            {
                ("仅钉住（不自动刷新）", 0), ("每 5 秒", 5), ("每 30 秒", 30), ("每 1 分钟", 60), ("每 5 分钟", 300),
            })
            {
                var it = new MenuFlyoutItem { Text = label };
                ButtonIcons.Apply(it);
                it.Icon ??= ButtonIcons.Make("\uE823");   // 「每 X」无动词命中，统一挂时钟
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(it, $"Menu_钉住到看板_{label}");
                it.Click += (_, _) => PinToKanban(r, colIdx, sourceSql, engine, interval);
                pinSub.Items.Add(it);
            }
            menu.Items.Add(pinSub);
            menu.Items.Add(MenuItem("钉到报表页", () => PinToReportPage(r, colIdx, sourceSql, engine, info, owner)));   // ㉘：点选出图即钉住
        }
        if (owner is not null && info is not null)
        {
            menu.Items.Add(MenuItem("设计助手：图表规范（带本结果）", () => owner.OpenPanelTab("设计助手 · 图表规范", () => DesignAssistDialog.BuildPanel(owner, info, last: r))));   // 三-10：结果快照直进图表输入
            menu.Items.Add(MenuItem("设计助手：表单构建", () => owner.OpenPanelTab("设计助手 · 表单构建", () => DesignAssistDialog.BuildPanel(owner, info))));   // 三-10：连接上下文进表单构建
            // S20 修红（2026-11-28）：原在此逐格落「grid-context entry」——菜单按格挂接，8 行网格一次渲染刷几十条同文日志，
            // 把 [执行账] 挤出走查 tail 统计窗（run 46026058698 实锤 34 条刷屏）；无任何断言依赖，删除
        }
        menu.PinTheme();
        host.ContextFlyout = menu;
    }

    static void CopyCell(QueryResult r, int rowIdx, int colIdx)
    {
        var row = r.Rows[rowIdx];
        SetClipboard(Exporter.DisplayFormat(colIdx < row.Length ? row[colIdx] : null));   // 格8：复制单元格与网格显示口径一致
    }

    /// <summary>原型205：复制为 JSON——单值走 JSON 字符串字面量；行级 JSON 由 Exporter.Json 承担（发现150 同源）。</summary>
    static void CopyAsJson(QueryResult r, int rowIdx, int colIdx)
    {
        var row = r.Rows[rowIdx];
        object? v = colIdx < row.Length ? row[colIdx] : null;
        string s = v is null or DBNull ? "null" : System.Text.Json.JsonSerializer.Serialize(Exporter.DisplayFormat(v));
        SetClipboard(s);
        AppLog.Write("[网格复制] as=json cell");
    }

    /// <summary>原型205：置为 NULL——修红 2026-12-01 接通：onSetCellNull 提供时由 WorkTab 侧直提 NULL
    /// （UPDATE 单列＝NULL，留痕账与就地编辑同口径）；未接通（浏览详情等只读场景）时不动数据，只落账提示。</summary>
    static void SetCellNull(QueryResult r, int rowIdx, int colIdx, Action<int, int>? onSetCellNull)
    {
        if (onSetCellNull is null)
        {
            AppLog.Write($"[网格] 置NULL col={r.Columns[colIdx]} row={rowIdx}（只读场景无编辑通道，未改动）");
            return;
        }
        AppLog.Write($"[网格] 置NULL col={r.Columns[colIdx]} row={rowIdx}（走就地编辑通道）");
        onSetCellNull(rowIdx, colIdx);
    }

    static void CopyRows(QueryResult r, IEnumerable<int> rowIndices)
    {
        int n = rowIndices.Count();
        if (n > ResultGridOps.CopyRowLimit) rowIndices = rowIndices.Take(ResultGridOps.CopyRowLimit);
        SetClipboard(ResultGridOps.ToTsv(r.Columns, r.Rows, rowIndices));
        AppLog.Write($"[网格复制] rows={Math.Min(n, ResultGridOps.CopyRowLimit)}");
    }

    /// <summary>批次二格4：复制为 INSERT——表名取结果集标题（浏览页即表名），标识符引用按引擎方言出口；
    /// 修红批4方言族：值字面量按当前连接引擎生成（TRUE/FALSE、X'' 对 SQL Server/Oracle/PG 非通用）。</summary>
    static void CopyAsInsert(QueryResult r, IEnumerable<int> rowIndices, string? engineName)
    {
        int n = rowIndices.Count();
        if (n > ResultGridOps.CopyRowLimit) rowIndices = rowIndices.Take(ResultGridOps.CopyRowLimit);
        string table = TableOfTitle(r.Title);   // 批8：复合标题（如「表 · 结构」）取「 · 」前段，不再整句当表名
        var engine = EngineInfo.TryParse(engineName, out var e) ? e : DbEngine.MySQL;
        SetClipboard(ResultGridOps.ToInsertSql(table, r.Columns, r.Rows, rowIndices, engine: engine));
        AppLog.Write($"[网格复制] as=insert rows={Math.Min(n, ResultGridOps.CopyRowLimit)}");
    }

    /// <summary>批8：结果标题转表名——浏览页标题即表名；复合标题取「 · 」前段；空标题回退占位。</summary>
    static string TableOfTitle(string title)
    {
        if (title.Length == 0) return "target_table";
        int sep = title.IndexOf(" · ", StringComparison.Ordinal);
        return sep > 0 ? title[..sep] : title;
    }

    static void SetClipboard(string text)
    {
        var dp = new Windows.ApplicationModel.DataTransfer.DataPackage { RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy };
        dp.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
    }

    static MenuFlyoutItem MenuItem(string text, Action onClick)
    {
        var item = new MenuFlyoutItem { Text = text };
        ButtonIcons.Apply(item);   // 全站图标批：按文案挂左置图标，未命中保持纯文字
        item.Click += (_, _) => { try { onClick(); } catch (Exception ex) { AppLog.Write($"[右键分析] error={ex.Message}"); } };
        return item;
    }

    // 页签化对账批：列概览改页签（对账批拍板项）——主窗口可达时就地入页签，关闭收口；无主窗口上下文时保留弹窗兜底。
    static void ShowAnalysis(FrameworkElement host, QueryResult r, int colIdx, MainWindow? owner)
    {
        if (owner is null) { _ = ShowAnalysisAsync(host, r, colIdx); return; }
        var s = CellAnalysis.Analyze(r, r.Columns[colIdx]);
        owner.OpenPanelTab($"列概览 · {r.Columns[colIdx]}", () => BuildColumnProfilePanel(s, owner));
    }

    /// <summary>页签化对账批：列概览只读面板——计数/TopN 统计就地查看，关闭后页签自行收口。</summary>
    static FrameworkElement BuildColumnProfilePanel(CellAnalysis.Summary s, MainWindow owner)
    {
        var sp = new StackPanel { Spacing = 8, MinWidth = 320, Margin = new Thickness(AntTokens.SpaceMd) };
        sp.Children.Add(new TextBlock { Text = s.Headline, TextWrapping = TextWrapping.Wrap, Foreground = Ant.Text });
        if (s.Top.Count > 0)
        {
            sp.Children.Add(new TextBlock { Text = "TopN（计数降序）", Foreground = Ant.TextSub, FontSize = AntTokens.FontMinor });
            foreach (var (val, cnt) in s.Top)
                sp.Children.Add(new TextBlock
                {
                    Text = $"{val} × {cnt}",
                    Foreground = Ant.Text,
                    Margin = new Thickness(12, 0, 0, 0),
                });
        }
        var closeBtn = new Button
        {
            Content = "关闭",
            BorderThickness = new Thickness(1),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
            Padding = new Thickness(10, 4, 10, 4),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(closeBtn, "colprof-close");
        sp.Children.Add(closeBtn);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(sp, "panel-colprof");
        closeBtn.Click += (_, _) => owner.ClosePanelTab(sp);
        return sp;
    }

    static async Task ShowAnalysisAsync(FrameworkElement host, QueryResult r, int colIdx)
    {
        if (host.XamlRoot is null) return;
        var s = CellAnalysis.Analyze(r, r.Columns[colIdx]);
        var sp = new StackPanel { Spacing = 8, MinWidth = 320 };
        sp.Children.Add(new TextBlock { Text = s.Headline, TextWrapping = TextWrapping.Wrap, Foreground = Ant.Text });
        if (s.Top.Count > 0)
        {
            sp.Children.Add(new TextBlock { Text = "TopN（计数降序）", Foreground = Ant.TextSub, FontSize = AntTokens.FontMinor });
            foreach (var (val, cnt) in s.Top)
                sp.Children.Add(new TextBlock
                {
                    Text = $"{val} × {cnt}",
                    Foreground = Ant.Text,
                    Margin = new Thickness(12, 0, 0, 0),
                });
        }
        var dlg = new ContentDialog
        {
            Title = $"「{r.Columns[colIdx]}」列概览",
            Content = new ScrollViewer { Content = sp, MaxHeight = 420 },
            CloseButtonText = "关闭",
            XamlRoot = host.XamlRoot,
        };
        await dlg.ShowThemedAsync();
    }

    // 页签化对账批：钉住到看板改右键菜单内联子菜单后，定时刷新间隔由菜单项直选，弹窗取消
    static void PinToKanban(QueryResult r, int colIdx, string sourceSql, string? engine, int interval)
    {
        var column = r.Columns[colIdx];
        var pinId = PinIdOf(sourceSql, column);
        KanbanPinStore.Upsert(new KanbanPinStore.Pin(
            pinId, $"{column} · {Summarize(sourceSql)}", sourceSql, engine ?? "未知",
            CellAnalysis.ToChart(r, column).ChartId, interval, DateTimeOffset.UtcNow));
        AppLog.Write($"[看板] 钉住 pin={pinId} col={column}");   // 走查 S26 实效断言锚点
    }

    /// <summary>同 SQL 同列 → 同一 PinId：重复钉住即更新（改间隔/换标题），不堆重复卡片。</summary>
    internal static string PinIdOf(string sql, string column)
    {
        long h = 17;
        foreach (var c in sql) { h = h * 31 + c; }
        foreach (var c in column) { h = h * 31 + c; }
        return $"pin-{h & 0x7FFFFFFF:X8}";
    }

    /// <summary>㉘ 钉到报表页（2026-11-25 设计稿冻结）：点选列名即出图——RecommendType 自动选型，卡上可手动切换图型与聚合列。
    /// 发现68：钉住成功状态栏上屏反馈，不再只落日志。</summary>
    static void PinToReportPage(QueryResult r, int colIdx, string sourceSql, string? engine, NodeInfo? info, MainWindow? owner = null)
    {
        string column = r.Columns[colIdx];
        string type = ChartSpecBuilder.RecommendType(r, column);
        string cardId = "rp-" + PinIdOf(sourceSql, column)[4..];   // 同 SQL 同列同卡：重复钉住即更新
        ReportPageStore.Upsert(new ReportPageStore.Card(
            cardId, $"{column} · {Summarize(sourceSql)}", sourceSql, engine ?? "SQLite", column, type, info?.Db, DateTimeOffset.UtcNow));
        AppLog.Write($"[报表页] 钉住 卡={cardId} 列={column} 型={type}");   // ㉘ 落账锚点
        owner?.SetStatus($"已钉到报表页：{column}（打开工具 → 报表页查看）");   // 发现68：上屏反馈
    }

    static string Summarize(string sql)
    {
        var t = sql.Trim();
        if (t.Length <= 32) return t;
        return t[..32] + "…";
    }
}
