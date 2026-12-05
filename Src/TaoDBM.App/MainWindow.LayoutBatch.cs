using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaoDBM.Core;
using TaoDBM.UI;

namespace TaoDBM;

/// <summary>布局批分部（2026-11-26，发现132/133/134/135）：顶部功能域直达、对象联动操作栏、
/// 选中即详情侧栏、欢迎页最近使用＋收藏。口径全部出自 LayoutBatchCore，测试锚 LayoutBatchCheck 逐条对账；
/// 原型（已过双闸）见 projects/1875692/workspace/布局批原型-20261126。</summary>
public partial class MainWindow
{
    // ---------- 发现132：顶部功能域直达 ----------

    private const int ColumnListCap = 30;   // 批8：详情列清单最多展示 30 条，完整结构走表设计器
    private readonly Dictionary<string, Border> _navBars = new();
    private string _navLastMode = "";      // 最近打开的工作页签模式（Query / TableData）
    private bool _navBackupOpen, _navTaskOpen, _navErdOpen;

    /// <summary>按 DomainNav.Items 清单生成 5 个域按钮；当前域左侧 3px 品牌条（对齐原型「当前功能域名高亮＋左侧 3px 色条」）。
    /// 顶栏改釉面浮卡后头部底色为浅釉面，条色用品牌主色、文字随 AntText。</summary>
    private void BuildDomainNav()
    {
        HeadNav.Children.Clear();
        _navBars.Clear();
        foreach (var item in DomainNav.Items)
        {
            // 全站图标批（2026-12-03 老板令）：域按钮图标在左——tables=表 E7C3、query=搜索 E721、backup=下载 E896、
            // taskcenter=最近 E823、erd=ViewAll E8A9；未列出的 key 不加图标
            var glyph = item.Key switch
            {
                "tables" => "\uE7C3",
                "query" => "\uE721",
                "backup" => "\uE896",
                "taskcenter" => "\uE823",
                "erd" => "\uE8A9",
                _ => null,
            };
            var bar = new Border
            {
                Height = 14,
                Width = 3,
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusBadge),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = new TextBlock
            {
                Text = item.Label,
                FontSize = AntTokens.FontMinor,
                Foreground = Ant.Text,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { bar, label } };
            if (glyph is not null)
            {
                var icon = ButtonIcons.Make(glyph);
                icon.FontSize = 12;
                icon.Foreground = Ant.Text;
                panel.Children.Insert(0, icon);
            }
            var btn = new Button
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 4, 8, 4),
                Content = panel,
                // 修红（2026-12-04 老板真机令）：复合内容（StackPanel）按钮豁免隐式图标模板——
                // IconTextView 靠 DataContextChanged 拿内容，UIElement 内容不进 DataContext，渲染为空＝五域入口整排消失；
                // 局部置 null 压过隐式样式，ContentPresenter 直接呈现 StackPanel（与图标批前一致）
                ContentTemplate = null,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(btn, $"nav-{item.Key}");
            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(btn, item.Tooltip);
            var key = item.Key;
            btn.Click += (_, _) => OnDomainNavClick(key);
            HeadNav.Children.Add(btn);
            _navBars[key] = bar;
        }
        UpdateDomainNav();
    }

    private void OnDomainNavClick(string key)
    {
        AppLog.Write($"[域导航] click key={key}");
        switch (key)
        {
            case "tables":
                _navBackupOpen = _navTaskOpen = _navErdOpen = false;
                ConnTree.Focus(FocusState.Programmatic);
                break;
            case "query":
                _navBackupOpen = _navTaskOpen = _navErdOpen = false;
                OnNewQuerySel(this, new RoutedEventArgs());
                break;
            case "backup":
                _navBackupOpen = true; _navTaskOpen = _navErdOpen = false;
                OnBackupSel(this, new RoutedEventArgs());
                break;
            case "taskcenter":
                _navTaskOpen = true; _navBackupOpen = _navErdOpen = false;
                OpenTaskCenterFromNav();
                break;
            case "erd":
                _navErdOpen = true; _navBackupOpen = _navTaskOpen = false;
                OnErdSel(this, new RoutedEventArgs());
                break;
        }
        UpdateDomainNav();
    }

    private void OpenTaskCenterFromNav()
    {
        // 入口直进批：无选中不再弹窗挡路——回落第一个已存连接（与新建表同口径）；零连接页内给指引
        var info = SelectedInfo();
        if (info is not null) info.Provider ??= ProviderFactory.Create(info.Profile);
        info ??= FirstConnInfo();
        if (info is null)
        {
            OpenPanelTab("任务中心", () => new TextBlock
            {
                Text = "任务中心基于已有连接提交长任务。请先在左侧新建连接。",
                FontSize = AntTokens.FontBody, Foreground = Ant.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
            });
            return;
        }
        OpenPanelTab("任务中心", () => UI.TaskCenterDialog.BuildPanel(this, info));
    }

    /// <summary>当前域判定走 DomainNav.ActiveKey 口径；打开新域 / 切换工作页签后刷新。</summary>
    private void UpdateDomainNav()
    {
        var active = DomainNav.ActiveKey(_navLastMode, _navBackupOpen, _navTaskOpen, _navErdOpen);
        foreach (var (key, bar) in _navBars)
            bar.Background = key == active ? Ant.Primary : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    // ---------- 发现133：对象联动操作栏 ----------

    /// <summary>按选中对象类型刷新操作栏；无选中给状态一句话（IdleHint），不留空白。</summary>
    private void RefreshActionBar()
    {
        var info = SelectedInfo();
        string kind = info?.Kind switch
        {
            NodeKind.Table => "table",
            NodeKind.Database => "database",
            NodeKind.Connection => "connection",
            _ => "none",
        };
        var (_, actions) = ObjectActionBarModel.Build(kind);
        ActionBarHost.Children.Clear();
        if (kind == "none")
        {
            ActionBarHint.Text = ObjectActionBarModel.IdleHint(_profiles.Count);
            ActionBarHint.Visibility = Visibility.Visible;
            return;
        }
        ActionBarHint.Visibility = Visibility.Collapsed;
        foreach (var a in actions)
        {
            var btn = new Button
            {
                Content = a.Label,
                IsEnabled = a.Enabled,
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
                Padding = new Thickness(10, 4, 10, 4),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(btn, $"actionbar-{a.Key}");
            if (a.Primary) { btn.Background = Ant.Primary; btn.Foreground = Ant.OnPrimary; }
            if (!a.Enabled && a.Reason.Length > 0)
                Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(btn, a.Reason);
            var actKey = a.Key;
            btn.Click += (_, _) => OnActionBarAction(actKey, info!);
            ActionBarHost.Children.Add(btn);
        }
        // 布局三问（12-01）：详情收起时操作栏补「详情·对象」展开入口——主区状态随折叠变化，信息不丢
        if (_detailCollapsed && info is not null)
        {
            var more = new Button
            {
                Content = $"详情·{info.Name} »",
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
                Padding = new Thickness(10, 4, 10, 4),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(more, "actionbar-detail-expand");
            more.Click += OnDetailExpand;
            ActionBarHost.Children.Add(more);
        }
    }

    private async void OnActionBarAction(string key, NodeInfo info)
        => await Safe.RunAsync(async () =>   // 修红：async void 直抛会成停存异常，统一 Safe.RunAsync 兜底
    {
        AppLog.Write($"[操作栏] click key={key} kind={info.Kind} name={info.Name}");
        switch (key)
        {
            case "open":
            case "import":   // 导入入口在数据浏览页签工具栏（WorkTab._importBtn），先开页签
            case "export":   // 导出同源：数据浏览页签内操作
                OpenTableTab(info);
                break;
            case "design":
                OnDesignSel(this, new RoutedEventArgs());
                break;
            case "newtable":   // 修红（2026-12-04 老板令③）：新建表独立入口，永远开空白设计器（取所属库），不再与设计表共用
                OnNewTableSel(this, new RoutedEventArgs());
                break;
            case "query":
                OnNewQuerySel(this, new RoutedEventArgs());
                break;
            case "backup":
            case "restore":
                OnBackupSel(this, new RoutedEventArgs());
                break;
            case "taskcenter":
                OpenTaskCenterFromNav();
                break;
            case "newconn":
                OnNewConn(this, new RoutedEventArgs());
                break;
            case "ai":   // 发现138：AI 建表入口提级——随 AI 首包接入真实流程（2026-12-04 老板令「随包内置」）
                if (ObjectActionBarModel.AiTableAvailable)
                {
                    AppLog.Write("[AI建表] 入口点击：打开 AI 建表流程（描述→DDL 预览→确认落库）");
                    await AiTableDialog.ShowAsync(this, info);
                }
                else
                {
                    AppLog.Write("[AI建表] 入口点击：模型未并入，人话引导");
                    await Info(ObjectActionBarModel.AiTableGuide);
                }
                break;
            case "delete" when info.Kind == NodeKind.Connection:
                OnDelConn(this, new RoutedEventArgs());
                break;
            case "delete":
                // 现版本无删表入口（全库检索无 DROP TABLE UI）；给人话指引，不做假删除
                await Info("当前版本未提供删表入口；如需清理请使用库工具中的「批量清理」。");
                break;
        }
    }, "操作栏动作");

    // ---------- 发现134：选中即详情侧栏 ----------

    /// <summary>选中即刷新详情；元数据取不到的字段落「暂不可用」，失败不弹错误窗只落账。</summary>
    private async Task RefreshDetailPanel(NodeInfo info)
    {
        if (!_detailCollapsed) DetailPanel.Visibility = Visibility.Visible;   // 布局三问：折叠态不强行展开
        DetailHost.Children.Clear();   // 标题移至 XAML 详情头（折叠钮同行），此处不再重复
        List<DetailField> fields;
        List<(string Name, string Type, bool Pk)>? cols = null;
        try
        {
            string engine = info.Provider?.EngineName ?? info.Profile.Engine.ToString();
            switch (info.Kind)
            {
                case NodeKind.Table:
                    fields = DetailPanelModel.TableFields(info.Name, engine, null, null, null, null, null);
                    if (info.Provider is not null)
                        cols = DetailPanelModel.ColumnSummary(await info.Provider.GetColumns(info.Db, info.Name));
                    break;
                case NodeKind.Database:
                    string? objects = null;
                    if (info.Provider is not null)
                        objects = $"{(await info.Provider.GetChildren(info.Name)).Count} 个";
                    fields = DetailPanelModel.DatabaseFields(info.Name, engine, objects, null, null);
                    break;
                default:
                    fields = DetailPanelModel.ConnectionFields(info.Profile.DisplayName, engine,
                        info.Profile.Host, info.Profile.Port, info.ConnState.Length > 0 ? info.ConnState : "未连接");
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"[详情侧栏] 取元数据失败 kind={info.Kind} name={info.Name}: {ex.Message}");
            fields = new List<DetailField>
            {
                new DetailField("对象", info.Name),
                new DetailField("元数据", DetailPanelModel.UnavailableText, false),
            };
        }
        // 异步取数期间选中可能已切换：过期结果直接丢弃
        var cur = SelectedInfo();
        if (cur is null || cur.Kind != info.Kind || cur.Name != info.Name || cur.Db != info.Db) return;
        foreach (var f in fields) DetailHost.Children.Add(DetailRow(f.Label, f.Value, f.Ok));
        if (cols is not null && cols.Count > 0)
        {
            DetailHost.Children.Add(new TextBlock
            {
                Text = $"列（{cols.Count}）",
                FontSize = AntTokens.FontMinor,
                Foreground = Ant.TextSub,
                Margin = new Thickness(0, 8, 0, 0),
            });
            foreach (var c in cols.Take(ColumnListCap))   // 批8：列清单展示上限提常量
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                if (c.Pk)
                    row.Children.Add(new Border
                    {
                        Background = Ant.PrimaryBg,
                        CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusBadge),
                        Padding = new Thickness(4, 0, 4, 0),
                        Child = new TextBlock { Text = "PK", FontSize = AntTokens.FontTiny, Foreground = Ant.Primary },
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                row.Children.Add(new TextBlock { Text = c.Name, FontSize = AntTokens.FontMinor, Foreground = Ant.Text, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = c.Type, FontSize = AntTokens.FontTiny, Foreground = Ant.TextSub, VerticalAlignment = VerticalAlignment.Center });
                DetailHost.Children.Add(row);
            }
        }
    }

    private static Grid DetailRow(string label, string value, bool ok)
    {
        var g = new Grid { ColumnSpacing = 8 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new TextBlock { Text = label, FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, VerticalAlignment = VerticalAlignment.Top });
        var v = new TextBlock
        {
            Text = value,
            FontSize = AntTokens.FontMinor,
            Foreground = ok ? Ant.Text : Ant.TextSub,
            TextWrapping = TextWrapping.Wrap,
        };
        v.SetValue(Grid.ColumnProperty, 1);   // WinUI 附加属性不能用对象初始化器语法
        g.Children.Add(v);
        return g;
    }

    // ---------- 发现135：欢迎页最近使用＋收藏 ----------

    /// <summary>欢迎页改版：新手条（可关闭，偏好落盘）＋收藏连接（星标）＋最近打开（会话恢复口径）。</summary>
    private void AddWelcomeTab()
    {
        var root = new StackPanel
        {
            Margin = new Thickness(AntTokens.SpaceXl),
            Spacing = AntTokens.SpaceMd,
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        root.Children.Add(new TextBlock { Text = "欢迎使用 TaoDBM", FontSize = AntTokens.FontPage, Foreground = Ant.Text });

        if (WelcomePrefs.ShowGuide)
        {
            var guideText = new TextBlock
            {
                Text = "新手引导：右上角「＋ 新建连接」建好连接后，左侧树展开库与表，双击表即可浏览数据；选中后点「新建查询」，写 SQL 按 F5 执行。",
                TextWrapping = TextWrapping.Wrap,
                FontSize = AntTokens.FontMinor,
                Foreground = Ant.Text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, AntTokens.SpaceSm, 0),
            };
            var dismiss = new Button
            {
                Content = "知道了",
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dismiss, "welcome-guide-dismiss");
            var guide = new Border
            {
                Background = Ant.PrimaryBg,
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
                Padding = new Thickness(AntTokens.SpaceMd),
                Child = new Grid { },
            };
            var gGrid = new Grid { ColumnSpacing = AntTokens.SpaceSm };
            gGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            gGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            guideText.SetValue(Grid.ColumnProperty, 0);
            dismiss.SetValue(Grid.ColumnProperty, 1);
            gGrid.Children.Add(guideText);
            gGrid.Children.Add(dismiss);
            guide.Child = gGrid;
            dismiss.Click += (_, _) =>
            {
                WelcomePrefs.DismissGuide();
                AppLog.Write("[欢迎页] guide dismissed");
                root.Children.Remove(guide);
            };
            root.Children.Add(guide);
        }

        // 收藏连接：星标优先（WelcomeBoard.StarredFirst 口径），只取星标项
        root.Children.Add(new TextBlock { Text = "收藏连接", FontSize = AntTokens.FontEmphasis, Foreground = Ant.Text, Margin = new Thickness(0, AntTokens.SpaceSm, 0, 0) });
        var starred = _profiles.Where(p => !p.Hidden && p.Starred).Take(5).ToList();   // 批8：只取星标项，去掉冗余的排序过滤二选一
        if (starred.Count == 0)
            root.Children.Add(new TextBlock { Text = "暂无收藏：在连接右键菜单里「星标」即可收藏到这里。", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub });
        foreach (var p in starred)
        {
            var pRef = p;
            var btn = new Button
            {
                Content = $"{pRef.DisplayName} · {pRef.Engine}",
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
                Padding = new Thickness(10, 4, 10, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(btn, "welcome-starred");
            btn.Click += (_, _) =>
            {
                AppLog.Write($"[欢迎页] open starred id={pRef.Id}");
                SelectConnectionInTree(pRef.Id);
            };
            root.Children.Add(btn);
        }

        // 最近打开：上次会话页签（TabSession.Load 口径），相对时间取页签打开时刻
        root.Children.Add(new TextBlock { Text = "最近打开", FontSize = AntTokens.FontEmphasis, Foreground = Ant.Text, Margin = new Thickness(0, AntTokens.SpaceSm, 0, 0) });
        var recents = TabSession.FilterValid(TabSession.Load(), _profiles).Take(6).ToList();
        if (recents.Count == 0)
            root.Children.Add(new TextBlock { Text = "暂无最近打开的页签。", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub });
        foreach (var it in recents)
        {
            var item = it;
            string time = item.LastOpened is { } t ? WelcomeBoard.RelativeTime(t, DateTime.Now) : "";
            var btn = new Button
            {
                Content = WelcomeBoard.RecentLabel(item.Mode, item.Db, item.Child) + (time.Length > 0 ? $"（{time}）" : ""),
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
                Padding = new Thickness(10, 4, 10, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(btn, "welcome-recent");
            btn.Click += (_, _) =>
            {
                AppLog.Write($"[欢迎页] reopen mode={item.Mode} db={item.Db} child={item.Child}");
                ReopenSessionItem(item);
            };
            root.Children.Add(btn);
        }

        root.Children.Add(new TextBlock
        {
            Text = "支持：MySQL · PostgreSQL · SQL Server · SQLite · Oracle · MongoDB · Redis · OceanBase · GaussDB · 达梦 · 金仓 · PolarDB · TDSQL",
            TextWrapping = TextWrapping.Wrap,
            FontSize = AntTokens.FontMinor,
            Foreground = Ant.TextSub,
            Margin = new Thickness(0, AntTokens.SpaceSm, 0, 0),
        });

        var tab = new TabViewItem
        {
            IsClosable = false,
            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        SetTabHeader(tab, "开始");   // 批8：走统一出口，专注态补开欢迎页不再顶穿「开始」字样
        WorkTabs.TabItems.Add(tab);
        WorkTabs.SelectedItem = tab;
    }

    /// <summary>收藏点击：在对象树里选中对应连接根节点（不在树中则自动重建树再定位，不再弹窗挡路）。</summary>
    private void SelectConnectionInTree(string profileId)
    {
        foreach (var root in ConnTree.RootNodes)
        {
            if (_nodeMap.TryGetValue(root, out var i) && i.Profile.Id == profileId)
            {
                ConnTree.SelectedItem = root;
                return;
            }
        }
        // 入口直进批：树里找不到（多为树未刷新）——重建根节点后重试定位；仍找不到（连接已删）状态栏一句话
        RebuildRoots();
        foreach (var root in ConnTree.RootNodes)
        {
            if (_nodeMap.TryGetValue(root, out var i) && i.Profile.Id == profileId)
            {
                ConnTree.SelectedItem = root;
                return;
            }
        }
        SetStatus("该连接已不在连接列表中（可能已删除）。");
    }

    /// <summary>最近打开点击：按会话口径重开查询 / 数据浏览页签。</summary>
    private void ReopenSessionItem(TabSessionItem item)
    {
        var p = _profiles.FirstOrDefault(x => x.Id == item.ConnectionId);
        if (p is null) { _ = Info("该页签的连接已删除，无法重开。"); return; }
        if (item.Mode == "TableData" && item.Child.Length > 0)
        {
            var tInfo = new NodeInfo { Kind = NodeKind.Table, Profile = p, Provider = ProviderFactory.Create(p), Db = item.Db, Name = item.Child };
            OpenTableTab(tInfo);
        }
        else
        {
            var qInfo = new NodeInfo
            {
                Kind = NodeKind.Database,
                Profile = p,
                Provider = ProviderFactory.Create(p),
                Db = item.Db,
                Name = item.Db.Length > 0 ? item.Db : p.DisplayName,
            };
            OpenQueryTab(qInfo);
        }
    }
}
