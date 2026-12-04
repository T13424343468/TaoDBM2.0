using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaoDBM.Core;

namespace TaoDBM.UI;

/// <summary>一键诊断对话框：面向连接 / 库的只读体检入口，把闲置引擎接到真实使用路径上。
/// 内容：连通性与版本、对象规模、锁等待与死锁检出（LockAnalyzer）、数据体检抽样（DataHealthCheck）、
/// SQL 执行计划诊断（ExplainPlanEngine）。全部只读；发现的阻塞会话只生成 KILL 草稿，
/// 以初始 SQL 打开查询窗口，由用户确认后才执行，不静默改库。</summary>
public static class DiagnosticsDialog
{
    public static FrameworkElement BuildPanel(MainWindow owner, NodeInfo info)
    {
        var profile = info.Profile;
        var prov = info.Provider ?? ProviderFactory.Create(profile);
        var status = new TextBlock { FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap };
        var report = new StackPanel { Spacing = 10 };
        var planReport = new StackPanel { Spacing = 10 };
        var lockReport = new StackPanel { Spacing = 6 };
        var slowListPanel = new StackPanel { Spacing = 4 };
        var poolPanel = new StackPanel { Spacing = 6 };
        var procPanel = new StackPanel { Spacing = 6 };
        var varPanel = new StackPanel { Spacing = 6 };
        var statPanel = new StackPanel { Spacing = 6 };

        var runBtn = new Button { Content = "开始诊断", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        var sqlBox = new TextBox
        {
            PlaceholderText = "粘贴一条 SELECT / UPDATE 等 SQL，跑执行计划并标注瓶颈",
        };
        var planBtn = new Button { Content = "诊断这条 SQL", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };

        runBtn.Click += async (_, _) => await RunDiagAsync(owner, info, prov, report, status);
        planBtn.Click += async (_, _) => await RunPlanAsync(prov, CurrentDb(info), sqlBox.Text, planReport, status);

        var topBar = new FlowPanel { Spacing = 8 };
        topBar.Children.Add(runBtn);

        var sqlRow = new FlowPanel { Spacing = 8 };
        sqlRow.Children.Add(sqlBox);
        sqlRow.Children.Add(planBtn);

        // 发现312老板令：照原型重排页签——慢查询 / 锁等待 / 连接池 / 会话 四页签前置；
        // 既有体检 / 变量 / 状态内容保留在后不丢功能。各页签口径不变，只动结构。
        var slowTabContent = new StackPanel { Spacing = 10 };
        slowTabContent.Children.Add(new TextBlock
        {
            Text = "慢查询清单来自本机查询历史逐条静态体检；耗时与扫描行数以引擎侧慢日志为准，本机历史无此口径，如实不估算。下方粘贴 SQL 可跑执行计划诊断（只跑 EXPLAIN，不改数据）。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ant.TextSub,
            FontSize = AntTokens.FontMinor,
        });
        slowTabContent.Children.Add(sqlRow);
        slowTabContent.Children.Add(new ScrollViewer { Content = planReport, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        AddSection(slowTabContent, "最近语句静态体检（本机查询历史）");
        slowTabContent.Children.Add(new ScrollViewer { Content = slowListPanel, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var slowTab = new TabViewItem { Header = "慢查询", IsClosable = false, Content = slowTabContent };

        var lockTabContent = new StackPanel { Spacing = 10 };
        lockTabContent.Children.Add(new TextBlock
        {
            Text = "锁等待与死锁检出（LockAnalyzer）：持锁 → 等待链可视化，被阻塞方标红；发现的阻塞会话只生成 KILL 草稿，确认后才执行。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ant.TextSub,
            FontSize = AntTokens.FontMinor,
        });
        var lockTab = new TabViewItem { Header = "锁等待", IsClosable = false, Content = lockTabContent };
        Func<Task> loadLock = async () =>
        {
            lockReport.Children.Clear();
            status.Text = "锁等待检测中…";
            var dbName = await ResolveDbAsync(prov, info);
            int n = await CheckLocks(owner, info, prov, dbName, lockReport, status);
            lockTab.Header = n > 0 ? $"锁等待 ({n})" : "锁等待";
            status.Text = "锁等待检测完成（只读，未改任何数据）。";
        };
        var lockBtn = new Button { Content = "检测锁等待", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        lockBtn.Click += (_, _) => _ = loadLock();
        lockTabContent.Children.Add(lockBtn);
        lockTabContent.Children.Add(new ScrollViewer { Content = lockReport, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var poolTabContent = new StackPanel { Spacing = 10 };
        poolTabContent.Children.Add(new TextBlock
        {
            Text = "连接池观察卡按进程清单口径只读统计；等待获取连接均值 / 泄漏疑似需引擎侧连接池指标，暂不估算。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ant.TextSub,
            FontSize = AntTokens.FontMinor,
        });
        poolTabContent.Children.Add(new ScrollViewer { Content = poolPanel, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var poolTab = new TabViewItem { Header = "连接池", IsClosable = false, Content = poolTabContent };

        // 发现149：会话页自动刷新开关（默认关，开启后 10 秒一轮，对话框关闭即停）——页签随原型由「进程」更名「会话」
        var autoRefresh = new CheckBox { Content = $"自动刷新（每 {UiBatchB.AutoRefreshSeconds} 秒）" };
        var procTabContent = new StackPanel { Spacing = 6 };
        procTabContent.Children.Add(autoRefresh);
        procTabContent.Children.Add(new ScrollViewer { Content = procPanel, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var procTab = new TabViewItem { Header = "会话", IsClosable = false, Content = procTabContent };

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = "只读体检：连通性 / 版本 / 规模 / 数据抽样体检；锁等待与慢查询诊断已拆独立页签，口径不变。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ant.TextSub,
            FontSize = AntTokens.FontMinor,
        });
        panel.Children.Add(topBar);
        panel.Children.Add(new ScrollViewer
        {
            Content = report,
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        var healthTab = new TabViewItem { Header = "体检", IsClosable = false, Content = panel };

        // 发现149：变量 / 状态页签——运行态观测从体检报告拆出，按引擎口径取数，不支持的引擎如实标注
        var varTab = new TabViewItem { Header = "变量", IsClosable = false, Content = new ScrollViewer { Content = varPanel, MaxHeight = 480, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        var statTab = new TabViewItem { Header = "状态", IsClosable = false, Content = new ScrollViewer { Content = statPanel, MaxHeight = 480, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };

        var tabs = new TabView {};   // WinUI TabView 无 IsAddButtonVisible（云测 run399），加号钮未挂 AddTabButtonClick 不产生行为
        tabs.TabItems.Add(slowTab);
        tabs.TabItems.Add(lockTab);
        tabs.TabItems.Add(poolTab);
        tabs.TabItems.Add(procTab);
        tabs.TabItems.Add(healthTab);
        tabs.TabItems.Add(varTab);
        tabs.TabItems.Add(statTab);

        Func<Task> loadProc = () => LoadProcessesAsync(owner, prov, profile.Engine, ResolveDbAsync(prov, info), procPanel, status);
        var loaded = new HashSet<TabViewItem>();
        var loaders = new Dictionary<TabViewItem, Func<Task>>
        {
            [slowTab] = () => LoadSlowQueriesAsync(slowListPanel, slowTab, status),
            [lockTab] = loadLock,
            [poolTab] = () => LoadPoolAsync(prov, profile.Engine, ResolveDbAsync(prov, info), poolPanel, status, poolTab),
            [procTab] = loadProc,
            [varTab] = () => LoadKeyValuesAsync(prov, profile.Engine, ResolveDbAsync(prov, info), varPanel, status, "变量"),
            [statTab] = () => LoadKeyValuesAsync(prov, profile.Engine, ResolveDbAsync(prov, info), statPanel, status, "状态"),
        };
        tabs.SelectionChanged += async (_, _) =>
        {
            if (tabs.SelectedItem is not TabViewItem item) return;
            if (loaders.TryGetValue(item, out var load) && loaded.Add(item)) await load();
        };

        // 发现149：自动刷新定时器——只在会话页签可见时刷新，对话框关闭即停（无泄漏）
        var refreshTimer = owner.DispatcherQueue.CreateTimer();
        refreshTimer.Interval = TimeSpan.FromSeconds(UiBatchB.AutoRefreshSeconds);
        refreshTimer.Tick += async (_, _) =>
        {
            if (!ReferenceEquals(tabs.SelectedItem, procTab)) return;   // 不在会话页不空跑查询（引用比较避免 CS0252 警告）
            await loadProc();
        };
        autoRefresh.Click += (_, _) =>
        {
            bool on = autoRefresh.IsChecked == true;
            if (on) refreshTimer.Start(); else refreshTimer.Stop();
            AppLog.Write($"[诊断] 会话页自动刷新 {(on ? "开" : "关")}");
        };

        var dlgPanel = new StackPanel { Spacing = 10 };
        dlgPanel.Children.Add(tabs);
        dlgPanel.Children.Add(status);   // 共享状态行：各页签加载 / 诊断结果统一回显

        dlgPanel.Unloaded += (_, _) => refreshTimer.Stop();   // 发现149：页签关闭即停自动刷新，无泄漏（弹窗改页签同口径）
        _ = Safe.RunAsync(() => LoadSlowQueriesAsync(slowListPanel, slowTab, status), "慢查询加载");   // 修红：裸 fire-and-forget 停存异常统一 Safe.RunAsync；首页签默认选中不触发 SelectionChanged，显式加载
        _ = Safe.RunAsync(() => RunDiagAsync(owner, info, prov, report, status), "一键诊断");   // 修红：同上
        return dlgPanel;
    }

    /// <summary>发现149：库名解析——与体检同口径，info 未带库时取第一个可用库。</summary>
    private static async Task<string> ResolveDbAsync(IDbProvider prov, NodeInfo info)
    {
        var dbName = CurrentDb(info);
        if (string.IsNullOrEmpty(dbName) && info.Profile.Engine != DbEngine.SQLite)
        {
            try
            {
                var dbs = await prov.GetDatabases();
                if (dbs.Count > 0) dbName = dbs[0];
            }
            catch { /* 各页签查询会单独报错 */ }
        }
        return dbName;
    }

    /// <summary>发现149：会话页签——MySQL SHOW PROCESSLIST / PG pg_stat_activity / SQL Server sys.dm_exec_sessions；
    /// 行内带终止按钮（复用 LockAnalyzer.KillSql，草稿口径与锁页一致，确认后执行）。</summary>
    private static async Task LoadProcessesAsync(MainWindow owner, IDbProvider prov, DbEngine engine, Task<string> dbNameTask,
        StackPanel panel, TextBlock status)
    {
        panel.Children.Clear();
        status.Text = "会话清单加载中…";
        string? sql = ProcessListSql(engine);
        if (sql is null)
        {
            AddLine(panel, $"{EngineInfo.Name(engine)} 暂无会话清单口径，此页签不适用。");
            status.Text = "";
            return;
        }
        try
        {
            var dbName = await dbNameTask;
            var rs = await prov.Execute(dbName, sql);
            var rows = rs.Count > 0 ? rs[0].Rows : new List<object?[]>();
            AddSection(panel, $"会话清单（{rows.Count} 条）");
            if (rows.Count == 0) AddLine(panel, "✓ 当前无其他活动会话。");
            foreach (var row in rows)
            {
                var sid = S(row[0]);
                AddLine(panel, engine == DbEngine.MySQL
                    ? $"  [{sid}] {S(row[1])}@{S(row[2])} {S(row[4])} {ToLong(row[5])}s {(row.Length > 7 ? S(row[7]) : "")}"
                    : $"  [{sid}] {S(row[1])} {S(row[2])} {S(row[3])} {S(row[4])}");
                var kill = LockAnalyzer.KillSql(sid, engine);
                if (string.IsNullOrEmpty(kill)) continue;
                var killBtn = new Button
                {
                    Content = $"终止 {sid}",
                    FontSize = AntTokens.FontCaption,
                    CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
                    Margin = new Thickness(16, 0, 0, 0),
                };
                killBtn.Click += (_, _) => _ = Safe.RunAsync(() => KillSessionAsync(owner, engine, prov, dbName, sid, status), "终止会话");   // 修红：Safe.RunAsync 口径
                panel.Children.Add(killBtn);
            }
            status.Text = "会话清单加载完成（只读）。";
        }
        catch (Exception ex)
        {
            AddLine(panel, HumanError.Say(ex, "会话清单不可用（权限或版本原因）"), Ant.Warn);
            status.Text = "";
        }
    }

    /// <summary>发现312原型：进程清单口径——MySQL / PG / SQL Server 各自的会话清单只读语句，连接池观察卡与会话页签共用。</summary>
    private static string? ProcessListSql(DbEngine engine) => engine switch
    {
        DbEngine.MySQL => "SHOW FULL PROCESSLIST",
        DbEngine.PostgreSQL => "SELECT pid::text, usename, COALESCE(application_name, ''), COALESCE(client_addr::text, ''), state, COALESCE(wait_event_type, ''), left(query, 80) FROM pg_stat_activity WHERE pid <> pg_backend_pid()",
        DbEngine.SqlServer => "SELECT session_id, login_name, COALESCE(host_name, ''), status, COALESCE(wait_type, '') FROM sys.dm_exec_sessions WHERE is_user_process = 1",
        _ => null,
    };

    /// <summary>发现312原型：连接池页签——观察卡按进程清单口径只读统计（活跃/空闲占比条）；
    /// 等待获取连接均值 / 泄漏疑似需引擎侧连接池指标，如实不估算。</summary>
    private static async Task LoadPoolAsync(IDbProvider prov, DbEngine engine, Task<string> dbNameTask,
        StackPanel panel, TextBlock status, TabViewItem tab)
    {
        panel.Children.Clear();
        status.Text = "连接池观察加载中…";
        string? sql = ProcessListSql(engine);
        if (sql is null)
        {
            AddLine(panel, $"{EngineInfo.Name(engine)} 暂无会话清单口径，连接池观察不适用。");
            status.Text = "";
            return;
        }
        try
        {
            var dbName = await dbNameTask;
            var rs = await prov.Execute(dbName, sql);
            var rows = rs.Count > 0 ? rs[0].Rows : new List<object?[]>();
            int active = rows.Count(r => IsSessionActive(engine, r));
            AddSection(panel, $"连接池观察（按进程清单口径，共 {rows.Count} 个会话）");
            panel.Children.Add(PoolGaugeRow(rows.Count, active));
            AddLine(panel, "等待获取连接均值 / 泄漏疑似需引擎侧连接池指标，当前按进程清单口径如实统计，不估算。");
            status.Text = "连接池观察加载完成（只读）。";
            tab.Header = rows.Count > 0 ? $"连接池 ({rows.Count})" : "连接池";
        }
        catch (Exception ex)
        {
            AddLine(panel, HumanError.Say(ex, "连接池观察不可用（权限或版本原因）"), Ant.Warn);
            status.Text = "";
        }
    }

    /// <summary>发现312原型：慢查询页签——本机查询历史逐条静态体检（SlowQueryDiagnoser），
    /// 列：时间 / 库 / SQL 摘要 / 级别 / 建议；耗时与扫描行数本机历史无口径，如实不估算。</summary>
    private static Task LoadSlowQueriesAsync(StackPanel panel, TabViewItem tab, TextBlock status)
    {
        panel.Children.Clear();
        status.Text = "慢查询清单扫描中…";
        var hits = new List<(HistoryEntry Entry, SlowQueryFinding Finding)>();
        foreach (var e in QueryHistory.Items)
            foreach (var f in SlowQueryDiagnoser.Analyze(e.Sql))
                hits.Add((e, f));
        tab.Header = hits.Count > 0 ? $"慢查询 ({hits.Count})" : "慢查询";
        if (hits.Count == 0)
        {
            AddLine(panel, "✓ 本机查询历史未检出慢查询模式（静态体检口径）。");
            status.Text = "";
            return Task.CompletedTask;
        }
        panel.Children.Add(HeaderRow(new[] { ("时间", 70.0), ("库", 90.0), ("SQL 摘要", 240.0), ("级别", 50.0), ("建议", 0.0) }));
        foreach (var (e, f) in hits.Take(20))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(12, 6, 12, 6) };
            row.Children.Add(new TextBlock { Text = e.Time.ToString("HH:mm:ss"), Width = 70, FontSize = AntTokens.FontMinor, FontFamily = new FontFamily("Consolas") });
            row.Children.Add(new TextBlock { Text = e.Database.Length > 0 ? e.Database : "—", Width = 90, FontSize = AntTokens.FontMinor, TextWrapping = TextWrapping.Wrap });
            var sql1 = e.Sql.Split('\n', 2)[0];
            if (sql1.Length > 80) sql1 = sql1[..80] + "…";
            row.Children.Add(new TextBlock { Text = sql1, Width = 240, FontSize = AntTokens.FontMinor, FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(new TextBlock
            {
                Text = f.Severity switch { "danger" => "危险", "warn" => "注意", _ => "提示" },
                Width = 50,
                FontSize = AntTokens.FontMinor,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = f.Severity switch { "danger" => Ant.Error, "warn" => Ant.Warn, _ => Ant.Primary },
            });
            row.Children.Add(new TextBlock { Text = $"{f.Message}；{f.Suggestion}", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(row);
        }
        if (hits.Count > 20) AddLine(panel, $"…其余 {hits.Count - 20} 条已截断，完整清单请进命令监控查看。");
        status.Text = "慢查询清单扫描完成（静态体检口径，只读）。";
        return Task.CompletedTask;
    }

    /// <summary>发现312原型：表头行——表头底色（AntHeadBg），列宽 0 表示自适应。</summary>
    private static StackPanel HeaderRow((string Text, double Width)[] cells)
    {
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Background = (Brush?)Application.Current.Resources["AntHeadBg"],
            Padding = new Thickness(12, 6, 12, 6),
        };
        foreach (var (t, w) in cells)
            header.Children.Add(new TextBlock
            {
                Text = t,
                Width = w > 0 ? w : double.NaN,
                FontSize = AntTokens.FontMinor,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Ant.TextSub,
            });
        return header;
    }

    /// <summary>发现149：变量 / 状态页签——MySQL SHOW VARIABLES / SHOW GLOBAL STATUS、
    /// PG pg_settings / pg_stat_database、SQL Server sys.configurations / sys.dm_os_performance_counters；
    /// 行数超 200 截断明示，不支持的引擎如实标注。</summary>
    private static async Task LoadKeyValuesAsync(IDbProvider prov, DbEngine engine, Task<string> dbNameTask,
        StackPanel panel, TextBlock status, string kind)
    {
        panel.Children.Clear();
        status.Text = $"{kind}加载中…";
        string? sql = (engine, kind) switch
        {
            (DbEngine.MySQL, "变量") => "SHOW VARIABLES",
            (DbEngine.MySQL, "状态") => "SHOW GLOBAL STATUS",
            (DbEngine.PostgreSQL, "变量") => "SELECT name, setting, COALESCE(unit, '') FROM pg_settings ORDER BY name",
            (DbEngine.PostgreSQL, "状态") => "SELECT datname, numbackends::text, xact_commit::text, xact_rollback::text, deadlocks::text FROM pg_stat_database",
            (DbEngine.SqlServer, "变量") => "SELECT name, CAST(value AS varchar(max)), COALESCE(CAST(value_in_use AS varchar(max)), '') FROM sys.configurations ORDER BY name",
            (DbEngine.SqlServer, "状态") => "SELECT TOP (200) counter_name, COALESCE(instance_name, ''), cntr_value FROM sys.dm_os_performance_counters WHERE counter_name IN (N'Batch Requests/sec', N'SQL Re-Compilations/sec', N'Errors/sec', N'Deadlocks/sec', N'Processes blocked')",
            _ => null,
        };
        if (sql is null)
        {
            // 发现149：不支持的引擎给人话（SQLite / MongoDB / Redis 各有口径），不报错不空白
            string say = UiBatchB.KeyValueUnsupported(engine);
            AddLine(panel, say.Length > 0 ? say : $"{EngineInfo.Name(engine)} 暂无{kind}口径，此页签不适用。");
            status.Text = "";
            return;
        }
        try
        {
            var dbName = await dbNameTask;
            var rs = await prov.Execute(dbName, sql);
            var rows = rs.Count > 0 ? rs[0].Rows : new List<object?[]>();
            AddSection(panel, $"{kind}（{rows.Count} 条）");
            int shown = Math.Min(rows.Count, 200);
            for (int i = 0; i < shown; i++)
            {
                var row = rows[i];
                var vals = string.Join("  ", row.Select(S).Where(v => v.Length > 0));
                AddLine(panel, $"  {vals}");
            }
            if (rows.Count > shown) AddLine(panel, $"  …其余 {rows.Count - shown} 条已截断，完整清单请进查询窗口执行原语句。");
            status.Text = $"{kind}加载完成（只读）。";
        }
        catch (Exception ex)
        {
            AddLine(panel, HumanError.Say(ex, $"{kind}不可用（权限或版本原因）"), Ant.Warn);
            status.Text = "";
        }
    }

    /// <summary>发现312原型：锁等待链——持锁节点 → 等待节点，被阻塞方标红（ErrorBg 底色）。</summary>
    private static StackPanel LockChainRow(LockWait w)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 2, 0, 2) };
        row.Children.Add(LockNode($"Sess {w.Holder} · 持锁", victim: false));
        row.Children.Add(new TextBlock { Text = "→", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, VerticalAlignment = VerticalAlignment.Center });
        string res = w.Resource.Length > 0 ? $" · {w.Resource}" : "";
        row.Children.Add(LockNode($"Sess {w.Waiter} · 等待{res}", victim: true));
        return row;
    }

    private static Border LockNode(string text, bool victim)
    {
        return new Border
        {
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusSm),
            BorderThickness = new Thickness(1),
            BorderBrush = victim ? Ant.Error : Ant.Border,
            Background = victim ? Ant.ErrorBg : (Brush?)Application.Current.Resources["AntCard"],
            Child = new TextBlock
            {
                Text = text,
                FontSize = AntTokens.FontCaption,
                FontFamily = new FontFamily("Consolas"),
                Foreground = victim ? Ant.Error : Ant.TextSub,
                TextWrapping = TextWrapping.Wrap,
            },
        };
    }

    /// <summary>发现312原型：连接池观察卡——活跃/空闲占比条（按进程清单口径，只读统计）。</summary>
    private static StackPanel PoolGaugeRow(int total, int active)
    {
        int idle = Math.Max(total - active, 0);
        double activePct = total > 0 ? (double)active / total : 0;
        double idlePct = total > 0 ? (double)idle / total : 0;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 4, 0, 0) };
        row.Children.Add(GaugeCard("活跃会话", activePct, Ant.Primary, $"{active} 个"));
        row.Children.Add(GaugeCard("空闲会话", idlePct, Ant.TextSub, $"{idle} 个"));
        return row;
    }

    private static Border GaugeCard(string label, double pct, Brush barBrush, string value)
    {
        var body = new StackPanel { Spacing = 4, MinWidth = 160 };
        body.Children.Add(new TextBlock { Text = label, FontSize = AntTokens.FontCaption, Foreground = Ant.TextSub });
        var track = new Border
        {
            Height = 8,
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusBadge),
            Background = (Brush?)Application.Current.Resources["AntAltRow"],
        };
        track.Child = new Border
        {
            Width = Math.Max(2, 160 * Math.Clamp(pct, 0, 1)),
            Height = 8,
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusBadge),
            Background = barBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        body.Children.Add(track);
        body.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = AntTokens.FontMinor,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontFamily = new FontFamily("Consolas"),
        });
        return new Border
        {
            Padding = new Thickness(14, 10, 14, 10),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
            BorderThickness = new Thickness(1),
            BorderBrush = Ant.Border,
            Background = (Brush?)Application.Current.Resources["AntCard"],
            Child = body,
        };
    }

    /// <summary>进程清单里的会话是否活跃（按引擎状态列口径，纯读行内数据）。</summary>
    private static bool IsSessionActive(DbEngine engine, object?[] row) => engine switch
    {
        DbEngine.MySQL => S(row.Length > 4 ? row[4] : null) is "Query" or "Execute",
        DbEngine.PostgreSQL => S(row.Length > 4 ? row[4] : null) == "active",
        DbEngine.SqlServer => S(row.Length > 3 ? row[3] : null) == "running",
        _ => true,
    };

    private static string CurrentDb(NodeInfo info)
    {
        if (info.Db.Length > 0) return info.Db;
        if (info.Profile.Database.Length > 0) return info.Profile.Database;
        return "";
    }

    private static string S(object? v) => v is null ? "" : v.ToString() ?? "";

    private static long ToLong(object? v) => v is null ? 0 : long.TryParse(v.ToString(), out var n) ? n : 0;

    private static Brush Sev(string severity) => severity == "danger" ? Ant.Error : Ant.Primary;

    private static void AddLine(StackPanel p, string text, Brush? brush = null, int indent = 0)
    {
        p.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = AntTokens.FontMinor,
            Margin = new Thickness(indent * 16, 0, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = brush ?? Ant.TextSub,
            FontFamily = new FontFamily("Consolas"),
        });
    }

    /// <summary>区块标题——视觉对齐批（2026-11-29）：按关键词配系统图标（Segoe Fluent Icons，零第三方包）：
    /// 锁→E72E、体检/诊断→E9D9、会话/连接池→E78C、其余→E7C3，主色着色对齐原型标题层级。</summary>
    private static void AddSection(StackPanel p, string title)
    {
        string glyph = title.Contains("锁") ? "\uE72E"
            : title.Contains("体检") || title.Contains("诊断") ? "\uE9D9"
            : title.Contains("会话") || title.Contains("连接池") ? "\uE78C"
            : "\uE7C3";
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(new FontIcon { Glyph = glyph, FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = AntTokens.FontBody, Foreground = Ant.Primary });
        row.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = AntTokens.FontBody,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Ant.Primary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        p.Children.Add(row);
    }

    private static async Task RunDiagAsync(MainWindow owner, NodeInfo info, IDbProvider prov,
        StackPanel report, TextBlock status)
    {
        var profile = info.Profile;
        report.Children.Clear();
        status.Text = "诊断中…";

        string dbName = CurrentDb(info);
        if (string.IsNullOrEmpty(dbName) && profile.Engine != DbEngine.SQLite)
        {
            try
            {
                var dbs = await prov.GetDatabases();
                if (dbs.Count > 0) dbName = dbs[0];
            }
            catch { /* 后续各步骤会单独报错 */ }
        }

        // 1. 连通性
        try
        {
            await prov.TestConnection();
            AddLine(report, "✓ 连接正常");
        }
        catch (Exception ex)
        {
            AddLine(report, HumanError.Say(ex, "✕ 连接失败"), Ant.Error);
            status.Text = "诊断中止：连接不可用。";
            return;
        }

        // 2. 版本 / 规模
        try
        {
            if (profile.Engine == DbEngine.MySQL)
            {
                var ver = await Scalar(prov, dbName, "SELECT VERSION()");
                AddLine(report, "数据库版本：" + ver);
                var top = await Rows(prov, dbName,
                    "SELECT table_name AS t, IFNULL(table_rows, 0) AS r FROM information_schema.tables " +
                    "WHERE table_schema = DATABASE() ORDER BY table_rows DESC LIMIT 8");
                AddSection(report, "规模最大的表（前 8）");
                foreach (var row in top) AddLine(report, $"  {S(row[0])}  约 {ToLong(row[1])} 行");
                await SampleHealth(prov, profile.Engine, dbName, top, report);
            }
            else if (profile.Engine == DbEngine.PostgreSQL)
            {
                var ver = await Scalar(prov, dbName, "SELECT version()");
                if (ver.Length > 80) ver = ver.Substring(0, 80) + "…";
                AddLine(report, "数据库版本：" + ver);
                var top = await Rows(prov, dbName,
                    "SELECT relname AS t, n_live_tup AS r FROM pg_stat_user_tables ORDER BY n_live_tup DESC LIMIT 8");
                AddSection(report, "规模最大的表（前 8）");
                foreach (var row in top) AddLine(report, $"  {S(row[0])}  约 {ToLong(row[1])} 行");
                await SampleHealth(prov, profile.Engine, dbName, top, report);
            }
            else if (profile.Engine == DbEngine.SQLite)
            {
                var ver = await Scalar(prov, dbName, "SELECT sqlite_version()");
                AddLine(report, "SQLite 版本：" + ver);
                AddLine(report, "SQLite 为单文件库，锁与体检深度检查不适用。");
            }
            else if (DiagnosticsCatalog.Supported(profile.Engine))
            {
                // 批次 N：Oracle / MongoDB / Redis 深度体检口径（目录引擎生成只读命令）
                var ver = await Scalar(prov, dbName, DiagnosticsCatalog.VersionQuery(profile.Engine));
                if (ver.Length > 80) ver = ver.Substring(0, 80) + "…";
                AddLine(report, $"数据库版本：{ver}");
                var topQ = DiagnosticsCatalog.TopTablesQuery(profile.Engine, dbName);
                if (topQ is not null)
                {
                    var top = await Rows(prov, dbName, topQ);
                    AddSection(report, "规模最大的表（前 8）");
                    foreach (var row in top) AddLine(report, $"  {S(row[0])}  约 {ToLong(row[1])} 行");
                }
                var health = DiagnosticsCatalog.HealthCommand(profile.Engine);
                if (health is not null)
                {
                    var hs = await prov.Execute(dbName, health);
                    AddSection(report, "健康快照");
                    if (hs.Count > 0)
                        foreach (var row in hs[0].Rows)
                            AddLine(report, $"  {S(row[0])}  {S(row.Length > 1 ? row[1] : null)}");
                }
            }
            else
            {
                AddLine(report, "该引擎暂无深度体检口径，仅做连通性检查。");
            }
        }
        catch (Exception ex)
        {
            AddLine(report, HumanError.Say(ex, "规模 / 版本信息采集受限"), Ant.Primary);
        }

        // 3. 锁等待与死锁检出（LockAnalyzer；口径来自诊断目录引擎）
        if (DiagnosticsCatalog.LockWaitQuery(profile.Engine) is not null)
        {
            await CheckLocks(owner, info, prov, dbName, report, status);
        }

        status.Text = "诊断完成（只读，未改任何数据）。";
    }

    /// <summary>锁等待与死锁检出：返回等待边条数（供锁等待页签计数徽标；体检报告沿用不接收）。</summary>
    private static async Task<int> CheckLocks(MainWindow owner, NodeInfo info, IDbProvider prov,
        string dbName, StackPanel report, TextBlock status)
    {
        var waits = new List<LockWait>();
        try
        {
            if (info.Profile.Engine == DbEngine.MySQL)
            {
                List<QueryResult> rs;
                try
                {
                    rs = await prov.Execute(dbName,
                        "SELECT REQUESTING_ENGINE_TRANSACTION_ID AS waiter, BLOCKING_ENGINE_TRANSACTION_ID AS holder, " +
                        "IFNULL(OBJECT_NAME, '') AS resource FROM performance_schema.data_lock_waits");
                }
                catch
                {
                    rs = await prov.Execute(dbName,
                        "SELECT REQUESTING_TRX_ID, BLOCKING_TRX_ID, IFNULL(LOCK_TABLE, '') FROM information_schema.innodb_lock_waits");
                }
                if (rs.Count > 0)
                    foreach (var row in rs[0].Rows)
                        waits.Add(new LockWait(S(row[0]), S(row[1]), S(row[2])));
            }
            else if (info.Profile.Engine == DbEngine.Oracle)
            {
                // 批次 N：Oracle v$ 锁等待口径（会话级等待边）
                var rs = await prov.Execute(dbName, DiagnosticsCatalog.LockWaitQuery(DbEngine.Oracle)!);
                if (rs.Count > 0)
                    foreach (var row in rs[0].Rows)
                        waits.Add(new LockWait(S(row[0]), S(row[1]), "等 " + ToLong(row.Length > 2 ? row[2] : null) + " 秒"));
            }
            else
            {
                var rs = await prov.Execute(dbName,
                    "SELECT pid::text, array_to_string(pg_blocking_pids(pid), ',') FROM pg_stat_activity " +
                    "WHERE cardinality(pg_blocking_pids(pid)) > 0");
                if (rs.Count > 0)
                    foreach (var row in rs[0].Rows)
                    {
                        var waiter = S(row[0]);
                        var holders = S(row[1]).Split(',', StringSplitOptions.RemoveEmptyEntries);
                        foreach (var h in holders) waits.Add(new LockWait(waiter, h, "会话 " + waiter));
                    }
            }
        }
        catch (Exception ex)
        {
            AddLine(report, HumanError.Say(ex, "锁等待快照不可用（权限或版本原因）"), Ant.Primary);
            return 0;
        }

        AddSection(report, "锁等待 / 死锁");
        if (waits.Count == 0)
        {
            AddLine(report, "✓ 当前无锁等待。");
            return 0;
        }

        AddLine(report, $"共有 {waits.Count} 条等待边：");
        // 发现312原型：锁等待链——持锁节点 → 等待节点，被阻塞方标红（ErrorBg 底色）
        foreach (var w in waits) report.Children.Add(LockChainRow(w));

        // s16：冻结快照 + 终止会话（危险确认+留痕）+ 复制诊断包
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var freezeBtn = new Button { Content = "冻结快照", FontSize = AntTokens.FontCaption, CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        freezeBtn.Click += (_, _) => _ = Safe.RunAsync(() => FreezeSnapshotAsync(info, prov, dbName, waits, status), "冻结快照");   // 修红：Safe.RunAsync 口径
        actions.Children.Add(freezeBtn);
        foreach (var id in waits.Select(w => w.Holder).Distinct().Take(5))
        {
            var killBtn = new Button { Content = $"终止会话 {id}", FontSize = AntTokens.FontCaption, CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
            var sid = id;
            killBtn.Click += (_, _) => _ = Safe.RunAsync(() => KillSessionAsync(owner, info, prov, dbName, sid, status), "终止会话");   // 修红：Safe.RunAsync 口径
            actions.Children.Add(killBtn);
        }
        if (ReplicationCatalog.Supported(info.Profile.Engine))
        {
            var packBtn = new Button { Content = "复制诊断包", FontSize = AntTokens.FontCaption, CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
            packBtn.Click += (_, _) => _ = Safe.RunAsync(() => ReplicationPackAsync(info, prov, dbName, waits, status), "复制诊断包");   // 修红：Safe.RunAsync 口径
            actions.Children.Add(packBtn);
        }
        report.Children.Add(actions);

        var cycles = LockAnalyzer.FindDeadlocks(waits);
        if (cycles.Count == 0)
        {
            AddLine(report, "未检出死锁环（纯链式等待会自行解开）。");
            return waits.Count;
        }

        AddLine(report, $"⚠ 检出 {cycles.Count} 个死锁环：", Ant.Error);
        var drafts = new List<string>();
        foreach (var c in cycles)
        {
            AddLine(report, "  环：" + string.Join(" → ", c.SessionIds), Ant.Error);
            foreach (var id in c.SessionIds)
            {
                var k = LockAnalyzer.KillSql(id, info.Profile.Engine);
                if (!string.IsNullOrEmpty(k)) drafts.Add(k);
            }
        }
        AddLine(report, "建议终止回滚代价最小的会话解开环。以下草稿已放进查询窗口，确认后再执行：", Ant.Primary);
        foreach (var d in drafts) AddLine(report, "  " + d, Ant.Primary);
        if (drafts.Count > 0) owner.OpenQueryTab(info, string.Join(";\n", drafts));
        return waits.Count;
    }

    /// <summary>s16 冻结快照：把当前锁等待现场原样落盘（含时间戳），供事后回溯比对。</summary>
    private static async Task FreezeSnapshotAsync(NodeInfo info, IDbProvider prov, string dbName,
        List<LockWait> waits, TextBlock status)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"# TaoDBM 锁等待冻结快照 {DateTime.Now:yyyy-MM-dd HH:mm:ss} engine={info.Profile.Engine} db={dbName}");
            foreach (var w in waits) sb.AppendLine($"{w.Waiter}\t等\t{w.Holder}\t{w.Resource}");
            var file = TaoPaths.FilePath($"lock-snapshot-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            await File.WriteAllTextAsync(file, sb.ToString());
            AppLog.Write($"[锁冻结快照] waits={waits.Count} file={Path.GetFileName(file)}");
            status.Text = "冻结快照已落盘：" + file;
        }
        catch (Exception ex) { status.Text = HumanError.Say(ex, "冻结快照失败"); }
    }

    /// <summary>s16 终止会话：高风险操作，显式输入会话 ID 解除（分级确认），执行后留痕。</summary>
    private static Task KillSessionAsync(MainWindow owner, NodeInfo info, IDbProvider prov, string dbName,
        string sessionId, TextBlock status)
        => KillSessionAsync(owner, info.Profile.Engine, prov, dbName, sessionId, status);

    private static async Task KillSessionAsync(MainWindow owner, DbEngine engine, IDbProvider prov, string dbName,
        string sessionId, TextBlock status)
    {
        var confirm = new ContentDialog
        {
            Title = "终止会话（危险操作）",
            Content = new StackPanel { Spacing = 8, MinWidth = 380 },
            PrimaryButtonText = "终止",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = owner.Content.XamlRoot,
        };
        var box = new TextBox { PlaceholderText = $"输入会话 ID {sessionId} 以确认" };
        ((StackPanel)confirm.Content).Children.Add(new TextBlock
        {
            Text = $"将执行 {LockAnalyzer.KillSql(sessionId, engine)}，回滚可能需要时间，且该会话未提交事务会丢失。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = AntTokens.FontMinor,
            Foreground = Ant.Error,
        });
        ((StackPanel)confirm.Content).Children.Add(box);
        if (await confirm.ShowThemedAsync() != ContentDialogResult.Primary) return;
        if (box.Text.Trim() != sessionId) { status.Text = "会话 ID 不符，未执行。"; return; }
        try
        {
            var kill = LockAnalyzer.KillSql(sessionId, engine);
            if (string.IsNullOrEmpty(kill)) { status.Text = "该引擎没有可用的终止会话语句。"; return; }
            await prov.Execute(dbName, kill);
            AppLog.Write($"[终止会话] engine={engine} session={sessionId}");
            status.Text = $"会话 {sessionId} 已终止（回滚由数据库自行进行）。";
        }
        catch (Exception ex) { status.Text = HumanError.Say(ex, "终止会话失败"); }
    }

    /// <summary>s16 复制诊断包：复制状态 + 锁等待现场打包落盘，供贴给 DBA 排查。</summary>
    private static async Task ReplicationPackAsync(NodeInfo info, IDbProvider prov, string dbName,
        List<LockWait> waits, TextBlock status)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"# TaoDBM 复制诊断包 {DateTime.Now:yyyy-MM-dd HH:mm:ss} engine={info.Profile.Engine} db={dbName}");
            foreach (var sql in new[] { ReplicationCatalog.ReplicasSql(info.Profile.Engine), ReplicationCatalog.ReplicaSelfStatusSql(info.Profile.Engine) })
            {
                if (sql is null) continue;
                sb.AppendLine($"## {sql}");
                try
                {
                    var rs = await prov.Execute(dbName, sql);
                    var r = rs.LastOrDefault();
                    if (r is null) { sb.AppendLine("（无结果）"); continue; }
                    sb.AppendLine(string.Join("\t", r.Columns));
                    foreach (var row in r.Rows) sb.AppendLine(string.Join("\t", row.Select(S)));
                }
                catch (Exception ex) { sb.AppendLine(HumanError.Say(ex, "（查询失败") + "）"); }
            }
            sb.AppendLine("## 锁等待现场");
            foreach (var w in waits) sb.AppendLine($"{w.Waiter}\t等\t{w.Holder}\t{w.Resource}");
            var file = TaoPaths.FilePath($"repl-pack-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            await File.WriteAllTextAsync(file, sb.ToString());
            AppLog.Write($"[复制诊断包] file={Path.GetFileName(file)}");
            status.Text = "复制诊断包已落盘：" + file;
        }
        catch (Exception ex) { status.Text = HumanError.Say(ex, "复制诊断包失败"); }
    }

    private static async Task SampleHealth(IDbProvider prov, DbEngine engine, string dbName,
        List<object?[]> topRows, StackPanel report)
    {
        if (topRows.Count == 0) return;
        var profiles = new List<ColumnProfile>();
        foreach (var row in topRows)
        {
            var table = S(row[0]);
            if (table.Length == 0) continue;
            long rows = ToLong(row[1]);
            if (rows <= 0 || rows > 5_000_000) continue;   // 大表不抽样计数，避免全表扫
            List<ColumnSpec> cols;
            try { cols = await prov.GetColumns(dbName, table); }
            catch (Exception ex) { AppLog.Debug($"[诊断] 取列失败跳过 {table}：{ex.Message}"); continue; }   // 审查黄10：静默补痕
            foreach (var col in cols.Take(2))
            {
                try
                {
                    long nulls = ToLong(await Scalar(prov, dbName,
                        $"SELECT COUNT(*) FROM {prov.Quote(table)} WHERE {prov.Quote(col.Name)} IS NULL"));
                    profiles.Add(new ColumnProfile(table, col.Name, rows, nulls, 0));
                }
                catch (Exception ex)
                {
                    // 发现116：巡检异常不再静默——单列计数失败记入报告，人话说明
                    AddSection(report, "数据体检（抽样）");
                    AddLine(report, $"⚠ {table}.{col.Name} 计数失败，已跳过：{HumanError.Say(ex, "查询出错")}", Ant.Warn);
                    AppLog.Write($"[数据体检] sample-fail table={table} col={col.Name} err={ex.Message}");
                }
            }
        }
        if (profiles.Count == 0)
        {
            AddSection(report, "数据体检（抽样）");
            AddLine(report, "抽样范围内没有可体检的表 / 列。");
            return;
        }
        var hr = DataHealthCheck.Inspect(profiles);
        AddSection(report, $"数据体检（抽样）：健康分 {hr.Score}/100");
        if (hr.Findings.Count == 0)
        {
            AddLine(report, "✓ 抽样列未发现空值率 / 重复率异常。");
            return;
        }
        foreach (var f in hr.Findings)
        {
            AddLine(report, $"  [{f.Code}] {f.Table}.{f.Column}：{f.Message}", Sev(f.Severity));
            if (!string.IsNullOrEmpty(f.Suggestion)) AddLine(report, "      建议：" + f.Suggestion, Ant.TextSub);
        }
    }

    private static async Task RunPlanAsync(IDbProvider prov, string dbName, string sql,
        StackPanel report, TextBlock status)
    {
        sql = (sql ?? "").Trim();
        if (sql.Length == 0) { status.Text = "请先粘贴要诊断的 SQL。"; return; }
        string? explainSql = prov.Profile.Engine switch
        {
            DbEngine.MySQL => "EXPLAIN FORMAT=TREE " + sql,
            DbEngine.PostgreSQL => "EXPLAIN " + sql,
            DbEngine.SQLite => "EXPLAIN QUERY PLAN " + sql,
            _ => null,
        };
        if (explainSql is null)
        {
            status.Text = "该引擎不支持执行计划诊断。";
            return;
        }

        AddSection(report, "执行计划诊断");
        try
        {
            var rs = await prov.Execute(dbName, explainSql);
            if (rs.Count == 0 || rs[0].Rows.Count == 0)
            {
                AddLine(report, "（执行计划为空）", Ant.Primary);
                return;
            }

            int ci = 0;
            var cols = rs[0].Columns;
            for (int i = 0; i < cols.Count; i++)
            {
                var n = (cols[i] ?? "").ToLowerInvariant();
                if (n.Contains("detail") || n.Contains("plan") || n.Contains("explain")) { ci = i; break; }
            }

            var lines = new List<string>();
            foreach (var row in rs[0].Rows)
                if (row is not null && row.Length > ci)
                    lines.Add(S(row[ci]));

            var plan = ExplainPlanEngine.Parse(string.Join("\n", lines));
            var findings = ExplainPlanEngine.Annotate(plan);
            foreach (var node in plan.Flat)
                AddLine(report, node.Text, null, Math.Min(node.Depth, 8));

            if (findings.Count == 0)
            {
                AddLine(report, "✓ 未发现全表扫描 / 文件排序 / 临时表等瓶颈。", Ant.Primary);
            }
            else
            {
                foreach (var f in findings)
                {
                    AddLine(report, $"  [{f.Code}] {f.Message}", Sev(f.Severity));
                    AddLine(report, "      建议：" + f.Suggestion, Ant.TextSub);
                }
            }

            // 发现312原型：SQL 静态体检表——表头底色，级别徽标三档着色（danger 红 / warn 黄 / info 主色）
            var staticFindings = SlowQueryDiagnoser.Analyze(sql);
            if (staticFindings.Count > 0)
            {
                AddSection(report, $"SQL 静态体检（{staticFindings.Count} 项）");
                report.Children.Add(HeaderRow(new[] { ("规则", 60.0), ("级别", 70.0), ("问题", 260.0), ("建议", 0.0) }));
                foreach (var f in staticFindings)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(12, 6, 12, 6) };
                    row.Children.Add(new TextBlock { Text = f.Code, Width = 60, FontSize = AntTokens.FontMinor, FontFamily = new FontFamily("Consolas") });
                    row.Children.Add(new TextBlock
                    {
                        Text = f.Severity switch { "danger" => "危险", "warn" => "注意", _ => "提示" },
                        Width = 70,
                        FontSize = AntTokens.FontMinor,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = f.Severity switch { "danger" => Ant.Error, "warn" => Ant.Warn, _ => Ant.Primary },
                    });
                    row.Children.Add(new TextBlock { Text = f.Message, Width = 260, FontSize = AntTokens.FontMinor, TextWrapping = TextWrapping.Wrap });
                    row.Children.Add(new TextBlock { Text = f.Suggestion ?? "", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap });
                    report.Children.Add(row);
                }
            }
            status.Text = "执行计划诊断完成（只跑 EXPLAIN，未执行原 SQL）。";
        }
        catch (Exception ex)
        {
            AddLine(report, HumanError.Say(ex, "执行计划诊断失败"), Ant.Error);
            status.Text = "执行计划诊断失败，详见报告区。";
        }
    }

    private static async Task<string> Scalar(IDbProvider prov, string db, string sql)
    {
        var rs = await prov.Execute(db, sql);
        if (rs.Count == 0 || rs[0].Rows.Count == 0) return "";
        var row = rs[0].Rows[0];
        return row is not null && row.Length > 0 ? S(row[0]) : "";
    }

    private static async Task<List<object?[]>> Rows(IDbProvider prov, string db, string sql)
    {
        var rs = await prov.Execute(db, sql);
        if (rs.Count == 0) return new List<object?[]>();
        return rs[0].Rows;
    }
}
