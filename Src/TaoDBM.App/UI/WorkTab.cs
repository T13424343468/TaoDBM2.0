using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Dispatching;
using Windows.Storage.Pickers;
using Windows.UI.Text;
using TaoDBM.Core;
using TaoDBM.Core.Streaming;

namespace TaoDBM.UI;

public enum WorkMode { Query, TableData }

/// <summary>WinForms 文件对话框属主包装（云445 S66 链修红）：把主窗 HWND 包成 IWin32Window，
/// 文件框 ShowDialog 挂属主后模态置顶、ESC 必达，云机无属主弹出不保证前台的同签名红根除。</summary>
public sealed class OwnerWindow : System.Windows.Forms.IWin32Window
{
    private readonly IntPtr _hwnd;
    public OwnerWindow(IntPtr hwnd) { _hwnd = hwnd; }
    public IntPtr Handle => _hwnd;
}

/// <summary>云464修红（S66 链终修后定谳）：跨进程枚举对 out-of-proc 文件对话框仍全盲——run464 去进程号
/// 过滤后 walklog 仍零 dlg-found，UIA 桌面子级扫描同盲，红场截图却实锤框前台可见；测试侧关闭通道无解，
/// 改 app 侧兜底：环境变量 TDB_DIALOG_AUTOCLOSE_MS 声明毫秒数时，ShowDialog 打开后起后台看护线程，
/// 到点对本 UI 线程可见的 #32770 对话框发 WM_CLOSE（文件框视同取消，ShowDialog 返回、关闭账照落），
/// 并落自动关闭账供测试取证。变量未设时零行为，真实用户不受影响。</summary>
internal static class DialogAutoClose
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, EnumThreadProc proc, System.IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassNameW(System.IntPtr hWnd, System.Text.StringBuilder buf, int max);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern System.IntPtr SendMessageW(System.IntPtr hWnd, uint msg, System.IntPtr wParam, System.IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(System.IntPtr hWnd);
    private delegate bool EnumThreadProc(System.IntPtr hWnd, System.IntPtr lParam);

    /// <summary>按环境变量门控启动看护；变量未设或非法返回 null。看护线程先等 done 信号（对话框正常关闭），
    /// 超时仍未关才枚举本 UI 线程可见 #32770 逐个发 WM_CLOSE 并落账。</summary>
    internal static DialogAutoCloseWatch? TryStartWatch(string tag)
    {
        var raw = Environment.GetEnvironmentVariable("TDB_DIALOG_AUTOCLOSE_MS");
        if (!int.TryParse(raw, out var ms) || ms <= 0) return null;
        return new DialogAutoCloseWatch(tag, ms, GetCurrentThreadId());
    }

    internal sealed class DialogAutoCloseWatch : IDisposable
    {
        private readonly System.Threading.ManualResetEventSlim _done = new();
        private readonly System.Threading.Thread _thread;

        internal DialogAutoCloseWatch(string tag, int autoMs, uint uiThreadId)
        {
            _thread = new System.Threading.Thread(() =>
            {
                try
                {
                    if (_done.Wait(autoMs)) return;
                    var found = 0;
                    EnumThreadWindows(uiThreadId, (h, lp) =>
                    {
                        found++;
                        var cls = new System.Text.StringBuilder(256);
                        GetClassNameW(h, cls, 256);
                        if (IsWindowVisible(h) && cls.ToString() == "#32770")
                        {
                            AppLog.Write($"[{tag}] 对话框自动关闭 WM_CLOSE cls={cls}");
                            SendMessageW(h, 0x0010, System.IntPtr.Zero, System.IntPtr.Zero);
                        }
                        return true;
                    }, System.IntPtr.Zero);
                    if (found == 0) AppLog.Write($"[{tag}] 对话框自动关闭未找到窗口");
                }
                catch (System.Exception ex)
                {
                    try { AppLog.Write($"[{tag}] 对话框自动关闭异常 {ex.GetType().Name}: {ex.Message}"); } catch { }
                }
            })
            { IsBackground = true };
            _thread.Start();
        }

        public void Dispose()
        {
            _done.Set();
            try { _thread.Join(500); } catch { /* 批8：500ms 内未退也不阻塞 UI 线程，线程为后台态随进程回收 */ }
            _done.Dispose();
        }
    }
}

/// <summary>右侧工作区的一个标签页：查询编辑器或表数据浏览。</summary>
public partial class WorkTab : Grid
{
    private readonly MainWindow _owner;
    private readonly IDbProvider _provider;
    private string _db;
    private readonly string _child;
    private readonly WorkMode _mode;

    private readonly ComboBox _dbBox = new() { MinWidth = 120, PlaceholderText = "选择库" };   // 拍板12-03：160→120，窄窗工具栏保「运行/停止/导出/更多」全入镜
    private readonly RichEditBox _editor = new()
    {
        TextWrapping = TextWrapping.NoWrap,
        FontSize = AntTokens.FontBody,
        MinHeight = 160,
        PlaceholderText = "在此输入 SQL / 过滤器 / 命令，F5 或 Ctrl+Enter 执行",
    };
    private const string DbDefaultLabel = "(默认)";   // 批8：库下拉占位字面量收敛（原散布 6 处）
    private const string DbLoadingLabel = "(加载中…)";
    private readonly DispatcherQueueTimer _hlTimer;
    private bool _applying;
    private string? _hlLastText;   // 批7：上次已刷高亮的全文快照——文本未变时跳过重刷（防抖重复触发/换肤外场景）
    private readonly Button _runBtn = new() { Content = "▶ 执行", Background = Ant.Primary, Foreground = Ant.OnPrimary, BorderThickness = new Thickness(0), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(14, 5, 14, 5) };
    private readonly Button _stopBtn = new() { Content = "■ 停止", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4), IsEnabled = false };
    private CancellationTokenSource? _runCts;
    private bool _cancelable;   // 发现69：仅令牌贯穿的流式通道可中止；整包 Execute 与 Browse 翻页点了要给明示
    private readonly Button _csvBtn = new() { Content = "导出 CSV", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _insBtn = new() { Content = "导出 INSERT", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    // 批次四格1/格2（2026-11-23）：导出格式组——Excel（xlsx）/ XML / HTML
    private readonly Button _exportMoreBtn = new() { Content = "导出 ▾", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _structBtn = new() { Content = "结构", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _addRowBtn = new() { Content = "新增行", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _importBtn = new() { Content = "导入", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _designBtn = new() { Content = "设计表", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _fakerBtn = new() { Content = "拟真数据", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _histBtn = new() { Content = "历史", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _reportBtn = new() { Content = "报表", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _assistBtn = new() { Content = "设计辅助", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };   // 格15：结果上下文入口
    private readonly Button _delKeyBtn = new() { Content = "删除此键", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _favBtn = new() { Content = "收藏", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    // 批次二格1：表单视图切换（浏览模式）；格4：粘贴数据（浏览模式）
    private readonly Button _formBtn = new() { Content = "表单", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _pasteBtn = new() { Content = "粘贴数据", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
    private bool _formMode;
    private readonly TextBlock _pageInfo = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Ant.TextSub, FontSize = AntTokens.FontMinor };
    private readonly Button _prevBtn = new() { Content = "◀ 上一页", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(8, 3, 8, 3) };
    private readonly Button _nextBtn = new() { Content = "下一页 ▶", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(8, 3, 8, 3) };
    // D⑦：分页可调可跳页——每页行数下拉＋页码跳转；浏览筛选框（当前结果关键字过滤）
    private readonly ComboBox _pageSizeBox = new() { Width = 110, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _pageJumpBox = new() { Width = 64, VerticalAlignment = VerticalAlignment.Center, PlaceholderText = "页码" };
    private readonly TextBox _browseFilterBox = new() { Width = 150, VerticalAlignment = VerticalAlignment.Center, PlaceholderText = "筛选列/值" };

    private readonly ScrollViewer _resultsHost = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly TextBox _messageBox = new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = (FontFamily)Application.Current.Resources["AntMono"],
        FontSize = AntTokens.FontMinor,
        MinHeight = 64,
        MaxHeight = 140,
        PlaceholderText = "消息",
    };
    // B②：底部结果条——钉死页签底部、固定行高（行数 · 耗时 · 时间），数据多走内部滚动
    private readonly TextBlock _resultBar = new()
    {
        FontSize = AntTokens.FontMinor,
        Foreground = Ant.TextSub,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(10, 0, 10, 0),
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    // 原型204：结果统计徽标——总行数/列数/虚拟滚动口径（真实数据，不造数；随结果刷新）
    private readonly TextBlock _statRows = new() { FontSize = AntTokens.FontMinor, Foreground = Ant.Primary, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock _statCols = new() { FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub };
    private readonly TextBlock _statVirt = new() { FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, Text = "虚拟滚动 开" };
    // B⑦：Ctrl+F 结果集查找条——按关键字过滤当前结果行，Esc 清空恢复
    private readonly TextBox _findBox = new()
    {
        PlaceholderText = "查找（关键字过滤，Esc 清空）",
        FontSize = AntTokens.FontMinor,
        MinWidth = 260,
    };
    private readonly TextBlock _findHint = new()
    {
        FontSize = AntTokens.FontMinor,
        Foreground = Ant.TextSub,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 0, 0),
    };
    private List<QueryResult> _lastFull = new();

    // 原型202：下部页签容器——[结果/执行计划/消息]（Navicat 式下部页签），三视图收进同一页签区
    private readonly Button _tabResultBtn = new() { Content = "结果" };
    private readonly Button _tabPlanBtn = new() { Content = "执行计划" };
    private readonly Button _tabMsgBtn = new() { Content = "消息" };
    private readonly ScrollViewer _planHost = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = new Thickness(8),
    };
    private FrameworkElement? _viewResults, _viewPlan, _viewMsg;

    private List<QueryResult> _last = new();
    private QueryResult? _browseResult;
    private List<ColumnSpec> _cols = new();
    private int _offset;
    private int _pageSize = 200;   // D⑦：分页可调（原写死 200）
    private bool _busy;
    /// <summary>审查黄3：执行中状态对外可见，关页签链路据此先走停止。</summary>
    public bool IsBusy => _busy;
    /// <summary>审查黄3：页签是否仍在页签栏在册；销册前置假，执行回写前判在册。</summary>
    public bool TabAttached { get; internal set; } = true;

    // 表名候选预载（融合远端 D-12 能力：补全候选含当前库表名；弹层本体用格1 键盘化实现）
    private List<string> _tables = new();
    private bool _tablesLoading;
    private bool _isRelational => _provider is RelationalProvider;
    private readonly Dictionary<string, double> _colWidths = new();   // 格9：用户拖拽列宽（键=查询文本|列名 或 browse:库.表|列名）

    // ---------- P1-01 错误横幅 / P1-02 脏标记 ----------

    private readonly TextBlock _errorText = new()
    {
        IsTextSelectionEnabled = true,
        TextWrapping = TextWrapping.Wrap,
        FontSize = AntTokens.FontMinor,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(6, 0, 0, 0),
    };
    private readonly Button _errorCopyBtn = new()
    {
        Content = "复制详情",
        Padding = new Thickness(10, 2, 10, 2),
        VerticalAlignment = VerticalAlignment.Center,
        FontSize = AntTokens.FontMinor,
    };
    private readonly Border _errorBanner = new()
    {
        Visibility = Visibility.Collapsed,
        Padding = new Thickness(12, 8, 12, 8),
        Margin = new Thickness(0, 0, 0, 4),
        CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusLg),
    };

    private bool _dirty;
    /// <summary>未保存标记（P1-02）：编辑器变更置脏，保存成功清脏。</summary>
    public bool IsDirty => _dirty;
    /// <summary>脏标记变化通知（页签标题 ● 前缀由主窗维护）。</summary>
    public event Action? DirtyChanged;
    private void SetDirty(bool v)
    {
        if (_dirty == v) return;
        _dirty = v;
        try { DirtyChanged?.Invoke(); } catch { /* 通知失败不干扰业务 */ }
    }

    /// <summary>P1-01：错误走红色横幅（全文可选中、可复制详情）；成功/引导仍走状态文本区。</summary>
    private void ShowError(string msg)
    {
        _errorText.Text = msg;
        _errorBanner.Visibility = Visibility.Visible;
        _messageBox.Text = "";
        SwitchLowerTab(2);   // 原型202：出错自动切到消息页签，横幅可见
        Core.AppLog.Write($"[错误横幅] {msg}");
    }

    /// <summary>收起错误横幅（下一次成功执行后调用）。</summary>
    private void ClearError()
    {
        if (_errorBanner.Visibility == Visibility.Collapsed) return;
        _errorBanner.Visibility = Visibility.Collapsed;
        Core.AppLog.Write("[错误横幅] 收起");
    }

    /// <summary>原型202：下部页签切换——0 结果 / 1 执行计划 / 2 消息（Navicat 式下部页签）；布局未建好时静默跳过。</summary>
    private void SwitchLowerTab(int idx)
    {
        if (_viewResults is null || _viewPlan is null || _viewMsg is null) return;
        var views = new[] { _viewResults, _viewPlan, _viewMsg };
        var tabs = new[] { _tabResultBtn, _tabPlanBtn, _tabMsgBtn };
        for (int i = 0; i < views.Length; i++)
        {
            bool on = i == idx;
            views[i].Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            tabs[i].Background = on ? Ant.Card : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            tabs[i].Foreground = on ? Ant.Text : Ant.TextSub;
            tabs[i].BorderBrush = on ? Ant.Primary : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    /// <summary>原型202：执行计划页签——取最近一次 EXPLAIN 结果解析成计划树＋瓶颈注记（与诊断中心同源 ExplainPlanEngine.Parse/Annotate）。</summary>
    private void RenderPlanTab()
    {
        var panel = new StackPanel { Spacing = 4 };
        var lines = new List<string>();
        foreach (var r in _last)
        {
            int ci = 0;
            var cols = r.Columns;
            for (int i = 0; i < cols.Count; i++)
            {
                var n = (cols[i] ?? "").ToLowerInvariant();
                if (n.Contains("detail") || n.Contains("plan") || n.Contains("explain")) { ci = i; break; }
            }
            foreach (var row in r.Rows)
                if (row is not null && row.Length > ci)
                    lines.Add(Convert.ToString(row[ci]) ?? "");
        }
        if (lines.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "（暂无执行计划：点工具栏「⏱ 解释计划」或编辑器右键「执行计划」。）",
                FontSize = AntTokens.FontMinor,
                Foreground = Ant.TextSub,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        else
        {
            var plan = ExplainPlanEngine.Parse(string.Join("\n", lines));
            var findings = ExplainPlanEngine.Annotate(plan);
            foreach (var node in plan.Flat)
                panel.Children.Add(new TextBlock
                {
                    Text = node.Text,
                    FontSize = AntTokens.FontMinor,
                    Margin = new Thickness(Math.Min(node.Depth, 8) * 16, 0, 0, 0),
                    Foreground = Ant.Text,
                    FontFamily = (FontFamily)Application.Current.Resources["AntMono"],
                    TextWrapping = TextWrapping.Wrap,
                });
            if (findings.Count == 0)
            {
                panel.Children.Add(new TextBlock { Text = "✓ 未发现全表扫描 / 文件排序 / 临时表等瓶颈。", FontSize = AntTokens.FontMinor, Foreground = Ant.Primary });
            }
            else
            {
                foreach (var f in findings)
                {
                    panel.Children.Add(new TextBlock { Text = $"[{f.Code}] {f.Message}", FontSize = AntTokens.FontMinor, Foreground = f.Severity == "danger" ? Ant.Error : Ant.Primary, TextWrapping = TextWrapping.Wrap });
                    panel.Children.Add(new TextBlock { Text = "    建议：" + f.Suggestion, FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap });
                }
            }
        }
        _planHost.Content = panel;
    }

    public WorkTab(MainWindow owner, IDbProvider provider, string db, string child, WorkMode mode, string? initialSql, string? sourceFile = null)
    {
        _owner = owner;
        _provider = provider;
        _db = db;
        _child = child;
        _mode = mode;
        SourceFile = sourceFile ?? "";

        // 覆盖补充批（2026-12-07 穷极覆盖令）：导入/表单切换补置文锚点（断言清单第5/15项）
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_importBtn, "work-import");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_formBtn, "FormViewToggle");

        // 预修批修红（同根 Grid「F1」游离 tooltip 一类）：本页签也挂加速键（Ctrl+F 等），
        // 置 Hidden 关掉框架的加速键 tooltip 展示，快捷键行为不变
        KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;

        // 发现152：外观偏好生效——结果网格字体字号随设置（挂在结果宿主上沿视觉树继承，
        // 单元格未显式设 FontFamily 即生效；字号被单元格令牌显式接管的部分归云测首验）
        var fontPrefs = UiFontPrefs.Load();
        _resultsHost.FontFamily = new FontFamily(fontPrefs.GridFontFamily);
        _resultsHost.FontSize = fontPrefs.GridFontSize;

        _hlTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _hlTimer.Interval = TimeSpan.FromMilliseconds(250);
        _hlTimer.Tick += (_, _) => { _hlTimer.Stop(); ApplyHighlight(skipIfUnchanged: true); };
        if (mode == WorkMode.Query)
        {
            _editor.TextChanged += (_, _) => { if (!_applying) { _hlTimer.Stop(); _hlTimer.Start(); SetDirty(true); } };
            _editor.TextChanged += OnAutoCompleteTextChanged;   // ㉔：输入即弹（设置页开关默认开，Ctrl+Space 兜底不变）
            _editor.Loaded += (_, _) => SetEditorFont();
            Ant.ThemeApplied += OnThemeApplied;
            Unloaded += (_, _) => { Ant.ThemeApplied -= OnThemeApplied; _hlTimer.Stop(); };   // 审查黄4：页签卸载补停高亮定时器，防关闭后仍触发
            AttachEditorOps();   // 批次一：编辑器右键菜单＋快捷键操作集
            EnsureTables();   // 融合远端 D-12：补全候选预载当前库表名（弹层本体用格1 键盘化实现）
        }

        // 层色底定律：标签页根板显式挂主题底色，中间内容靠网格自带层色与描边，不依赖系统纯黑
        Background = Ant.Bg;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                                          // 0 工具栏
        RowDefinitions.Add(new RowDefinition { Height = mode == WorkMode.Query ? GridLength.Auto : new GridLength(0) });             // 1 编辑器
        RowDefinitions.Add(new RowDefinition { Height = mode == WorkMode.Query ? GridLength.Auto : new GridLength(0) });             // 2 B⑤ 可拖分栏
        // D-8 修红（2026-11-22 老板令）：结果区此前挂 Auto 行随内容缩成小条、下方空 Star 行整片留白——
        // 对齐 Navicat/DBeaver 口径：结果区撑满剩余空间，数据多时出滚动条
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });                                     // 3 结果区
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                                          // 4 B⑦ 查找条（默认收起）
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                                          // 5 B② 结果条（钉底固定行高）
        // 原型202：消息区收进下部页签容器（原第 6 行撤除），与结果/执行计划同区切换

        // 工具栏（B⑥：高频留一级，低频收「更多」分组菜单）
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(12, 10, 12, 10) };
        bar.Children.Add(_dbBox);
        bar.Children.Add(_runBtn);
        bar.Children.Add(_stopBtn);
        // D⑤：导出收成一个菜单——CSV / INSERT 并入「导出 ▾」（原三个并列按钮）
        // B⑥：低频项收进「更多 ▾」——Flyout 内保留原按钮（名称/AutomationId 不变，走查先点「更多」再点目标）
        // 云540 编译红收口：morePanel/moreFlyout 与 MoreLow 局部函数上移到查询分支之前（局部函数在捕获变量赋值前调用即 CS0168/使用未赋值），形参 Button 放宽为 ButtonBase（ToggleButton 同收，CS1503）
        var morePanel = new StackPanel { Orientation = Orientation.Vertical, Spacing = 6, Margin = new Thickness(10) };
        var moreFlyout = new Flyout { Content = morePanel };
        var moreBtn = new Button { Content = "更多 ▾", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(moreBtn, "work-more");
        moreBtn.Flyout = moreFlyout;
        void MoreLow(Microsoft.UI.Xaml.Controls.Primitives.ButtonBase b)
        {
            morePanel.Children.Add(b);
            b.Click += (_, _) => moreFlyout.Hide();
        }
        if (mode == WorkMode.Query)
        {
            // 拍板（12-03 老板令「落码收窄，窄窗不裁」）：解释计划/格式化/仅选中收进「更多」——
            // 原型四件套按设计幅面排布，标准窄窗（详情栏展开约 450px 可视区）放不下即右缘裁切（一票重扣）；
            // 三钮与右键菜单同源操作不另造实现，AutomationId 不变，走查与用户入口仅层级变化
            var explainBtn = new Button { Content = "⏱ 解释计划", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(explainBtn, "work-explain");
            explainBtn.Click += (_, _) => _ = ExplainCurrent();
            var formatBtn = new Button { Content = "✨ 格式化", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(formatBtn, "work-format");
            formatBtn.Click += (_, _) => BeautifySql();
            var selOnlyBtn = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = "☑ 仅选中", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(selOnlyBtn, "work-run-selection");
            selOnlyBtn.Click += (_, _) =>
            {
                if (selOnlyBtn.IsChecked != true) return;
                var sel = SelectedText();
                if (sel.Length == 0) { _messageBox.Text = "仅选中已开：先在编辑器里选中要执行的语句，再点「▶ 执行」。"; selOnlyBtn.IsChecked = false; return; }
                _ = RunOrRefresh(sel);
            };
            MoreLow(explainBtn);
            MoreLow(formatBtn);
            MoreLow(selOnlyBtn);
        }
        if (provider is not (MongoProvider or RedisProvider)) MoreLow(_insBtn);
        bar.Children.Add(_exportMoreBtn);   // D⑤：CSV/INSERT/Excel/XML/HTML 收成一个「导出 ▾」菜单
        if (mode == WorkMode.TableData && provider.SupportsBrowse && provider.IsNoSql == false)
        {
            bar.Children.Add(_structBtn);
            bar.Children.Add(_addRowBtn);
            bar.Children.Add(_importBtn);
            bar.Children.Add(_designBtn);
            MoreLow(_fakerBtn);
            if (provider is RelationalProvider) MoreLow(_formBtn);   // 批次二格1：表单视图（关系库浏览页）
            MoreLow(_pasteBtn);   // 批次二格4：粘贴数据
        }
        if (mode == WorkMode.TableData && provider is RedisProvider && child.Length > 0)
        {
            bar.Children.Add(_delKeyBtn);   // Redis 键详情页：删除当前键
            _delKeyBtn.Click += (_, _) => _ = DeleteKeyAsync();
        }
        if (mode == WorkMode.Query) { MoreLow(_favBtn); MoreLow(_histBtn); }
        MoreLow(_reportBtn);
        MoreLow(_assistBtn);
        bar.Children.Add(moreBtn);
        bar.Children.Add(new TextBlock { Text = "　", Width = 8 });
        bar.Children.Add(_prevBtn);
        bar.Children.Add(_pageInfo);
        bar.Children.Add(_nextBtn);
        bar.Children.Add(_pageSizeBox);   // D⑦：每页行数
        bar.Children.Add(_pageJumpBox);   // D⑦：页码跳转
        bar.Children.Add(_browseFilterBox);   // D⑦：浏览筛选（当前结果关键字过滤）
        Children.Add(bar);
        SetRow(bar, 0);

        if (mode == WorkMode.Query)
        {
            Children.Add(_editor); SetRow(_editor, 1); _editor.Height = 170;
            // B⑤：编辑器与结果区之间可拖分栏——悬停高亮（↕光标因 WinUI 3 无公开光标 API 撤除，同 GridBuilder 口径），拖完即用（会话随页签）
            var vsplit = new Border
            {
                Height = 6,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(vsplit, "work-vsplit");
            bool vDrag = false; double vStartY = 0, vStartH = 0;
            vsplit.PointerEntered += (_, _) =>
            {
                vsplit.Background = Ant.Primary;
            };
            vsplit.PointerExited += (_, _) => { if (!vDrag) vsplit.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); };
            vsplit.PointerPressed += (_, e) => { vDrag = true; vStartY = e.GetCurrentPoint(vsplit).Position.Y; vStartH = _editor.Height; vsplit.CapturePointer(e.Pointer); e.Handled = true; };
            vsplit.PointerMoved += (_, e) =>
            {
                if (!vDrag) return;
                double dy = e.GetCurrentPoint(vsplit).Position.Y - vStartY;
                _editor.Height = Math.Clamp(vStartH + dy, 60, 600);
                e.Handled = true;
            };
            vsplit.PointerReleased += (_, e) =>
            {
                if (!vDrag) return;
                vDrag = false;
                vsplit.ReleasePointerCapture(e.Pointer);
                vsplit.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                e.Handled = true;
            };
            Children.Add(vsplit);
            SetRow(vsplit, 2);
            // 分栏插入后结果区/结果条/消息区顺延一行
        }

        _resultsHost.Padding = new Thickness(4);
        // 原型204：结果区顶部统计徽标行——总行数/列数/虚拟滚动（真实口径，随结果刷新）；结果宿主下移一行
        var statsStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(12, 6, 12, 6) };
        statsStrip.Children.Add(_statRows);
        statsStrip.Children.Add(_statCols);
        statsStrip.Children.Add(_statVirt);
        var resultStack = new Grid();
        resultStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        resultStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        resultStack.Children.Add(statsStrip);
        SetRow(statsStrip, 0);
        resultStack.Children.Add(_resultsHost);
        SetRow(_resultsHost, 1);
        // 修红：resultStack 只经 lowerRegion/tabContent 上树（根第3行），不得再直挂根 Grid——同一元素两个父级触发 XAML 0x800F1000「No installed components were detected」（新建查询/查看数据页签全炸根因）

        var msgBorder = new Border
        {
            Child = _messageBox,
            Margin = new Thickness(8, 4, 8, 8),
            BorderBrush = Ant.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusLg),
            // 视觉对齐批（2026-11-30）：消息区补釉面卡底（AntCard 资源，换肤时纵向釉面渐变）
            Background = (Brush?)Application.Current.Resources["AntCard"],
        };
        // P1-01 错误横幅：浅红底＋Ant.Error 左边条，消息全文可选中，附「复制详情」
        _errorBanner.Background = Ant.ErrorBg;   // 批8：底色收进 Ant 令牌，换肤跟随（原硬编码 ARGB 不随主题）
        _errorBanner.BorderBrush = Ant.Error;
        _errorBanner.BorderThickness = new Thickness(3, 1, 1, 1);
        // 全量评图（2026-12-04）：横向 StackPanel 给子元素无界宽度，_errorText 的 Wrap 永不生效致长文案右缘硬裁；
        // 改 Grid（图标 Auto/文本 */按钮 Auto），文本列受约束宽度换行，与 FlowPanel 换行批同族口径
        var bannerGrid = new Grid { ColumnSpacing = 4 };
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
        _errorBanner.Child = bannerGrid;
        var bannerIcon = new TextBlock { Text = "⚠", VerticalAlignment = VerticalAlignment.Center, Foreground = Ant.Error };
        Grid.SetColumn(bannerIcon, 0);
        bannerGrid.Children.Add(bannerIcon);
        Grid.SetColumn(_errorText, 1);
        bannerGrid.Children.Add(_errorText);
        Grid.SetColumn(_errorCopyBtn, 2);
        bannerGrid.Children.Add(_errorCopyBtn);
        _errorCopyBtn.Click += (_, _) =>
        {
            try
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(_errorText.Text);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                _messageBox.Text = "错误详情已复制。";
            }
            catch { /* 剪贴板失败不影响业务 */ }
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_errorBanner, "work-error-banner");

        var msgArea = new StackPanel { Margin = new Thickness(8, 4, 8, 8) };
        msgArea.Children.Add(_errorBanner);
        msgArea.Children.Add(msgBorder);

        // 原型202：下部页签容器——[结果/执行计划/消息]（Navicat 式），结果区/消息区/计划区收进同一页签区
        _viewResults = resultStack;
        _viewPlan = _planHost;
        _viewMsg = msgArea;
        var tabHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new Thickness(8, 4, 8, 0) };
        var tabBtns = new[] { _tabResultBtn, _tabPlanBtn, _tabMsgBtn };
        var tabIds = new[] { "work-tab-result", "work-tab-plan", "work-tab-message" };
        for (int i = 0; i < tabBtns.Length; i++)
        {
            var idx = i;
            tabBtns[i].CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd);
            tabBtns[i].Padding = new Thickness(12, 4, 12, 4);
            tabBtns[i].BorderThickness = new Thickness(0, 0, 0, 2);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(tabBtns[i], tabIds[i]);
            tabBtns[i].Click += (_, _) => SwitchLowerTab(idx);
            tabHeader.Children.Add(tabBtns[i]);
        }
        var tabContent = new Grid();
        tabContent.Children.Add(_viewResults);
        tabContent.Children.Add(_viewPlan);
        tabContent.Children.Add(_viewMsg);
        var lowerRegion = new Grid();
        lowerRegion.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lowerRegion.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        lowerRegion.Children.Add(tabHeader);
        SetRow(tabHeader, 0);
        lowerRegion.Children.Add(tabContent);
        SetRow(tabContent, 1);
        Children.Add(lowerRegion);
        SetRow(lowerRegion, 3);
        SwitchLowerTab(0);   // 默认落在结果页签

        // B②：底部结果条钉死页签底部、固定行高——行数 · 耗时 · 时间，数据多走内部滚动
        var resultBarHost = new Border
        {
            Child = _resultBar,
            Height = 26,
            Background = (Brush?)Application.Current.Resources["AntCard"],
            BorderBrush = Ant.Border,
            BorderThickness = new Thickness(0, 1, 0, 0),
        };
        Children.Add(resultBarHost);
        SetRow(resultBarHost, 5);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_resultBar, "work-result-bar");

        // B⑦：Ctrl+F 结果集查找条——默认收起，Ctrl+F 唤起，Esc 清空恢复
        var findBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Padding = new Thickness(8, 4, 8, 4) };
        findBar.Children.Add(_findBox);
        findBar.Children.Add(_findHint);
        var findHost = new Border { Child = findBar, Background = (Brush?)Application.Current.Resources["AntCard"], BorderBrush = Ant.Border, BorderThickness = new Thickness(0, 1, 0, 1), Visibility = Visibility.Collapsed };
        Children.Add(findHost);
        SetRow(findHost, 4);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_findBox, "work-find-box");
        _findBox.TextChanged += (_, _) => ApplyFindFilter();
        _findBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                _findBox.Text = "";
                findHost.Visibility = Visibility.Collapsed;
                _editor?.Focus(FocusState.Programmatic);
                e.Handled = true;
            }
        };
        var ctrlF = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Modifiers = Windows.System.VirtualKeyModifiers.Control, Key = Windows.System.VirtualKey.F };
        KeyboardAccelerators.Add(ctrlF);
        ctrlF.Invoked += (_, args) =>
        {
            findHost.Visibility = Visibility.Visible;
            _findBox.Focus(FocusState.Programmatic);
            args.Handled = true;
        };

        // UIA 自动化标识（界面自动化走查定位用）
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_editor, "work-editor");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_runBtn, "work-run");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_stopBtn, "work-stop");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_csvBtn, "work-csv");
        // 云444修红（S78 实锤）：D⑤ 把导出收进「导出 ▾」菜单后 _exportMoreBtn 无标识，走查找不到入口——补 automationId
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_exportMoreBtn, "work-export");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_messageBox, "work-message");
        // 发现72：TextBox 的 UIA Name 默认只暴露 PlaceholderText（「消息」），消息正文读屏与走查断言都拿不到——文本变化同步到 Name
        _messageBox.TextChanged += (_, _) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            _messageBox, _messageBox.Text.Length > 0 ? _messageBox.Text : "消息");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_pageInfo, "work-pageinfo");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_resultsHost, "work-results");

        _runBtn.Click += (_, _) => _ = RunOrRefresh();
        // 点停插桩批（12-03）：点击到达即落账——「点了没反应」与「点没送到」的分界线就在这条账上
        _stopBtn.Click += (_, _) =>
        {
            AppLog.Write($"[点停账] click received: busy={_busy} cancelable={_cancelable} stopEnabled={_stopBtn.IsEnabled}");
            RequestStop();
        };
        // D⑤：导出收成一个菜单——CSV / INSERT 并入「导出 ▾」（原三个并列按钮）
        // 页签化对账批：多结果集与浏览范围轻选择改菜单内联子菜单，打开时按当前结果态重建，不再弹窗打断
        var exportMenu = new MenuFlyout();
        exportMenu.Opening += (_, _) => RebuildExportMenu(exportMenu);
        RebuildExportMenu(exportMenu);   // 初次构建
        _exportMoreBtn.Flyout = exportMenu;
        _structBtn.Click += (_, _) => _ = ShowStructure();
        _addRowBtn.Click += (_, _) => _ = EditRow(null);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_importBtn, "ImportXlsx");   // 批次四格1：导入入口锚点
        _importBtn.Click += (_, _) => _ = ImportCsv();
        _pasteBtn.Click += (_, _) => _ = UI.PastePreviewDialog.Show(_owner, this, _provider, _db, _child.Length > 0 ? _child : "main");   // 批次二格4
        _formBtn.Click += (_, _) =>   // 批次二格1：网格/表单双视图切换
        {
            _formMode = !_formMode;
            _formBtn.Content = _formMode ? "网格" : "表单";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_formBtn, "FormViewToggle");
            if (_browseResult is not null && _isRelational)
            {
                if (_formMode)
                {
                    var host = new FormViewHost(this);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(host, "FormViewHost");
                    host.Render(_offset);
                    _resultsHost.Content = host;
                }
                else ShowResult(_browseResult, editable: true);
            }
        };
        _designBtn.Click += (_, _) => _owner.OpenDesignerTab(_provider, _db, _child.Length > 0 ? _child : null, _cols.Count > 0 ? _cols : null);   // U2：表设计器内嵌页签（格5 增强随 Tab 迁移）
        _fakerBtn.Click += (_, _) => _owner.OpenPanelTab($"拟真数据 · {(_child.Length > 0 ? _child : "main")}", () => UI.FakerDialog.BuildPanel(_owner, _provider, _db, _child.Length > 0 ? _child : "main"));
        _histBtn.Click += (_, _) => ShowHistory();
        _favBtn.Click += (_, _) => ShowFavorites();
        _reportBtn.Click += (_, _) => _ = ShowReport();
        _assistBtn.Click += (_, _) =>
        {
            // 格15：结果入口——把当前首结果集快照带进设计助手（图表输入预填）
            var info = new NodeInfo { Kind = NodeKind.Database, Profile = _provider.Profile, Provider = _provider, Db = _db, Name = _db };
            var tbl = _child.Length > 0 ? _child : null;
            _owner.OpenPanelTab(tbl is null ? "设计辅助" : $"设计辅助 · {tbl}", () => UI.DesignAssistDialog.BuildPanel(_owner, info, table: tbl, last: _last?.Count > 0 ? _last[0] : null));
        };
        _prevBtn.Click += (_, _) => { if (_offset >= _pageSize) { _offset -= _pageSize; _ = RunOrRefresh(); } };
        _nextBtn.Click += (_, _) => { _offset += _pageSize; _ = RunOrRefresh(); };
        // D⑦：分页可调可跳页——每页行数下拉＋页码跳转；表浏览筛选框（当前页关键字过滤）
        _pageSizeBox.ItemsSource = new[] { "每页 50", "每页 100", "每页 200", "每页 500" };
        _pageSizeBox.SelectedIndex = 2;
        _pageSizeBox.SelectionChanged += (_, _) =>
        {
            if (_pageSizeBox.SelectedItem is ComboBoxItem ci && ci.Tag is int n) { _pageSize = n; _offset = 0; _ = RunOrRefresh(); }
        };
        _pageJumpBox.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            if (int.TryParse(_pageJumpBox.Text?.Trim(), out var page) && page >= 1)
            {
                _offset = (page - 1) * _pageSize;
                _ = RunOrRefresh();
            }
            e.Handled = true;
        };
        _browseFilterBox.TextChanged += (_, _) => ApplyBrowseFilter();
        AddAccelerator(Windows.System.VirtualKey.F5, Windows.System.VirtualKeyModifiers.None, RunNow);
        AddAccelerator(Windows.System.VirtualKey.Enter, Windows.System.VirtualKeyModifiers.Control, RunNow);
        AddAccelerator(Windows.System.VirtualKey.Space, Windows.System.VirtualKeyModifiers.Control, ShowComplete);
        if (mode == WorkMode.Query) AddAccelerator(Windows.System.VirtualKey.S, Windows.System.VirtualKeyModifiers.Control, () => _ = SaveSourceFileAsync());

        _dbBox.ItemsSource = new List<string> { string.IsNullOrEmpty(db) ? DbDefaultLabel : db };
        _dbBox.SelectedIndex = 0;
        _dbBox.SelectionChanged += (_, _) =>
        {
            if (_dbBox.SelectedItem is string s && s != DbDefaultLabel && s != DbLoadingLabel) _db = s;
        };
        _ = LoadDatabaseListAsync(db);   // 整改二批格2：异步加载全部库

        if (initialSql != null) EditorText = initialSql;
        if (mode == WorkMode.TableData) EditorText = "";

        UpdateButtons();
        if (mode == WorkMode.TableData) _ = RunOrRefresh();
    }

    /// <summary>整改二批格2：库下拉异步加载全部库，当前库选中；加载中占位，失败回退单项并横幅提示。</summary>
    private async Task LoadDatabaseListAsync(string currentDb)
    {
        try
        {
            _dbBox.ItemsSource = new List<string> { DbLoadingLabel };
            _dbBox.SelectedIndex = 0;
            var dbs = await _provider.GetDatabases();
            if (dbs.Count == 0) throw new InvalidOperationException("库列表为空");
            var items = new List<string>(dbs);
            if (string.IsNullOrEmpty(currentDb)) items.Insert(0, DbDefaultLabel);
            else if (!items.Contains(currentDb)) items.Insert(0, currentDb);
            _dbBox.ItemsSource = items;
            _dbBox.SelectedItem = string.IsNullOrEmpty(currentDb) ? DbDefaultLabel : currentDb;
            AppLog.Write($"[库下拉] 已加载 {dbs.Count} 个库");
        }
        catch (Exception ex)
        {
            _dbBox.ItemsSource = new List<string> { string.IsNullOrEmpty(currentDb) ? DbDefaultLabel : currentDb };
            _dbBox.SelectedIndex = 0;
            ShowError(HumanError.Say(ex, "库列表加载失败"));
            AppLog.Write("[库下拉] error=" + ex.Message.Replace('\r', ' ').Replace('\n', ' '));
        }
    }

    private void AddAccelerator(Windows.System.VirtualKey key, Windows.System.VirtualKeyModifiers mod, Action action)
    {
        var acc = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = mod };
        acc.Invoked += (s, e) => { e.Handled = true; action(); };
        KeyboardAccelerators.Add(acc);
    }

    /// <summary>归属 .sql 文件路径（需求合并稿第一章之二：Ctrl+S 覆盖保存用；空=未归属，另存）。</summary>
    public string SourceFile { get; set; } = "";

    /// <summary>云460修红（S66 链定谳）：文件对话框统一记账——打开账→ShowDialog（挂主窗属主）→关闭账
    /// （result=okText/取消）；ShowDialog 抛异常时记异常账＋关闭账 result=异常 后原样抛出（外层 catch 照旧提示）。
    /// 另存/导出/导入三处共用：run460 实锤打开账后无任何后续账＝异常路径无关闭账，测试等关闭回执 240s 必红；
    /// 落账后异常路径也有地面真值，同类问题一次定位。走查关闭锚为前缀匹配，result 文案变化不影响测试计划。
    /// 云464：另接 app 侧自动关闭看护（TDB_DIALOG_AUTOCLOSE_MS 门控，见 DialogAutoClose）——跨进程枚举
    /// 对 out-of-proc 文件对话框全盲，测试侧关不掉的框由 app 自己在超时后收掉，关闭账必落。</summary>
    private System.Windows.Forms.DialogResult ShowFileDialogWithLog(System.Windows.Forms.FileDialog dlg, string tag, string okText = "保存")
    {
        AppLog.Write($"[{tag}] 对话框打开");
        using var autoWatch = DialogAutoClose.TryStartWatch(tag);
        try
        {
            var r = dlg.ShowDialog(new OwnerWindow(WinRT.Interop.WindowNative.GetWindowHandle(_owner)));
            AppLog.Write($"[{tag}] 对话框关闭 result={(r == System.Windows.Forms.DialogResult.OK ? okText : "取消")}");
            return r;
        }
        catch (Exception ex)
        {
            AppLog.Write($"[{tag}] 对话框异常 {ex.GetType().Name}: {ex.Message}");
            AppLog.Write($"[{tag}] 对话框关闭 result=异常");
            throw;
        }
    }

    /// <summary>Ctrl+S：有归属文件直接覆盖（UTF-8）；否则另存对话框（UTF-8 默认，可 BOM / GBK）。只写文件不执行。P1-02 起公开供关脏页签确认复用。
    /// 页签化对账批：编码选择改就地下拉气泡后本方法无等待点，保留 Task 签名兼容关脏页签确认复用。</summary>
    public Task SaveSourceFileAsync()
    {
        if (_mode != WorkMode.Query) { _messageBox.Text = "表数据页没有可保存的 SQL。"; return Task.CompletedTask; }
        // 批8：折叠未展开时保存会把 [fold:] 标记写进文件、原文丢失，先拦下提示展开
        if (_folder.PendingCount > 0)
        {
            _messageBox.Text = $"还有 {_folder.PendingCount} 处折叠未展开，请先全部展开再保存，避免折叠标记写进文件。";
            return Task.CompletedTask;
        }
        try
        {
            var sql = EditorText;
            if (SourceFile.Length > 0)
            {
                Core.SqlFileIo.Save(SourceFile, sql);
                _messageBox.Text = $"已保存到 {SourceFile}";
                SetDirty(false);
                ClearError();
                return Task.CompletedTask;
            }

            // #216 同款预防：WinUI FileSavePicker 在 Server 会话原生崩溃（导出路径 c22a0575 已换）；
            // 另存统一走 WinForms 经典对话框，失败落 managed catch
            using var picker = new System.Windows.Forms.SaveFileDialog
            {
                Title = "另存 SQL",
                Filter = "SQL 文件 (*.sql)|*.sql",
                FileName = "未命名.sql",
            };
            // 云444/445/460修红（S66 链定谳）：另存框统一走记账 helper——落账作地面真值、挂主窗属主保前台模态、
            // 异常路径也有关闭账（此前 run460 实锤异常时零后续账，测试等回执 240s 必红）
            if (ShowFileDialogWithLog(picker, "另存") != System.Windows.Forms.DialogResult.OK) return Task.CompletedTask;
            var savePath = picker.FileName;

            // 页签化对账批：保存编码轻选择改消息条上方就地下拉气泡——三档编码按钮直选，点选即落盘，不再弹窗打断
            void SaveWithEncoding(int encIdx)
            {
                Core.SqlFileIo.Save(savePath, sql, gbk: encIdx == 2, bom: encIdx == 1);
                SourceFile = savePath;
                _messageBox.Text = $"已另存到 {savePath}";
                SetDirty(false);
                ClearError();
            }
            var encPanel = new StackPanel { Spacing = AntTokens.SpaceSm };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(encPanel, "bubble-save-encoding");
            encPanel.Children.Add(new TextBlock { Text = $"选择「{System.IO.Path.GetFileName(savePath)}」的保存编码", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub });
            var encRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = AntTokens.SpaceSm };
            foreach (var (label, idx) in new[] { ("UTF-8", 0), ("UTF-8（带 BOM）", 1), ("GBK", 2) })
            {
                var b = new Button { Content = label, BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(b, $"save-encoding-{idx}");
                var captured = idx;
                b.Click += (_, _) =>
                {
                    if (Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.GetAttachedFlyout(_messageBox) is Microsoft.UI.Xaml.Controls.Flyout f) f.Hide();
                    SaveWithEncoding(captured);
                };
                encRow.Children.Add(b);
            }
            encPanel.Children.Add(encRow);
            BubbleCard.Show(_messageBox, encPanel, "bubble-save-encoding");
        }
        catch (Exception ex)
        {
            ShowError(HumanError.Say(ex, "保存失败"));
        }
        return Task.CompletedTask;
    }

    private async void RunNow()
        => await Safe.RunAsync(() => RunOrRefresh(), "立即执行");   // 修红：async void 直抛会成停存异常，统一 Safe.RunAsync 兜底

    private void UpdateButtons()
    {
        bool browse = _mode == WorkMode.TableData && _provider.SupportsBrowse;
        _prevBtn.Visibility = browse || _mode == WorkMode.TableData ? Visibility.Visible : Visibility.Collapsed;
        _nextBtn.Visibility = _prevBtn.Visibility;
        _pageInfo.Visibility = _prevBtn.Visibility;
        _pageSizeBox.Visibility = browse ? Visibility.Visible : Visibility.Collapsed;   // D⑦：分页控件随浏览态显隐
        _pageJumpBox.Visibility = _pageSizeBox.Visibility;
        _browseFilterBox.Visibility = _pageSizeBox.Visibility;
        _prevBtn.IsEnabled = _offset > 0;
    }

    // D⑦：浏览分页显示收拢——三分支共用（显示＋分页按钮态＋页码文案）；hits=筛选命中总数
    private void ShowBrowsePage(QueryResult r, Action<int>? onRowTap = null, bool editable = false, string unit = "行", string suffix = "", int? hits = null)
    {
        ShowResult(r, editable: editable, onRowTap: onRowTap);
        // 发现52：零行不再显示「第 1-0 行」倒挂
        _pageInfo.Text = r.TotalRows is long t
            ? (r.Rows.Count == 0
                ? $"共 {t:N0} {unit}{suffix}"
                : $"共 {t:N0} {unit} · 第 {_offset + 1}-{Math.Min(_offset + r.Rows.Count, int.MaxValue)} {unit}{suffix}")
            : $"{r.Rows.Count} {unit}";
        if (hits is int h && h > r.Rows.Count) _pageInfo.Text += $" · 筛选命中 {h:N0}";
        _prevBtn.IsEnabled = _offset > 0;
        _nextBtn.IsEnabled = _offset + _pageSize < (r.TotalRows ?? long.MaxValue);
    }

    // D⑦：浏览筛选——空串还原整页；否则对当前浏览结果做关键字过滤（列名或单元格命中）
    private void ApplyBrowseFilter()
    {
        if (_browseResult is null) return;
        var q = _browseFilterBox.Text?.Trim() ?? "";
        if (q.Length == 0) { ShowBrowsePage(_browseResult); return; }
        var filtered = FilterResult(_browseResult, q);
        ShowBrowsePage(filtered, hits: _browseResult.Rows.Count);
    }

    private async Task RunOrRefresh(string? sqlOverride = null)
    {
        CloseCompletePopup();   // 云460修红：执行前收补全浮层，防浮层压住结果区
        if (_busy) return;
        _busy = true;
        int prevOffset = _offset;   // 发现51：浏览翻页失败时回滚 offset，避免页码漂移
        _runBtn.IsEnabled = false;
        _runCts = new CancellationTokenSource();
        _cancelable = false;   // 发现69：默认不可中止，流式懒加载通道置真
        _stopBtn.IsEnabled = true;
        AppLog.Write($"[点停账] run start: mode={_mode} engine={_provider.EngineName} streamingSwitch={StreamingSwitch.Enabled}");   // 点停插桩批
        try
        {
            QueryResult r;
            if (_mode == WorkMode.TableData)
            {
                if (!_provider.SupportsBrowse)
                {
                    _messageBox.Text = "该引擎不支持表/集合网格浏览。";
                    return;
                }
                r = await _provider.Browse(_db, _child, _offset, _pageSize);
                if (!TabAttached) return;   // 审查黄3：页签已销册，不再回写
                _browseResult = r;
                if (_provider is RedisProvider)
                {
                    bool isKeyDetail = _child.Length > 0;
                    ShowBrowsePage(r, onRowTap: isKeyDetail ? null : idx => OpenKeyDetail(idx), unit: "个键", suffix: isKeyDetail ? "" : " · 双击键查看详情");
                }
                else if (_isRelational)
                {
                    try { _cols = await _provider.GetColumns(_db, _child); } catch (Exception ex) { AppLog.Debug($"[浏览] 取列失败清空：{ex.Message}"); _cols.Clear(); }   // 审查黄10：静默补痕
                    ShowBrowsePage(r, editable: true, unit: "行", suffix: " · 单击行可编辑");
                }
                else
                {
                    ShowBrowsePage(r, unit: "条");
                }
            }
            else
            {
                var sql = sqlOverride ?? EditorText;
                if (string.IsNullOrWhiteSpace(sql)) { _messageBox.Text = "请输入要执行的语句。"; return; }
                // 手册承诺兑现（2026-11-28）：查询执行前过高危检查——danger 级弹拦截窗，确认后继续，与问库同口径
                // （云测 run 46157414421 修红：对非可空 readonly 字段 _owner 做 is not null 判空，
                //   会把其流状态污染为 maybe-null，导致方法后段 L893 _owner.SetStatus 报 CS8602；
                //   字段在构造函数必赋值，判空属冗余防御，删除以恢复可空流分析）
                {
                    var gate = await RiskySqlInterceptDialog.GateAsync(_owner, _provider, _db, sql);
                    if (!gate.Proceed) { _messageBox.Text = "已取消：语句被高危检查拦截。"; _owner.SetStatus("执行被高危检查拦截"); return; }
                    sql = gate.SqlToRun;
                }
                // 批次F：关系库走流式底座列懒加载通道（宽表首屏只物化可见列，横向滚动增量拉取）；流式关闭或非关系引擎回旧整包
                List<QueryResult> list;
                if (StreamingSwitch.Enabled && _provider is RelationalProvider lazyProv)
                {
                    _cancelable = true;   // 发现69：令牌贯穿的流式通道才可中止
                    AppLog.Write("[点停账] channel=streaming cancelable=1");   // 点停插桩批
                    list = await QueryRouter.ExecuteLazyAsync(lazyProv, _db, sql, 64, _runCts.Token);
                }
                else
                {
                    AppLog.Write("[点停账] channel=whole-package cancelable=0");   // 点停插桩批
                    list = await _provider.Execute(_db, sql);
                    // 评分打回311补落：整包回退模式下结果超过流式触发阈值——落提示引导开流式，不擅自改通道
                    long totalRows = list.Sum(seg => (long)seg.Rows.Count);
                    if (totalRows > StreamingPrefs.TriggerRows)
                    {
                        StreamingPrefs.NoteLargeResult(totalRows, list[0].Title);
                        foreach (var res in list.Where(x => x.Rows.Count > 0))
                            res.Message = string.IsNullOrEmpty(res.Message)
                                ? $"结果 {totalRows:N0} 行超过流式触发阈值 {StreamingPrefs.TriggerRows:N0}，建议开启流式通道（删除环境变量 DBM_STREAMING=off 后重启）。"
                                : res.Message;
                    }
                }
                if (!TabAttached) return;   // 审查黄3：页签已销册，不再回写
                QueryHistory.Add(_provider.EngineName, _db, sql);
                ShowResults(list);
                // 执行账（2026-11-19）：执行值直接落应用日志，供云端走查零 UIA 对账（run 94-96 实锤 UIA 读结果轮询带走云机器）
                try
                {
                    var ledger = new System.Text.StringBuilder("[执行账] sql=");
                    ledger.Append(sql.Replace('\r', ' ').Replace('\n', ' '));
                    foreach (var rowItem in list)
                    {
                        ledger.Append(" | title=").Append(rowItem.Title)
                              .Append(" rows=").Append(rowItem.Rows.Count)
                              .Append(" cols=").Append(string.Join("/", rowItem.Columns));
                        // S21 断言修红（2026-11-28）：账本原只记前 3 行，prod-0007 在第 7 行永远对不上（run 46026058698 实锤）——扩到 8 行
                        for (int i = 0; i < rowItem.Rows.Count && i < 8; i++)
                        {
                            var cells = new string[rowItem.Rows[i].Length];
                            for (int c = 0; c < rowItem.Rows[i].Length; c++) cells[c] = Convert.ToString(rowItem.Rows[i][c]) ?? "";
                            ledger.Append(" row").Append(i).Append('=').Append(string.Join(",", cells));
                        }
                    }
                    AppLog.Write(ledger.ToString());
                }
                catch { /* 账本写失败静默：诊断绝不干扰业务 */ }
            }
            _owner.SetStatus($"{_provider.EngineName} · {_db}{(string.IsNullOrEmpty(_child) ? "" : " · " + _child)} 执行完成");
        }
        catch (OperationCanceledException)
        {
            if (!TabAttached) return;   // 审查黄3：页签已销册，不再回写
            if (_mode == WorkMode.TableData) { _offset = prevOffset; UpdateButtons(); }   // 发现51：翻页被停止也回滚
            _messageBox.Text = "已取消：执行被手动停止。";
            _owner.SetStatus("执行已停止");
            AppLog.Write("[执行账] cancelled=1");
        }
        catch (Exception ex)
        {
            if (!TabAttached) return;   // 审查黄3：页签已销册，不再回写
            if (_mode == WorkMode.TableData) { _offset = prevOffset; UpdateButtons(); }   // 发现51：翻页失败回滚 offset
            // 发现79：连接/登录类异常走 catch 直接 ShowError(HumanError.Say)，横幅成「执行没成功：…」缺「执行失败」前缀，
            // 与流式路径（RenderResults→「执行失败：没成功：…」）口径不一，S63c/S63d 断言落空——异常路径补齐同前缀
            var human = HumanError.Say(ex, "执行失败");
            ShowError(HumanError.Bannerize(human));   // 批8：前缀判断收敛 HumanError 单点
            _owner.SetStatus("执行出错");
            AppLog.Write("[执行账] error=" + ex.Message.Replace('\r', ' ').Replace('\n', ' '));
        }
        finally
        {
            _busy = false;
            _runBtn.IsEnabled = true;
            _stopBtn.IsEnabled = false;
            _runCts?.Dispose();
            _runCts = null;
        }
    }

    /// <summary>审查黄3：停止链路收敛一处——可中止的取消令牌，SQLite 与整包通道给明示；关页签复用同链路。</summary>
    public void RequestStop()
    {
        AppLog.Write($"[点停账] RequestStop enter: busy={_busy} cancelable={_cancelable}");   // 点停插桩批
        if (!_busy) { AppLog.Write("[点停账] stop ignored: not busy"); return; }   // 点停插桩批：早退也落账
        if (_cancelable)
        {
            // 发现175拍板方案2（2026-11-28 老板令，177 修正）：SQLite 驱动不支持中断运行中的命令——
            // 点停只给明示＋落账，不取消令牌，查询自然完成、结果正常出显；其余引擎照旧令牌中止
            if (_provider is SqliteProvider)
            {
                _owner.SetStatus("SQLite 暂不支持中断运行中的查询，本查询完成后即停止");
                _messageBox.Text = "已请求停止：SQLite 驱动不支持中断运行中的查询，本查询完成后即停止。";
                AppLog.Write("[执行账] stop-sqlite-noninterruptible=1");
                return;
            }
            _runCts?.Cancel();
            AppLog.Write("[点停账] cancel issued: reader step observes token next");   // 点停插桩批
            return;
        }
        _owner.SetStatus("当前执行不支持中途停止，请等待完成");   // 发现69：整包 Execute/Browse 翻页点了给明示，不再无效果无提示
        AppLog.Write("[执行账] stop-unsupported=1");
    }

    /// <summary>格9：列宽记忆键——查询模式用 SQL 文本，表数据浏览用 browse:库.表（EditorText 为空）。</summary>
    private string WidthKey() => EditorText.Length > 0 ? EditorText : $"browse:{_db}.{_child}";

    private void ShowResults(List<QueryResult> list)
    {
        _last = list;
        _lastFull = list;   // B⑦：全量留存供查找过滤
        RenderResults(list);
    }

    /// <summary>B⑦：按查找关键字过滤当前结果集（空关键字恢复全量）。</summary>
    private void ApplyFindFilter()
    {
        var q = _findBox.Text;
        if (q.Length == 0)
        {
            _findHint.Text = "";
            RenderResults(_lastFull);
            return;
        }
        var filtered = _lastFull.Select(r => FilterResult(r, q)).ToList();
        _findHint.Text = $"共 {_lastFull.Sum(x => x.Rows.Count)} 行 · 命中 {filtered.Sum(x => x.Rows.Count)} 行";
        RenderResults(filtered);
    }

    private static QueryResult FilterResult(QueryResult r, string q)
    {
        var fr = new QueryResult { Title = r.Title, Message = r.Message, Elapsed = r.Elapsed, Affected = r.Affected, TotalRows = r.TotalRows };
        fr.Columns.AddRange(r.Columns);
        foreach (var row in r.Rows)
            if (row.Any(c => (Convert.ToString(c) ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)))
                fr.Rows.Add(row);
        return fr;
    }

    private void RenderResults(List<QueryResult> list)
    {
        var panel = new StackPanel { Spacing = 12 };
        var msgs = new System.Text.StringBuilder();
        QueryResult? errResult = null;
        foreach (var r in list)
        {
            panel.Children.Add(GridBuilder.Build(r, null, EditorText, _provider.EngineName, _colWidths, WidthKey(), _owner, AssistInfo()));   // 批次E：右键分析/钉住；格9 用户列宽；三-10 设计助手入口
            if (r.Message.Length > 0) msgs.AppendLine($"[{r.Title}] {r.Message}");
            // P1-01：流式/分页通道不抛异常，SQL 错误以「错误：」前缀落在结果消息里——识别后转错误横幅，与异常路径同口径
            // ㊴ 统一错误文案层后 Provider 侧消息为「执行没成功：…」人话格式，两种口径都识别
            if (errResult is null && r.Failed()) errResult = r;   // 审查黄9：失败判定收敛 Failed()
        }
        _resultsHost.Content = panel;
        if (errResult is not null)
        {
            // 发现73：㊴统一文案层消息是「执行没成功：…」整句，旧码按「错误：」前缀硬剥 3 字符把「执行没」剥掉，横幅成了「执行失败：成功：…」；两种前缀都识别、只剥不改字
            var detail = errResult.Message.StartsWith("错误：", StringComparison.Ordinal)
                ? errResult.Message["错误：".Length..]
                : errResult.Message.StartsWith("执行没成功：", StringComparison.Ordinal)
                    ? errResult.Message["执行".Length..]
                    : errResult.Message;
            ShowError("执行失败：" + detail);
            return;
        }
        ClearError();
        SwitchLowerTab(0);   // 原型202：执行成功自动落回结果页签
        _messageBox.Text = msgs.Length > 0 ? msgs.ToString() : $"{list.Count} 条结果 · 总耗时 {list.Sum(x => x.Elapsed.TotalMilliseconds):N0} ms";
        // ㊲验证坐实：结果条计数在流式/分页结果上只报已物化页行数，改用 TotalRows 优先（无则回落物化行数）
        _resultBar.Text = $"{list.Sum(x => x.TotalRows ?? x.Rows.Count):N0} 行 · {list.Sum(x => x.Elapsed.TotalMilliseconds):N0} ms · {DateTime.Now:MM-dd HH:mm:ss}";   // B② 结果条
        // 原型204：统计徽标随结果刷新——总行数/列数（真实口径，不造渲染内存数）
        _statRows.Text = $"{list.Sum(x => x.TotalRows ?? x.Rows.Count):N0} 行";
        _statCols.Text = $"{(list.Count > 0 ? list[0].Columns.Count : 0)} 列";
    }

    /// <summary>整改三批三-10：结果网格右键设计助手入口的连接上下文（与 _assistBtn 同构）。</summary>
    private NodeInfo AssistInfo() => new() { Kind = NodeKind.Database, Profile = _provider.Profile, Provider = _provider, Db = _db, Name = _db };

    private void ShowResult(QueryResult r, bool editable = false, Action<int>? onRowTap = null)
    {
        _last = new List<QueryResult> { r };
        _lastFull = _last;   // B⑦：全量留存供查找过滤
        FrameworkElement el;
        if (onRowTap is not null) el = GridBuilder.Build(r, onRowTap, EditorText, _provider.EngineName, _colWidths, WidthKey(), _owner, AssistInfo());
        else if (editable && _isRelational)
        {
            // P0 网格就地编辑（2026-11-25 老板令「用产品思维优化」）：双击单元格原地改、回车落库，不弹窗（竞品全如此）；
            // 单击不再弹编辑窗，弹窗全口径（含二进制列回退）收进右键菜单。
            el = GridBuilder.Build(r, null, EditorText, _provider.EngineName, _colWidths, WidthKey(), _owner, AssistInfo(),
                onCellEdit: (ri, ci, cell) => _ = InPlaceEdit(ri, ci, cell),
                onEditRow: ri => _ = EditRow(ri),
                onDeleteRow: ri => _ = DeleteRow(ri),
                onSetCellNull: (ri, ci) => _ = SetCellNullAsync(ri, ci));
        }
        else el = GridBuilder.Build(r, null, EditorText, _provider.EngineName, _colWidths, WidthKey(), _owner, AssistInfo());
        _resultsHost.Content = el;
        SwitchLowerTab(0);   // 原型202：结果刷新自动落回结果页签
        _messageBox.Text = r.Message.Length > 0 ? r.Message
            : (onRowTap is not null
                ? $"{r.Rows.Count} 行 · {r.Elapsed.TotalMilliseconds:N0} ms · 单击行进入详情"
                : $"{r.Rows.Count} 行 · {r.Elapsed.TotalMilliseconds:N0} ms" + (editable && _isRelational ? " · 双击单元格就地编辑 · 右键编辑/删除该行" : ""));
        _resultBar.Text = $"{(r.TotalRows ?? r.Rows.Count):N0} 行 · {r.Elapsed.TotalMilliseconds:N0} ms · {DateTime.Now:MM-dd HH:mm:ss}";   // B② 结果条（㊲：总行数优先）
        // 原型204：统计徽标随结果刷新
        _statRows.Text = $"{(r.TotalRows ?? r.Rows.Count):N0} 行";
        _statCols.Text = $"{r.Columns.Count} 列";
    }

    /// <summary>Redis 键列表：单击某键 → 打开该键详情页。</summary>
    private void OpenKeyDetail(int idx)
    {
        if (_browseResult is null || idx >= _browseResult.Rows.Count) return;
        var key = Convert.ToString(_browseResult.Rows[idx][0]) ?? "";
        if (key.Length == 0) return;
        var info = new NodeInfo { Kind = NodeKind.Table, Profile = _provider.Profile, Provider = _provider, Name = key, Db = _db };
        _owner.OpenTableTab(info);
    }

    /// <summary>Redis 键详情页：删除当前键并刷新列表来源。</summary>
    private async Task DeleteKeyAsync()
    {
        if (_provider is not RedisProvider rp) return;
        bool ok = await _owner.ConfirmAsync($"确定删除键“{_child}”吗？删除后数据不可自动恢复，请确认不再需要这个键。", "删除");
        if (!ok) return;
        try
        {
            bool n = await rp.ExecuteDelKey(_db, _child);
            _messageBox.Text = n ? $"键 {_child} 已删除。" : "键不存在（可能已过期或已被删除）。";
            _owner.SetStatus(n ? $"Redis 键 {_child} 已删除" : "键不存在");
        }
        catch (Exception ex)
        {
            ShowError(HumanError.Say(ex, "错误"));
        }
    }

    /// <summary>批次四格1/2：导出格式（CSV / INSERT / Excel xlsx / XML / HTML / JSON）。</summary>
    internal enum ExportKind { Csv, InsertSql, Excel, Xml, Html, Json }

    private static (string Title, string Filter, string FileName) DialogOf(ExportKind k) => k switch
    {
        ExportKind.Csv => ("导出 CSV", "CSV 文件 (*.csv)|*.csv", "taodbm_export.csv"),
        ExportKind.InsertSql => ("导出 SQL", "SQL 文件 (*.sql)|*.sql", "taodbm_insert.sql"),
        ExportKind.Excel => ("导出 Excel", "Excel 工作簿 (*.xlsx)|*.xlsx", "taodbm_export.xlsx"),
        ExportKind.Xml => ("导出 XML", "XML 文件 (*.xml)|*.xml", "taodbm_export.xml"),
        ExportKind.Json => ("导出 JSON", "JSON 文件 (*.json)|*.json", "taodbm_export.json"),
        _ => ("导出 HTML", "HTML 文件 (*.html)|*.html", "taodbm_export.html"),
    };

    /// <summary>页签化对账批：导出菜单按当前结果态重建——多结果集/浏览范围轻选择内联子菜单直选，不再弹窗打断。</summary>
    private void RebuildExportMenu(MenuFlyout exportMenu)
    {
        exportMenu.Items.Clear();
        var defFmt = ExportProfiles.DefaultFormat();
        // 浏览模式范围选择（发现110）：当前页 / 筛选结果（差异时）/ 全表
        bool browse = _mode == WorkMode.TableData && _provider.SupportsBrowse;
        var scopeChoices = new List<(string Label, int Scope)>();
        if (browse && _browseResult is not null)
        {
            var cur = _browseResult;
            var q = _browseFilterBox.Text?.Trim() ?? "";
            bool filtered = q.Length > 0;
            var filteredView = filtered ? FilterResult(cur, q) : null;
            int filterHits = filteredView?.Rows.Count ?? 0;
            bool filterDiffers = filtered && filterHits != cur.Rows.Count;
            scopeChoices.Add((filtered ? $"当前页（{cur.Rows.Count} 行，含筛选前全部行）" : $"当前页（{cur.Rows.Count} 行）", 0));
            if (filterDiffers) scopeChoices.Add(($"当前页筛选结果（{filterHits} 行）", 1));
            scopeChoices.Add((cur.TotalRows is long t ? $"全表（共 {t:N0} 行，逐页取数后导出，大表较慢）" : "全表（逐页取数后导出，大表较慢）", 2));
            // 发现151：范围默认值——导出配置里设了默认范围就在菜单项上标「（默认）」（filtered 仅在筛选生效时可选）
            var defScope = ExportProfiles.BrowseScopeDefault();
            if (defScope == "filtered" && filterDiffers)
                scopeChoices[1] = (scopeChoices[1].Label + "（默认）", 1);
            else if (defScope == "all")
                scopeChoices[^1] = (scopeChoices[^1].Label + "（默认）", scopeChoices[^1].Scope);
            else
                scopeChoices[0] = (scopeChoices[0].Label + "（默认）", 0);
        }
        bool multi = _last.Count > 1;
        void AddFormat(string text, string id, ExportKind kind)
        {
            // 发现151：配置里设了默认格式，菜单项文本加「（默认）」标注
            var label = defFmt.Equals(FmtOf(kind), StringComparison.OrdinalIgnoreCase) ? text + "（默认）" : text;
            if (browse && scopeChoices.Count > 0)
            {
                var scopeSub = new MenuFlyoutSubItem { Text = label };
                ButtonIcons.Apply(scopeSub);   // 全站图标批：按文案挂左置图标
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(scopeSub, id);
                foreach (var (sl, sc) in scopeChoices)
                {
                    var sit = new MenuFlyoutItem { Text = sl };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(sit, $"{id}_scope{sc}");
                    sit.Click += (_, _) => _ = ExportAsync(kind, browseScope: sc);
                    scopeSub.Items.Add(sit);
                }
                exportMenu.Items.Add(scopeSub);
            }
            else if (multi)
            {
                var setSub = new MenuFlyoutSubItem { Text = label };
                ButtonIcons.Apply(setSub);   // 全站图标批：按文案挂左置图标
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(setSub, id);
                for (int i = 0; i < _last.Count; i++)
                {
                    var sit = new MenuFlyoutItem { Text = $"结果集 {i + 1}（{_last[i].Rows.Count} 行）" };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(sit, $"{id}_set{i}");
                    var cap = i;
                    sit.Click += (_, _) => _ = ExportAsync(kind, resultSet: cap);
                    setSub.Items.Add(sit);
                }
                var allIt = new MenuFlyoutItem { Text = "全部（各存一个文件）" };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(allIt, $"{id}_setall");
                allIt.Click += (_, _) => _ = ExportAsync(kind, resultSet: -1);
                setSub.Items.Add(allIt);
                exportMenu.Items.Add(setSub);
            }
            else
            {
                var it = new MenuFlyoutItem { Text = label };
                ButtonIcons.Apply(it);   // 全站图标批：按文案挂左置图标
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(it, id);
                it.Click += (_, _) => _ = ExportAsync(kind);
                exportMenu.Items.Add(it);
            }
        }
        AddFormat("导出 CSV（.csv）", "ExportCsv", ExportKind.Csv);
        AddFormat("导出 INSERT SQL（.sql）", "ExportInsert", ExportKind.InsertSql);
        AddFormat("导出 Excel（xlsx）", "ExportExcel", ExportKind.Excel);
        AddFormat("导出 XML", "ExportXml", ExportKind.Xml);
        AddFormat("导出 HTML", "ExportHtml", ExportKind.Html);
        AddFormat("导出 JSON（.json）", "ExportJson", ExportKind.Json);   // 发现154：接线补齐，菜单可达
        // 发现151：导出配置管理入口——增删配置/设默认格式/自动记忆开关
        var exportCfgItem = new MenuFlyoutItem { Text = "导出配置…" };
        ButtonIcons.Apply(exportCfgItem);   // 全站图标批：按文案挂左置图标
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(exportCfgItem, "ExportProfiles");
        exportCfgItem.Click += (_, _) => _ = ShowExportProfilesDialogAsync();
        exportMenu.Items.Add(new MenuFlyoutSeparator());
        exportMenu.Items.Add(exportCfgItem);
    }

    private async Task ExportAsync(ExportKind kind, int? resultSet = null, int? browseScope = null)
    {
        if (_last.Count == 0) { _messageBox.Text = "没有可导出的结果，请先执行。"; return; }
        try
        {
            // 发现110：浏览模式导出先明示取数范围（当前页/筛选结果/全表），不再静默只导当前页
            // 页签化对账批：范围改导出菜单内联子菜单直选，菜单必带范围，无选择不导出
            List<QueryResult> sources;
            if (_mode == WorkMode.TableData && _provider.SupportsBrowse)
            {
                if (browseScope is null) return;
                var scoped = await ApplyBrowseScopeAsync(browseScope.Value);
                if (scoped is null) return;
                sources = new List<QueryResult> { scoped };
            }
            else sources = _last;

            // #216: WinUI FileSavePicker natively crashes on Windows Server sessions (walk 4/4 app-death);
            // use WinForms save dialog (classic #32770, same on Server/client), failures go to managed catch
            var d = DialogOf(kind);
            // 发现151：文件对话框先落到该格式最近导出过的目录（目录已消失则回落系统默认）
            var lastDir = ExportProfiles.LastDirOf(FmtOf(kind));
            using var dlg = new System.Windows.Forms.SaveFileDialog
            {
                Title = d.Title,
                Filter = d.Filter,
                FileName = d.FileName,
                InitialDirectory = lastDir.Length > 0 ? lastDir : "",
            };
            // 云445/460修红（S66 链同因）：导出文件框同挂主窗属主保前台模态，并补齐打开/关闭/异常账（此前导出零账）
            if (ShowFileDialogWithLog(dlg, "导出") != System.Windows.Forms.DialogResult.OK) return;
            var savePath = dlg.FileName;
            // 格6：多结果集先选导出对象（单个 / 全部各存一个文件，文件名 _r2/_r3 序号）
            // 页签化对账批：选择改导出菜单内联子菜单直选，菜单必带结果集，无选择不导出
            List<int> picks;
            if (sources.Count > 1)
            {
                if (resultSet is null) return;
                picks = resultSet.Value < 0 ? Enumerable.Range(0, sources.Count).ToList() : new List<int> { resultSet.Value };
                if (picks.Count > 1) AppLog.Write($"[导出] 集={picks.Count}");
            }
            else picks = new List<int> { 0 };

            for (int pi = 0; pi < picks.Count; pi++)
            {
                int idx = picks[pi];
                string path = savePath;
                if (picks.Count > 1)
                {
                    var dir = System.IO.Path.GetDirectoryName(savePath) ?? ".";
                    var name = System.IO.Path.GetFileNameWithoutExtension(savePath);
                    var ext = System.IO.Path.GetExtension(savePath);
                    path = System.IO.Path.Combine(dir, $"{name}{(idx == 0 ? "" : $"_r{idx + 1}")}{ext}");
                }
                await ExportOneAsync(kind, sources[idx], path);
            }
            // 发现151：自动记忆开——导出成功后按格式记住目录（开关在「导出配置…」里）
            if (UiPrefs.Get("export-automemory") != "off")
                ExportProfiles.RememberLastDir(FmtOf(kind), savePath);
        }
        catch (Exception ex)
        {
            ShowError(HumanError.Say(ex, "导出失败"));
        }
    }

    /// <summary>发现151：导出配置管理——增删配置/设默认格式/自动记忆开关，内联小对话框。</summary>
    private async Task ShowExportProfilesDialogAsync()
    {
        var panel = new StackPanel { Spacing = 10, MinWidth = 480 };
        // 新增行：配置名 + 格式 + 范围默认值
        var nameBox = new TextBox { PlaceholderText = "配置名", MinWidth = 110 };
        var fmtBox = new ComboBox { MinWidth = 100, ItemsSource = new List<string> { "csv", "insert", "excel", "xml", "html", "json" }, SelectedIndex = 0 };
        var scopeBox = new ComboBox { MinWidth = 170, ItemsSource = new List<string> { "范围默认：不指定", "范围默认：当前页", "范围默认：筛选结果", "范围默认：全表" }, SelectedIndex = 0 };
        var addBtn = new Button { Content = "新增配置", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        var addRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        addRow.Children.Add(nameBox); addRow.Children.Add(fmtBox); addRow.Children.Add(scopeBox); addRow.Children.Add(addBtn);
        panel.Children.Add(addRow);
        var listPanel = new StackPanel { Spacing = 6 };
        panel.Children.Add(listPanel);
        // 自动记忆开关（UiPrefs 键 export-automemory，on/off）
        var autoMem = new CheckBox { Content = "导出成功后自动记住该格式的目录", IsChecked = UiPrefs.Get("export-automemory") != "off" };
        autoMem.Checked += (_, _) => UiPrefs.Set("export-automemory", "on");
        autoMem.Unchecked += (_, _) => UiPrefs.Set("export-automemory", "off");
        panel.Children.Add(autoMem);

        void Reload()
        {
            listPanel.Children.Clear();
            var all = ExportProfiles.LoadAll();
            if (all.Count == 0)
            {
                listPanel.Children.Add(new TextBlock { Text = "还没有导出配置。", Foreground = Ant.TextSub, FontSize = AntTokens.FontMinor });
                return;
            }
            foreach (var p in all)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                row.Children.Add(new TextBlock
                {
                    Text = $"{p.Name}（{p.Format}{(p.IsDefault ? "，默认" : "")}{(p.BrowseScopeDefault.Length > 0 ? $"，{p.BrowseScopeDefault}" : "")}）",
                    VerticalAlignment = VerticalAlignment.Center, FontSize = AntTokens.FontMinor,
                });
                if (!p.IsDefault)
                {
                    var defBtn = new Button { Content = "设默认", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusBadge) };
                    defBtn.Click += (_, _) => { ExportProfiles.Save(p with { IsDefault = true }); Reload(); };
                    row.Children.Add(defBtn);
                }
                var delBtn = new Button { Content = "删除", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusBadge) };
                delBtn.Click += (_, _) => { ExportProfiles.Delete(p.Name); Reload(); };
                row.Children.Add(delBtn);
                listPanel.Children.Add(row);
            }
        }
        Reload();
        addBtn.Click += (_, _) =>
        {
            var name = (nameBox.Text ?? "").Trim();
            if (name.Length == 0) { AppLog.Write("[导出配置] 新增被拒：配置名为空"); return; }
            var fmt = fmtBox.SelectedItem?.ToString() ?? "csv";
            var scope = scopeBox.SelectedIndex switch { 1 => "page", 2 => "filtered", 3 => "all", _ => "" };
            ExportProfiles.Save(new ExportProfiles.ExportProfile(name, fmt, "", scope, false));
            nameBox.Text = "";
            Reload();
        };
        var dlg = new ContentDialog
        {
            Title = "导出配置",
            Content = new ScrollViewer { Content = panel, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            CloseButtonText = "关闭",
            XamlRoot = _owner.Content.XamlRoot,
        };
        await dlg.ShowThemedAsync();
    }

    /// <summary>发现110：浏览模式导出范围——页签化对账批改导出菜单内联直选后，本方法按所选范围取数：0=当前页 / 1=当前页筛选结果 / 2=全表（逐页取数拼包）。</summary>
    private async Task<QueryResult?> ApplyBrowseScopeAsync(int scope)
    {
        var cur = _browseResult;
        if (cur is null) return null;
        var q = _browseFilterBox.Text?.Trim() ?? "";
        bool filtered = q.Length > 0;
        var filteredView = filtered ? FilterResult(cur, q) : null;
        int filterHits = filteredView?.Rows.Count ?? 0;
        bool filterDiffers = filtered && filterHits != cur.Rows.Count;

        if (scope == 0) return filteredView ?? cur;
        if (scope == 1 && filterDiffers) return filteredView;

        // 全表：逐页取数拼包（每页 1000 行），列名取首页
        var first = await _provider.Browse(_db, _child, 0, 1000);
        var rows = new List<object?[]>(first.Rows);
        long total = first.TotalRows ?? rows.Count;
        int offset = first.Rows.Count;
        while (rows.Count < total)
        {
            var page = await _provider.Browse(_db, _child, offset, 1000);
            if (page.Rows.Count == 0) break;
            rows.AddRange(page.Rows);
            offset += page.Rows.Count;
        }
        AppLog.Write($"[导出] 全表取数 table={_child} rows={rows.Count} total={total}");   // 发现110：范围落账
        return new QueryResult
        {
            Title = cur.Title,
            Columns = first.Columns,
            Rows = rows,
            TotalRows = total,
        };
    }

    /// <summary>发现151：格式名映射（配置键口径）——默认格式标注与目录记忆共用；提为类级方法供导出/流式两链路调用。</summary>
    private static string FmtOf(ExportKind k) => k switch
    {
        ExportKind.Csv => "csv",
        ExportKind.InsertSql => "insert",
        ExportKind.Excel => "excel",
        ExportKind.Xml => "xml",
        ExportKind.Html => "html",
        _ => "json",
    };

    private async Task ExportOneAsync(ExportKind kind, QueryResult src0, string savePath)
    {
        // 格7：懒加载结果走流式导出（分页枚举＋非模态进度＋取消）；其余保持整包口径
        if (src0 is LazyQueryResult lz)
        {
            // 批次F：懒加载结果导出全列——先把所有列拉齐再物化（列按需通道下导出=显式全量动作）
            await lz.Store.EnsureColumnsAsync(Enumerable.Range(0, lz.Store.TotalColumns));
            var progress = new Progress<long>(n => { if (_exportProgressText is not null) _exportProgressText.Text = $"已写 {n} 行…"; });
            await StreamExportAsync(kind, EnumerateStorePages(lz.Store, progress), lz.Store.ColumnNames, savePath);
            return;
        }
        // ㊽ 导出脱敏接线：整包导出前按列名规则打码（与 MaskPreviewDialog 同一套 MaskEngine 规则，默认开）
        var maskedSrc = Exporter.Masked(src0);
        if (!ReferenceEquals(maskedSrc, src0))
            AppLog.Write("[导出] 脱敏规则已应用：敏感列按 MaskEngine 打码");   // ㊽ 验收锚点
        src0 = maskedSrc;
        switch (kind)
        {
            case ExportKind.Csv:
                System.IO.File.WriteAllText(savePath, Exporter.Csv(src0), new System.Text.UTF8Encoding(false));
                break;
            case ExportKind.InsertSql:
                System.IO.File.WriteAllText(savePath, Exporter.InsertSql(src0, _child.Length > 0 ? _child : "table", _provider.Quote), new System.Text.UTF8Encoding(false));
                break;
            case ExportKind.Excel:
            {
                long rows = ExcelWriter.Write(savePath, src0.Columns, src0.Rows.OfType<object?[]>());
                AppLog.Write($"[导出] xlsx rows={rows}");   // 批次四格1 验收锚点
                break;
            }
            case ExportKind.Xml:
            {
                using var w = new System.IO.StreamWriter(savePath, false, new System.Text.UTF8Encoding(false));
                long rows = XmlExporter.WriteStream(new[] { new Core.Streaming.QueryPage { Rows = src0.Rows.Select(r => (object[])r).ToArray(), HasMore = false } }, src0.Columns, w);
                AppLog.Write($"[导出] xml rows={rows}");   // 批次四格2 验收锚点
                break;
            }
            case ExportKind.Json:
            {
                System.IO.File.WriteAllText(savePath, Exporter.Json(src0), new System.Text.UTF8Encoding(false));
                AppLog.Write($"[导出] json rows={src0.Rows.Count}");   // 发现154 接线验收锚点
                break;
            }
            default:   // Html
            {
                using var w = new System.IO.StreamWriter(savePath, false, new System.Text.UTF8Encoding(false));
                long rows = HtmlExporter.WriteStream(new[] { new Core.Streaming.QueryPage { Rows = src0.Rows.Select(r => (object[])r).ToArray(), HasMore = false } }, src0.Columns, src0.Title, w);
                AppLog.Write($"[导出] html rows={rows}");   // 批次四格2 验收锚点
                break;
            }
        }
        _messageBox.Text = $"已导出到 {savePath}";
    }

    /// <summary>格7：把已加载的懒加载存储按行分页枚举成流式页序列（页大小 5000，边枚举边报进度）。</summary>
    private static IEnumerable<Core.Streaming.QueryPage> EnumerateStorePages(Core.Streaming.ColumnLazyStore store, IProgress<long>? progress = null)
    {
        const int pageSize = 5000;
        long written = 0;
        for (int offset = 0; offset < store.RowCount; offset += pageSize)
        {
            int count = Math.Min(pageSize, store.RowCount - offset);
            var rows = new object[count][];
            for (int r = 0; r < count; r++)
            {
                var row = new object[store.TotalColumns];
                for (int c = 0; c < store.TotalColumns; c++) row[c] = store.GetValue(offset + r, c)!;
                rows[r] = row;
            }
            written += count;
            progress?.Report(written);
            yield return new Core.Streaming.QueryPage { Rows = rows, HasMore = offset + count < store.RowCount };
        }
    }

    /// <summary>㊽ 流式导出脱敏：按列名规则逐格打码（与 MaskPreviewDialog 同一套 MaskEngine 规则）。
    /// 无敏感列时原样透传页序列，不复制不缓冲；有敏感列时逐页生成打码副本。</summary>
    private static IEnumerable<Core.Streaming.QueryPage> MaskPages(IEnumerable<Core.Streaming.QueryPage> pages, IReadOnlyList<string> columns)
    {
        var rules = columns.Select(c => MaskEngine.InferRule(c)).ToList();
        bool any = rules.Any(x => x != MaskRule.None);
        foreach (var p in pages)
        {
            if (!any) { yield return p; continue; }
            var rows = new object[p.Rows.Length][];
            for (int r = 0; r < p.Rows.Length; r++)
            {
                var src = p.Rows[r];
                var dst = new object[src.Length];
                for (int c = 0; c < src.Length; c++)
                    dst[c] = c < rules.Count && rules[c] != MaskRule.None
                        ? MaskEngine.MaskCell(columns[c], Exporter.Format(src[c]))
                        : src[c];
                rows[r] = dst;
            }
            yield return new Core.Streaming.QueryPage { Rows = rows, HasMore = p.HasMore };
        }
    }

    /// <summary>格7：流式导出——非模态进度浮层（已写行数）＋取消（删半成品文件）。</summary>
    private async Task StreamExportAsync(ExportKind kind, IEnumerable<Core.Streaming.QueryPage> pages, IReadOnlyList<string> columns, string savePath)
    {
        _exportCts = new CancellationTokenSource();
        _exportProgressText = new TextBlock { Text = "导出中…", FontSize = AntTokens.FontMinor, TextWrapping = TextWrapping.Wrap };
        var cancelBtn = new Button { Content = "取消", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        cancelBtn.Click += (_, _) => _exportCts?.Cancel();
        var box = new StackPanel { Spacing = 8, MinWidth = 300 };
        box.Children.Add(_exportProgressText);
        box.Children.Add(cancelBtn);
        var border = new Border
        {
            Child = box,
            Background = (Brush?)Application.Current.Resources["AntCard"],
            BorderBrush = Ant.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusLg),
            Padding = new Thickness(12),
        };
        var popup = new Popup { Child = border };
        if (_owner.Content?.XamlRoot is { } xrExp) popup.XamlRoot = xrExp;   // 未挂树 Popup 须显式设 XamlRoot
        popup.IsOpen = true;
        // ㊽ 导出脱敏接线：流式导出同样按列名规则打码（与 MaskPreviewDialog 同一套 MaskEngine 规则，默认开）
        pages = MaskPages(pages, columns);
        long rows = 0;
        try
        {
            await Task.Run(() =>
            {
                if (kind == ExportKind.Excel)
                {
                    rows = ExcelWriter.WriteStream(savePath, columns, pages, _exportCts.Token);
                    AppLog.Write($"[导出] xlsx rows={rows}");   // 批次四格1 验收锚点
                    return;
                }
                using var w = new System.IO.StreamWriter(savePath, false, new System.Text.UTF8Encoding(false));
                switch (kind)
                {
                    case ExportKind.Csv:
                        rows = Exporter.CsvStream(pages, columns, w, _exportCts.Token);
                        break;
                    case ExportKind.InsertSql:
                        rows = Exporter.InsertSqlStream(pages, columns, _child.Length > 0 ? _child : "table", w, _exportCts.Token, _provider.Quote);
                        break;
                    case ExportKind.Xml:
                        rows = XmlExporter.WriteStream(pages, columns, w, _exportCts.Token);
                        AppLog.Write($"[导出] xml rows={rows}");   // 批次四格2 验收锚点
                        break;
                    case ExportKind.Json:
                        rows = Exporter.JsonStream(pages, columns, w, _exportCts.Token);
                        AppLog.Write($"[导出] json rows={rows}");   // 发现154 接线验收锚点
                        break;
                    default:
                        rows = HtmlExporter.WriteStream(pages, columns, _child.Length > 0 ? _child : "结果", w, _exportCts.Token);
                        AppLog.Write($"[导出] html rows={rows}");   // 批次四格2 验收锚点
                        break;
                }
            });
            _messageBox.Text = $"已导出到 {savePath}（流式 {rows} 行）";
            AppLog.Write($"[导出] 流式 rows={rows}");
        }
        catch (OperationCanceledException)
        {
            TryDeleteHalfWritten(savePath);
            ShowError("已取消");
            AppLog.Write("[导出] 流式取消");
        }
        catch (Exception ex)
        {
            TryDeleteHalfWritten(savePath);
            ShowError(HumanError.Say(ex, "导出失败"));
        }
        finally
        {
            popup.IsOpen = false;
            _exportProgressText = null;
            _exportCts.Dispose();
            _exportCts = null;
        }
    }

    private static void TryDeleteHalfWritten(string path)
    {
        try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); } catch { /* 删不掉留给用户手动清理 */ }
    }

    // ---------- 表结构 ----------

    private async Task ShowStructure()
    {
        try
        {
            _cols = await _provider.GetColumns(_db, _child);
            var qr = new QueryResult { Title = $"{_child} · 结构", TotalRows = _cols.Count };
            qr.Columns.AddRange(new[] { "列名", "类型", "可空", "主键" });
            foreach (var c in _cols)
                qr.Rows.Add(new object?[] { c.Name, c.DataType, c.Nullable ? "是" : "否", c.IsKey ? "🔑 PRI" : "" });
            if (_cols.Count == 0) qr.Message = "未取到列信息。";
            ShowResult(qr);
            _messageBox.Text = $"表 {_child} 共 {_cols.Count} 列。";
        }
        catch (Exception ex)
        {
            ShowError(HumanError.Say(ex, "读取结构失败"));
        }
    }

    // ---------- 行内编辑（新增 / 修改 / 删除） ----------

    private ColumnSpec? KeyCol => _cols.FirstOrDefault(c => c.IsKey);

    /// <summary>批次二格3：外键候选预取——本表外键列 → 参考表键值 LIMIT 200（超时/不支持回空表）。</summary>
    private async Task<Dictionary<string, List<string>>> FetchFkCandidatesAsync()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!_isRelational) return map;
        var rs = await _provider.Execute(_db, ObjectTreeCatalog.ListForeignKeys(_provider.Profile.Engine, _db));
        var r = rs.FirstOrDefault();
        if (r is null) return map;
        int tCol = r.Columns.FindIndex(c => c.Equals("table_name", StringComparison.OrdinalIgnoreCase));
        int cCol = r.Columns.FindIndex(c => c.Equals("column_name", StringComparison.OrdinalIgnoreCase));
        int rtCol = r.Columns.FindIndex(c => c.Equals("ref_table", StringComparison.OrdinalIgnoreCase));
        int rcCol = r.Columns.FindIndex(c => c.Equals("ref_column", StringComparison.OrdinalIgnoreCase));
        if (tCol < 0 || cCol < 0 || rtCol < 0 || rcCol < 0) return map;
        foreach (var row in r.Rows)
        {
            if (Convert.ToString(row[tCol]) != _child) continue;
            var refTable = Convert.ToString(row[rtCol]) ?? "";
            var refCol = Convert.ToString(row[rcCol]) ?? "";
            if (refTable.Length == 0 || refCol.Length == 0) continue;
            try
            {
                var vals = await _provider.Execute(_db, $"SELECT {refCol} FROM {_provider.Quote(refTable)} LIMIT 200");
                var v0 = vals.FirstOrDefault();
                if (v0 is null) continue;
                map[Convert.ToString(row[cCol]) ?? ""] = v0.Rows
                    .Select(x => Convert.ToString(x[0]) ?? "")
                    .Where(s => s.Length > 0).ToList();
            }
            catch { /* 参考表读不到：该列回退文本框 */ }
        }
        return map;
    }

    // ---------- 批次二格1/格4：表单视图与粘贴数据的公开出口 ----------

    /// <summary>浏览结果行（表单视图行游标用；空表返回 null）。</summary>
    public System.Collections.Generic.IReadOnlyList<object?[]>? BrowseRows => _browseResult?.Rows;
    /// <summary>当前列信息（表单视图字段渲染用）。</summary>
    public System.Collections.Generic.IReadOnlyList<ColumnSpec> Columns => _cols;
    /// <summary>打开指定行的编辑弹层（表单视图「编辑本行」入口，走既有 EditRow 全口径）。</summary>
    public Task EditRowAt(int rowIndex) => EditRow(rowIndex);
    /// <summary>刷新浏览数据（粘贴数据落库后回显）。</summary>
    public Task RefreshAsync() { _offset = 0; return RunOrRefresh(); }

    // ---------- P0 网格就地编辑（2026-11-25 老板令「用产品思维优化」） ----------

    /// <summary>双击单元格原地改、回车落库，不弹窗（竞品全如此）。
    /// 守卫与 EditRow 同口径：无主键拒编（防误改整表）、主键列只读、二进制列回退弹窗（hex 校验口径在弹窗内）；
    /// Esc/失焦还原不落库；UPDATE 单列生成复用 Exporter.Literal 与 NULL 语义（留空＝数字列 NULL、文本列 ''）。</summary>
    private async Task InPlaceEdit(int rowIndex, int colIdx, Border cell)
    {
        if (!_isRelational) { _messageBox.Text = "该引擎不支持行内编辑。"; return; }
        if (_browseResult == null || rowIndex >= _browseResult.Rows.Count) return;
        // 修红（2026-12-04 老板令「不拦用户」）：列信息没加载就自动加载，不再让用户先点结构
        if (_cols.Count == 0 || colIdx >= _cols.Count)
        {
            try { _cols = await _provider.GetColumns(_db, _child); }
            catch (Exception ex) { _messageBox.Text = HumanError.Say(ex, "读取列信息失败"); return; }
            if (colIdx >= _cols.Count) return;
        }
        var col = _cols[colIdx];
        // 修红（2026-12-04 老板令⑥）：主键列放开就地编辑（竞品全可改），保存时查重复值原地提示；
        // 无主键表也放开（整行原值定位），不再整表禁编
        if (Exporter.IsBinaryColumn(col.DataType)) { await EditRow(rowIndex); return; }   // 二进制列回退弹窗

        var original = _browseResult.Rows[rowIndex][colIdx];
        bool origNull = original == null || original is DBNull;
        string origText = origNull ? "" : Exporter.Format(original);
        if (cell.Child is TextBox) return;   // 已在编辑态，防重复进入

        var tb = new TextBox { Text = origText, Margin = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, MinWidth = 60 };
        bool done = false;
        void Restore()
        {
            cell.Child = new TextBlock
            {
                Text = Exporter.DisplayFormat(original),
                Margin = new Thickness(10, 6, 10, 6),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Ant.Text,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        async Task CommitAsync()
        {
            if (done) return;
            string text = tb.Text;
            if (text == origText) { done = true; Restore(); return; }   // 未改动不落库
            // 保存时校验（2026-12-04 老板令「能不拦就不拦」）：入口全放开，撞了原地提示不落库，编辑框保持原样
            string where;
            if (KeyCol is not null && !col.IsKey)
            {
                int keyIdx = _cols.IndexOf(KeyCol);
                if (keyIdx < 0 || keyIdx >= _browseResult.Rows[rowIndex].Length) { done = true; Restore(); return; }
                var keyVal = _browseResult.Rows[rowIndex][keyIdx];
                where = $"{_provider.Quote(KeyCol.Name)} = {Exporter.Literal(KeyCol, Exporter.Format(keyVal))}";
            }
            else if (KeyCol is not null && col.IsKey)
            {
                // 主键列改动：落库前查新值是否已被其他行占用
                int keyIdx = _cols.IndexOf(KeyCol);
                var keyVal = _browseResult.Rows[rowIndex][keyIdx];
                try
                {
                    long dups = await CountRowsAsync($"SELECT COUNT(*) FROM {_provider.Quote(_child)} WHERE {_provider.Quote(col.Name)} = {Exporter.Literal(col, text)} AND {_provider.Quote(KeyCol.Name)} <> {Exporter.Literal(KeyCol, Exporter.Format(keyVal))}");
                    if (dups > 0) { _messageBox.Text = $"保存未执行：{col.Name} = {text} 已被其他行占用，请换个值。"; return; }   // 编辑框保持原样
                }
                catch (Exception ex) { _messageBox.Text = HumanError.Say(ex, "查重失败"); return; }
                where = $"{_provider.Quote(KeyCol.Name)} = {Exporter.Literal(KeyCol, Exporter.Format(keyVal))}";
            }
            else
            {
                // 无主键表：整行原值定位，保存时校验唯一性（防误改同值多行）
                try
                {
                    long hits = await CountRowsAsync($"SELECT COUNT(*) FROM {_provider.Quote(_child)} WHERE {FullRowWhere(_browseResult.Rows[rowIndex])}");
                    if (hits != 1)
                    {
                        _messageBox.Text = hits == 0
                            ? "这一行刚被其他会话改过，请刷新后再编辑。"
                            : $"存在 {hits} 行完全相同，无法定位唯一行；建议定义主键后再编辑。";
                        return;
                    }
                }
                catch (Exception ex) { _messageBox.Text = HumanError.Say(ex, "定位行失败"); return; }
                where = FullRowWhere(_browseResult.Rows[rowIndex]);
            }
            done = true;
            Restore();
            string val = text.Length == 0
                ? (CsvImporter.IsNumeric(col.DataType) ? "NULL" : "''")
                : Exporter.Literal(col, text);
            var sql = $"UPDATE {_provider.Quote(_child)} SET {_provider.Quote(col.Name)} = {val} WHERE {where}";
            // 发现88：就地编辑成功后落留痕账（旧值→新值），审计列表可查差异、可单条回滚
            var audit = ChangeAudit.CaptureRow(_child, KeyCol?.Name ?? "", KeyCol is null ? "" : Exporter.Format(_browseResult.Rows[rowIndex][_cols.IndexOf(KeyCol)]),
                new Dictionary<string, string?> { [col.Name] = origNull ? null : origText },
                new Dictionary<string, string?> { [col.Name] = text.Length == 0 ? (CsvImporter.IsNumeric(col.DataType) ? null : "") : text },
                sql);
            await ExecWrite(sql, "已保存修改", audit);
        }
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; _ = CommitAsync(); }
            else if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; done = true; Restore(); }
        };
        tb.LostFocus += (_, _) => { if (!done) { done = true; Restore(); } };   // 失焦还原：不落库，防误写
        cell.Child = tb;
        tb.Focus(FocusState.Pointer);
        tb.SelectAll();
    }

    /// <summary>原型205 配套（修红 2026-12-01 接通）：右键「∅ 置为 NULL」——直提 UPDATE 单列＝NULL，不弹编辑框；
    /// 守卫与 InPlaceEdit 同口径（无主键拒改、主键列不可改、二进制列拒绝、已是 NULL 不重复落库），留痕账同口径。</summary>
    private async Task SetCellNullAsync(int rowIndex, int colIdx)
    {
        if (!_isRelational) { _messageBox.Text = "该引擎不支持行内编辑。"; return; }
        if (_browseResult == null || rowIndex >= _browseResult.Rows.Count) return;
        // 修红（2026-12-04 老板令「不拦用户」）：列信息没加载就自动加载
        if (_cols.Count == 0 || colIdx >= _cols.Count)
        {
            try { _cols = await _provider.GetColumns(_db, _child); }
            catch (Exception ex) { _messageBox.Text = HumanError.Say(ex, "读取列信息失败"); return; }
            if (colIdx >= _cols.Count) return;
        }
        var col = _cols[colIdx];
        // 修红（2026-12-04 老板令⑥）：主键列放开置 NULL（保存时同口径定位），无主键表整行定位
        if (Exporter.IsBinaryColumn(col.DataType)) { await EditRow(rowIndex); return; }   // 二进制列回退弹窗（hex 校验口径在弹窗内）
        var original = _browseResult.Rows[rowIndex][colIdx];
        if (original == null || original is DBNull) { _messageBox.Text = "该单元格已经是 NULL。"; return; }
        string whereN;
        if (KeyCol is not null)
        {
            int keyIdx = _cols.IndexOf(KeyCol);
            if (keyIdx < 0 || keyIdx >= _browseResult.Rows[rowIndex].Length) return;
            whereN = $"{_provider.Quote(KeyCol.Name)} = {Exporter.Literal(KeyCol, Exporter.Format(_browseResult.Rows[rowIndex][keyIdx]))}";
        }
        else
        {
            try
            {
                long hits = await CountRowsAsync($"SELECT COUNT(*) FROM {_provider.Quote(_child)} WHERE {FullRowWhere(_browseResult.Rows[rowIndex])}");
                if (hits != 1)
                {
                    _messageBox.Text = hits == 0 ? "这一行刚被其他会话改过，请刷新后再操作。" : $"存在 {hits} 行完全相同，无法定位唯一行；建议定义主键后再操作。";
                    return;
                }
            }
            catch (Exception ex) { _messageBox.Text = HumanError.Say(ex, "定位行失败"); return; }
            whereN = FullRowWhere(_browseResult.Rows[rowIndex]);
        }
        var sql = $"UPDATE {_provider.Quote(_child)} SET {_provider.Quote(col.Name)} = NULL WHERE {whereN}";
        var audit = ChangeAudit.CaptureRow(_child, KeyCol?.Name ?? "", KeyCol is null ? "" : Exporter.Format(_browseResult.Rows[rowIndex][_cols.IndexOf(KeyCol)]),
            new Dictionary<string, string?> { [col.Name] = Exporter.Format(original) },
            new Dictionary<string, string?> { [col.Name] = null },
            sql);
        await ExecWrite(sql, $"已将 {col.Name} 置为 NULL", audit);
    }

    /// <summary>P0 配套：右键「删除该行」——单击行不再弹编辑窗后，删除入口收进右键菜单（确认弹层与 EditRow 同口径）。</summary>
    private async Task DeleteRow(int rowIndex)
    {
        if (!_isRelational) return;
        if (_browseResult == null || rowIndex >= _browseResult.Rows.Count) return;
        // 修红（2026-12-04 老板令「不拦用户」）：无主键表也放开删行——整行原值定位，保存时校验唯一性
        string whereD;
        string desc;
        if (KeyCol is not null)
        {
            if (_cols.Count == 0)
            {
                try { _cols = await _provider.GetColumns(_db, _child); }
                catch (Exception ex) { _messageBox.Text = HumanError.Say(ex, "读取列信息失败"); return; }
            }
            int keyIdx = _cols.IndexOf(KeyCol);
            if (keyIdx < 0 || keyIdx >= _browseResult.Rows[rowIndex].Length) return;
            var keyVal = _browseResult.Rows[rowIndex][keyIdx];
            whereD = $"{_provider.Quote(KeyCol.Name)} = {Exporter.Literal(KeyCol, Exporter.Format(keyVal))}";
            desc = $"{KeyCol.Name} = {Exporter.Format(keyVal)}";
        }
        else
        {
            try
            {
                long hits = await CountRowsAsync($"SELECT COUNT(*) FROM {_provider.Quote(_child)} WHERE {FullRowWhere(_browseResult.Rows[rowIndex])}");
                if (hits != 1)
                {
                    _messageBox.Text = hits == 0 ? "这一行刚被其他会话改过，请刷新后再操作。" : $"存在 {hits} 行完全相同，无法定位唯一行；建议定义主键后再操作。";
                    return;
                }
            }
            catch (Exception ex) { _messageBox.Text = HumanError.Say(ex, "定位行失败"); return; }
            whereD = FullRowWhere(_browseResult.Rows[rowIndex]);
            desc = "整行匹配的这一行";
        }
        var confirm = new ContentDialog
        {
            Title = "确认删除这一行",
            Content = new TextBlock
            {
                Text = $"将删除 {_child} 中 {desc}，删除后需自行恢复数据，请确认。",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Ant.Error,
            },
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _owner.Content.XamlRoot,
        };
        if (await confirm.ShowThemedAsync() != ContentDialogResult.Primary) return;
        var del = $"DELETE FROM {_provider.Quote(_child)} WHERE {whereD}";
        await ExecWrite(del, "已删除 1 行");
    }

    private async Task EditRow(int? rowIndex)
    {
        if (!_isRelational) { _messageBox.Text = "该引擎不支持行内编辑。"; return; }
        // 修红（2026-12-04 老板令「不拦用户」）：列信息没加载就自动加载；无主键表放开编辑（整行原值定位）
        if (_cols.Count == 0 && _browseResult != null)
        {
            try { _cols = await _provider.GetColumns(_db, _child); }
            catch (Exception ex) { _messageBox.Text = HumanError.Say(ex, "读取列信息失败"); return; }
        }

        object?[]? existing = rowIndex.HasValue && _browseResult != null && rowIndex.Value < _browseResult.Rows.Count
            ? _browseResult.Rows[rowIndex.Value] : null;

        var fields = new List<RowEditorFactory.Field>();
        var nullChecks = new List<CheckBox>();
        var panel = new StackPanel { Spacing = 10, MinWidth = 380, Margin = new Thickness(0, 0, 12, 0) };
        panel.Children.Add(new TextBlock { Text = "勾选 NULL＝存 NULL；留空＝存空字符串（数字列留空仍按 NULL）。", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap });
        // 原型206：预览SQL——实时反映当前填写状态将生成的语句（只读可复制，不落库；保存口径与下方保存段同源）
        var previewSql = new TextBlock
        {
            FontSize = AntTokens.FontMinor,
            FontFamily = (FontFamily)Application.Current.Resources["AntMono"],
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ant.TextSub,
            IsTextSelectionEnabled = true,
            MaxHeight = 90,
        };
        string BuildPreviewSql()
        {
            var sets = new List<string>();
            var insCols = new List<string>();
            var insVals = new List<string>();
            for (int i = 0; i < _cols.Count; i++)
            {
                bool isNull = nullChecks[i].IsChecked == true;
                bool empty = fields[i].GetText().Length == 0;
                bool isBin = Exporter.IsBinaryColumn(_cols[i].DataType);
                if (isBin && existing != null && !fields[i].Dirty) continue;   // 修红：主键列改动也纳入回写，未改动的二进制列跳过
                string val = isNull ? "NULL"
                    : empty ? (CsvImporter.IsNumeric(_cols[i].DataType) ? "NULL" : "''")
                    : Exporter.Literal(_cols[i], fields[i].GetText());
                if (existing == null)
                {
                    if (isNull || !empty) { insCols.Add(_provider.Quote(_cols[i].Name)); insVals.Add(val); }
                }
                else if (!_cols[i].IsKey)
                {
                    sets.Add($"{_provider.Quote(_cols[i].Name)} = {val}");
                }
            }
            if (existing == null)
                return insCols.Count == 0 ? "" : $"INSERT INTO {_provider.Quote(_child)} ({string.Join(", ", insCols)}) VALUES ({string.Join(", ", insVals)})";
            if (sets.Count == 0) return "";
            // 批8：无主键表走整行定位预览（原 KeyCol! NRE 被上层吞掉，预览恒空）
            if (KeyCol is null) return $"UPDATE {_provider.Quote(_child)} SET {string.Join(", ", sets)} WHERE {FullRowWhere(existing!)}";
            return $"UPDATE {_provider.Quote(_child)} SET {string.Join(", ", sets)} WHERE {_provider.Quote(KeyCol.Name)} = {Exporter.Literal(KeyCol, fields[_cols.IndexOf(KeyCol)].GetText())}";
        }
        void RefreshPreview()
        {
            try { previewSql.Text = BuildPreviewSql(); }
            catch { previewSql.Text = ""; }   // 预览取值失败不打扰编辑，保存时仍走完整校验
        }
        void HookPreviewTree(Microsoft.UI.Xaml.DependencyObject el)
        {
            switch (el)
            {
                case TextBox tb: tb.TextChanged += (_, _) => RefreshPreview(); break;
                case NumberBox nb: nb.ValueChanged += (_, _) => RefreshPreview(); break;
                case ComboBox cb:
                    cb.SelectionChanged += (_, _) => RefreshPreview();
                    cb.TextSubmitted += (_, _) => RefreshPreview();
                    break;
                case CheckBox chk:
                    chk.Checked += (_, _) => RefreshPreview();
                    chk.Unchecked += (_, _) => RefreshPreview();
                    break;
                case DatePicker dp: dp.SelectedDateChanged += (_, _) => RefreshPreview(); break;
                case TimePicker tp: tp.SelectedTimeChanged += (_, _) => RefreshPreview(); break;
            }
            if (el is Panel p)
            {
                foreach (var c in p.Children) HookPreviewTree(c);
            }
        }
        RowEditorFactory.BlobOwner = _owner;   // 批次二格2：大字段弹层宿主
        // 批次二格3：外键候选预取（2 秒超时回退普通文本框，不阻断编辑；异步等待不阻塞 UI 线程）
        var fkMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var fkTask = FetchFkCandidatesAsync();
            if (await Task.WhenAny(fkTask, Task.Delay(TimeSpan.FromSeconds(2))) == fkTask) fkMap = await fkTask;
            else _ = fkTask.ContinueWith(t => AppLog.Write($"[行编辑] 外键候选预取超时后异常 {t.Exception?.GetBaseException().Message}"), TaskContinuationOptions.OnlyOnFaulted);   // 批8：弃任务挂 faulted 落账，异常不再 unobserved
        }
        catch { /* 外键候选取不到：全部回退普通文本框 */ }
        for (int i = 0; i < _cols.Count; i++)
        {
            var nullCheck = new CheckBox { Content = "NULL", HorizontalAlignment = HorizontalAlignment.Right, FontSize = AntTokens.FontMinor };
            string? initialText = null;
            if (existing != null && i < existing.Length)
            {
                var v = existing[i];
                bool isNull = v == null || v is DBNull;
                initialText = isNull ? "" : Exporter.Format(v);
                nullCheck.IsChecked = isNull;
            }
            // 批次二格3：外键列出可编辑下拉（候选来自参考表 LIMIT 200）
            var field = fkMap.TryGetValue(_cols[i].Name, out var cands) && cands.Count > 0 && !_cols[i].IsKey
                ? RowEditorFactory.CreateFk(_cols[i], initialText, cands)
                : RowEditorFactory.Create(_cols[i], initialText, readOnly: _cols[i].IsKey);   // 格4：按列类型出控件
            nullCheck.Checked += (_, _) => { field.SetEnabled(false); RefreshPreview(); };
            nullCheck.Unchecked += (_, _) => { field.SetEnabled(true); RefreshPreview(); };
            if (nullCheck.IsChecked == true) field.SetEnabled(false);
            HookPreviewTree(field.Control);   // 原型206：字段值变化即刷新预览SQL
            fields.Add(field);
            nullChecks.Add(nullCheck);
            var fieldRow = new StackPanel { Spacing = 4 };
            fieldRow.Children.Add(field.Control);
            fieldRow.Children.Add(nullCheck);
            panel.Children.Add(fieldRow);
        }
        // 原型206：预览SQL区块——置于字段区末尾，保存前所见即所得
        panel.Children.Add(new TextBlock { Text = "将执行的 SQL（预览）", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub });
        panel.Children.Add(previewSql);
        RefreshPreview();

        ContentDialog dlg = null!;   // 原型206：「应用并下一条」按钮先于弹层创建，闭包引用须先声明（run404 CS841 同族教训）
        // 原型206：「应用并下一条」——保存当前行后游标移到下一行重新打开编辑弹层（Navicat/DBeaver 行编辑主流做法）；
        // 保存逻辑复用下方 SaveRow 同一口径，保存失败（校验不过/执行报错）留在当前行
        var applyNextBtn = new Button
        {
            Content = "应用并下一条 ▸",
            BorderThickness = new Thickness(1),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
            Padding = new Thickness(10, 4, 10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(applyNextBtn, "work-editrow-apply-next");
        applyNextBtn.Click += async (_, _) =>
        {
            dlg.Hide();   // 关当前弹层（ShowThemedAsync 以 None 收束，外层直接返回，不与新弹层冲突）
            bool ok = await SaveRow();
            if (!ok) return;   // 保存失败：错误横幅已示，留在当前行
            if (rowIndex.HasValue && _browseResult != null && rowIndex.Value + 1 < _browseResult.Rows.Count)
                await EditRow(rowIndex.Value + 1);   // 编辑模式：游标移到下一行
            else if (!rowIndex.HasValue)
                await EditRow(null);   // 新增模式：继续下一行新增
            else
                _messageBox.Text = "已到最后一行。";
        };
        panel.Children.Add(applyNextBtn);

        async Task<bool> SaveRow()
        {
            // 保存：UPDATE 或 INSERT。NULL 勾选语义：勾选＝存 NULL；未勾选＋留空＝数字列存 NULL、文本列存空字符串。
            var sets = new List<string>();
            var insCols = new List<string>();
            var insVals = new List<string>();
            for (int i = 0; i < _cols.Count; i++)
            {
                bool isNull = nullChecks[i].IsChecked == true;
                bool empty = fields[i].GetText().Length == 0;
                // 发现65：二进制列——未改动不回写（防 hex 展示值整列覆盖改坏 BLOB）；改动值须为偶数位十六进制
                bool isBin = Exporter.IsBinaryColumn(_cols[i].DataType);
                if (isBin && existing != null && !fields[i].Dirty) continue;   // 修红：主键列改动也纳入回写，未改动的二进制列跳过
                if (isBin && !isNull && !empty)
                {
                    var hex = fields[i].GetText().Trim();
                    if (hex.Length % 2 != 0 || hex.Any(c => !Uri.IsHexDigit(c)))
                    {
                        _messageBox.Text = $"{_cols[i].Name} 是二进制列：请填偶数位的十六进制（0-9、A-F），或勾选 NULL。";
                        return false;
                    }
                }
                string val;
                if (isNull)
                {
                    val = "NULL";
                }
                else if (empty)
                {
                    val = CsvImporter.IsNumeric(_cols[i].DataType) ? "NULL" : "''";
                }
                else
                {
                    val = Exporter.Literal(_cols[i], fields[i].GetText());
                }

                if (existing == null)
                {
                    // 新增：勾选 NULL 或填了值才纳入列；未勾选且留空省略，保留列默认值语义。
                    if (isNull || !empty) { insCols.Add(_provider.Quote(_cols[i].Name)); insVals.Add(val); }
                }
                else if (!_cols[i].IsKey || fields[i].Dirty)   // 修红（2026-12-04 老板令⑥）：主键列改动也落 SET（竞品全可改）
                {
                    sets.Add($"{_provider.Quote(_cols[i].Name)} = {val}");
                }
            }

            string sql;
            if (existing == null)
            {
                if (insCols.Count == 0) { _messageBox.Text = "没有填写任何值。"; return false; }
                sql = $"INSERT INTO {_provider.Quote(_child)} ({string.Join(", ", insCols)}) VALUES ({string.Join(", ", insVals)})";
            }
            else
            {
                if (sets.Count == 0) { _messageBox.Text = "没有改动，无需保存。"; return false; }
                // 修红：WHERE 用原值定位（旧实现取编辑框现值，主键列一改就定位不到行）；无主键表整行原值定位
                string whereR;
                if (KeyCol is not null)
                {
                    int ki = _cols.IndexOf(KeyCol);
                    // 批8：表结构变更后 existing 可能短于列清单，越界改走整行定位，不再索引越界
                    whereR = ki < existing!.Length
                        ? $"{_provider.Quote(KeyCol.Name)} = {Exporter.Literal(KeyCol, Exporter.Format(existing[ki]))}"
                        : FullRowWhere(existing);
                    // 保存时查重：主键列改动落库前查新值是否已被其他行占用
                    for (int i = 0; i < _cols.Count; i++)
                    {
                        if (!_cols[i].IsKey || !fields[i].Dirty) continue;
                        if (fields[i].GetText() == Exporter.Format(existing[i])) continue;   // 未变不查
                        try
                        {
                            long dups = await CountRowsAsync($"SELECT COUNT(*) FROM {_provider.Quote(_child)} WHERE {_provider.Quote(_cols[i].Name)} = {Exporter.Literal(_cols[i], fields[i].GetText())} AND {_provider.Quote(_cols[i].Name)} <> {Exporter.Literal(_cols[i], Exporter.Format(existing[i]))}");
                            if (dups > 0) { _messageBox.Text = $"保存未执行：{_cols[i].Name} = {fields[i].GetText()} 已被其他行占用，请换个值。"; return false; }
                        }
                        catch (Exception ex) { _messageBox.Text = HumanError.Say(ex, "查重失败"); return false; }
                    }
                }
                else
                {
                    try
                    {
                        long hits = await CountRowsAsync($"SELECT COUNT(*) FROM {_provider.Quote(_child)} WHERE {FullRowWhere(existing!)}");
                        if (hits != 1)
                        {
                            _messageBox.Text = hits == 0 ? "这一行刚被其他会话改过，请刷新后再编辑。" : $"存在 {hits} 行完全相同，无法定位唯一行；建议定义主键后再编辑。";
                            return false;
                        }
                    }
                    catch (Exception ex) { _messageBox.Text = HumanError.Say(ex, "定位行失败"); return false; }
                    whereR = FullRowWhere(existing!);
                }
                sql = $"UPDATE {_provider.Quote(_child)} SET {string.Join(", ", sets)} WHERE {whereR}";
            }
            if (existing == null)
            {
                return await ExecWrite(sql, "已新增 1 行");
            }
            // 发现88：编辑行弹窗保存后落留痕账——before 取原行镜像，after 按保存口径（NULL 勾选/空串语义）重建，CaptureRow 只记有差异的列
            var beforeMap = new Dictionary<string, string?>();
            var afterMap = new Dictionary<string, string?>();
            for (int i = 0; i < _cols.Count; i++)
            {
                if (_cols[i].IsKey) continue;
                bool isNull = nullChecks[i].IsChecked == true;
                bool empty = fields[i].GetText().Length == 0;
                bool isBin = Exporter.IsBinaryColumn(_cols[i].DataType);
                string? beforeV = i < existing.Length && existing[i] is not DBNull ? Exporter.Format(existing[i]) : null;
                beforeMap[_cols[i].Name] = beforeV;
                afterMap[_cols[i].Name] = (isBin && !fields[i].Dirty) ? beforeV
                    : isNull ? null
                    : empty ? (CsvImporter.IsNumeric(_cols[i].DataType) ? null : "")
                    : fields[i].GetText();
            }
            // 修红：无主键表 KeyCol 为空，原 KeyCol!.Name 直接 NRE（修改不落库且无提示）；同 InPlaceEdit 口径判空
            var audit = ChangeAudit.CaptureRow(_child, KeyCol?.Name ?? "", KeyCol is null ? "" : Exporter.Format(existing[_cols.IndexOf(KeyCol)]), beforeMap, afterMap, sql);
            return await ExecWrite(sql, "已保存修改", audit);
        }

        dlg = new ContentDialog
        {
            Title = existing == null ? $"新增行 · {_child}" : $"编辑行 · {_child}",
            Content = new ScrollViewer { Content = panel, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "保存",
            SecondaryButtonText = "删除该行",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = _owner.Content.XamlRoot,
        };

        var result = await dlg.ShowThemedAsync();
        if (result == ContentDialogResult.None) return;

        if (result == ContentDialogResult.Secondary)
        {
            if (existing == null || KeyCol is null) return;
            var confirm = new ContentDialog
            {
                Title = "确认删除这一行",
                Content = new TextBlock
                {
                    Text = $"将删除 {_child} 中 {KeyCol!.Name} = {fields[_cols.IndexOf(KeyCol)].GetText()} 的这一行，删除后需自行恢复数据，请确认。",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Ant.Error,
                },
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = _owner.Content.XamlRoot,
            };
            if (await confirm.ShowThemedAsync() != ContentDialogResult.Primary) return;
            var del = $"DELETE FROM {_provider.Quote(_child)} WHERE {_provider.Quote(KeyCol!.Name)} = {Exporter.Literal(KeyCol, fields[_cols.IndexOf(KeyCol)].GetText())}";
            await ExecWrite(del, "已删除 1 行");
            return;
        }

        // 保存（原型206：与「应用并下一条」共用 SaveRow 同一口径）
        await SaveRow();
    }

    /// <summary>执行写语句（行编辑/删除共用）。返回是否成功——原型206「应用并下一条」凭此决定是否继续下一行。</summary>
    private async Task<bool> ExecWrite(string sql, string okMsg, AuditEntry? audit = null)
    {
        try
        {
            var list = await _provider.Execute(_db, sql);
            QueryHistory.Add(_provider.EngineName, _db, sql);   // 发现63：行编辑写盘也入查询历史，与手敲执行同口径
            if (audit is { HasChanges: true }) AuditTrailDialog.Append(audit);   // 发现88：行编辑成功后落留痕账，兑现手册「改动可查可回滚」承诺
            var qr = list.LastOrDefault();
            _messageBox.Text = qr is { Message.Length: > 0 } ? qr.Message : okMsg;
            _owner.SetStatus(okMsg);
            await RunOrRefresh();
            // 空页守卫：删除后当前页可能变空，回退一页再刷，避免停在空页。
            if (_browseResult is { Rows.Count: 0 } && _offset > 0)
            {
                _offset = Math.Max(0, _offset - _pageSize);
                await RunOrRefresh();
            }
            return true;
        }
        catch (Exception ex)
        {
            // 发现79：行编辑执行错误横幅与查询路径同口径补「执行失败」前缀
            var humanRow = HumanError.Say(ex, "执行失败");
            ShowError(HumanError.Bannerize(humanRow));   // 批8：前缀判断收敛 HumanError 单点
            return false;
        }
    }

    /// <summary>执行 COUNT(*) 取行数（主键查重/整行唯一性校验共用）。结果为空按 0 处理；SQL 错误由调用方统一提示。</summary>
    private async Task<long> CountRowsAsync(string sql)
    {
        var rs = await _provider.Execute(_db, sql);
        var r = rs.FirstOrDefault();
        return r is null || r.Rows.Count == 0 ? 0 : Convert.ToInt64(r.Rows[0][0]);
    }

    /// <summary>无主键表整行定位 WHERE（原值定位）：NULL 列用 IS NULL，其余列用字面量等值；全空返回恒假 1=0 防误伤整表。</summary>
    private string FullRowWhere(object?[] row)
    {
        var parts = new List<string>();
        for (int i = 0; i < _cols.Count && i < row.Length; i++)
        {
            if (row[i] is null || row[i] == DBNull.Value) parts.Add($"{_provider.Quote(_cols[i].Name)} IS NULL");
            else parts.Add($"{_provider.Quote(_cols[i].Name)} = {Exporter.Literal(_cols[i], Exporter.Format(row[i]!))}");
        }
        return parts.Count == 0 ? "1=0" : string.Join(" AND ", parts);
    }

    // ---------- CSV / JSON 导入 ----------

    /// <summary>发现61：错误行中止专用异常——与用户手动取消区分，收尾时报「已导入 N 行后中止」而非「已取消」。</summary>
    private sealed class ImportAbortException : Exception
    {
        public ImportAbortException(string message) : base(message) { }
    }

    private async Task ImportCsv()
    {
        if (!_isRelational) { _messageBox.Text = "该引擎不支持数据导入。"; return; }
        try
        {
            // 格3：FileOpenPicker 换 WinForms OpenFileDialog（#216 同款预防：Server 会话原生崩）
            using var dlg = new System.Windows.Forms.OpenFileDialog
            {
                Title = "选择导入文件",
                Filter = "数据文件 (*.csv;*.json;*.xlsx;*.txt)|*.csv;*.json;*.xlsx;*.txt|所有文件 (*.*)|*.*",
            };
            // 云445/460修红（S66 链同因）：导入文件框同挂主窗属主保前台模态，并补齐打开/关闭/异常账（此前导入零账）
            if (ShowFileDialogWithLog(dlg, "导入", "确认") != System.Windows.Forms.DialogResult.OK) return;
            var path = dlg.FileName;
            var file = new System.IO.FileInfo(path);

            // 发现54/55：CSV/TXT 不再整文件读入内存——按探测编码（BOM/UTF-8/GBK 自适应）开流式读取器；全文进内存仅 JSON 解析需要
            bool isJson = file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            string? text = isJson ? await System.IO.File.ReadAllTextAsync(path) : null;
            // 批次四格1（2026-11-23）：xlsx 导入分流——ExcelReader 读首表（首行表头 + 公式读缓存值），复用 CSV 映射与执行链
            bool isXlsx = file.Name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase);
            // 发现54：编码探测——BOM→UTF-8(BOM)；首段 GBK 严格试解含非 ASCII→GBK；否则 UTF-8（每次调用开新读取器）
            System.IO.TextReader OpenText() => new System.IO.StreamReader(path, Core.SqlFileIo.DetectEncoding(path));
            List<string> headers = new();
            List<string?[]> rows = new();
            ImportPreviewDialog.ImportPlan? plan = null;
            if (isXlsx)
            {
                try { (headers, rows) = ExcelReader.Read(path); }
                catch (Exception ex) { ShowError(HumanError.Say(ex, "xlsx 读取失败")); return; }
                if (headers.Count == 0 || rows.Count == 0) { _messageBox.Text = "xlsx 首个工作表为空或没有表头行。"; return; }
                AppLog.Write($"[导入] xlsx rows={rows.Count}");   // 批次四格1 验收锚点
            }
            else if (isJson)
            {
                (headers, rows) = JsonImporter.Parse(text ?? "");
                if (headers.Count == 0 || rows.Count == 0) { _messageBox.Text = "JSON 内容为空，或不是「对象数组 / 每行一个对象」的格式，未能读出数据。"; return; }
            }
            if (_cols.Count == 0) _cols = await _provider.GetColumns(_db, _child);

            if (isXlsx)
            {
                // 批次四格1：xlsx 先出预览与映射（前 50 行），确认后走 BuildInserts（与 JSON 同执行链）
                plan = await ImportPreviewDialog.ShowInTabAsync(_owner, _cols, headers, rows.Take(50).ToList());
                if (plan is null) return;
            }
            else if (!isJson)
            {
                // 格3：先出预览与映射（前 50 行），确认后才执行导入
                List<string> previewHeaders = new();
                List<string?[]> previewRows = new();
                // 发现55：预览也走流式——单次枚举取前 50 行，不整文件进内存
                using (var previewReader = OpenText())
                {
                    foreach (var b in ImportStreaming.CsvBatches(previewReader, new ImportOptions { BatchSize = 50 }))
                    {
                        if (previewHeaders.Count == 0 && b.Headers is { Count: > 0 }) previewHeaders.AddRange(b.Headers);
                        previewRows.AddRange(b.Rows);
                        if (previewRows.Count >= 50) break;
                    }
                }
                if (previewHeaders.Count == 0 || previewRows.Count == 0) { _messageBox.Text = "CSV 内容为空或格式无法识别。"; return; }
                plan = await ImportPreviewDialog.ShowInTabAsync(_owner, _cols, previewHeaders, previewRows);
                if (plan is null) return;
            }

            // 格3：导入进度（ProgressBar）＋取消（CancellationToken 贯穿 CsvBatches）
            _importCts = new CancellationTokenSource();
            var progressBar = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = true };
            var progressText = new TextBlock { Text = "导入中…", FontSize = AntTokens.FontMinor };
            var cancelBtn = new Button { Content = "取消", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(cancelBtn, "ImportCancel");
            var box = new StackPanel { Spacing = 8, MinWidth = 300 };
            box.Children.Add(progressText);
            box.Children.Add(progressBar);
            box.Children.Add(cancelBtn);
            var border = new Border
            {
                Child = box,
                Background = (Brush?)Application.Current.Resources["AntCard"],
                BorderBrush = Ant.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusLg),
                Padding = new Thickness(12),
            };
            var popup = new Popup { Child = border };
            if (_owner.Content?.XamlRoot is { } xrImp) popup.XamlRoot = xrImp;   // 未挂树 Popup 须显式设 XamlRoot
            cancelBtn.Click += (_, _) => _importCts.Cancel();
            popup.IsOpen = true;
            var ct = _importCts.Token;
            AppLog.Write($"[导入] 开始 file={file.Name} json={isJson} xlsx={isXlsx}");

            long total = 0, ok = 0; bool truncated = false;   // 批8修红：total 保持 long，防大文件行数 int 溢出（CS0266）
            var errs = new System.Text.StringBuilder();
            int errCount = 0;
            // 发现62：错误明细封顶 20 条，超出只报条数，不再无限拼进消息
            void AddErr(string msg)
            {
                errCount++;
                if (errCount <= 20) errs.AppendLine(msg);
            }
            try
            {
                if (isJson || isXlsx)
                {
                    ct.ThrowIfCancellationRequested();
                    // xlsx 列映射按预览计划重排（与 CSV 同口径）
                    List<string> execHeaders = headers;
                    List<string?[]> execRows = rows;
                    if (isXlsx && plan is not null)
                    {
                        execHeaders = plan.MappedHeaders.ToList();
                        execRows = rows.Select(r => plan.MappedCsvIndexes.Select(i => i < r.Length ? r[i] : null).ToArray()).ToList();
                    }
                    var stmts = CsvImporter.BuildInserts(_provider, _db, _child, _cols, execHeaders, execRows);
                    foreach (var s in stmts)
                    {
                        ct.ThrowIfCancellationRequested();
                        var list = await _provider.Execute(_db, s);
                        foreach (var qr in list)
                        {
                            if (qr.Failed())   // 审查红3＋黄9：失败判定收敛 Failed()（IsError 优先，文案子串退兜底）
                            {
                                AddErr(qr.Message);
                                if (plan is not null && !plan.SkipErrors) throw new ImportAbortException("错误行中止");
                            }
                            else ok++;
                        }
                    }
                    total = rows.Count;
                }
                else
                {
                    // CSV 走流式批次：逐批生成并执行 INSERT，内存中仅保留单批；列映射按预览计划重排
                    // 发现55：执行段同样流式——按探测编码开读取器，不再依赖整文件文本
                    using var execReader = OpenText();
                    foreach (var b in ImportStreaming.CsvBatches(execReader, new ImportOptions { BatchSize = 100 }))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (b.Headers == null || b.Rows.Count == 0) continue;
                        List<string> execHeaders;
                        List<string?[]> execRows;
                        if (plan is null) { execHeaders = b.Headers.ToList(); execRows = b.Rows.ToList(); }
                        else
                        {
                            execHeaders = plan.MappedHeaders.ToList();
                            execRows = b.Rows.Select(r => plan.MappedCsvIndexes.Select(i => i < r.Length ? r[i] : null).ToArray()).ToList();
                            if (!plan.FirstRowHeader)
                            {
                                // 首行不是表头：把原首行当数据补回（仅首批）
                                if (total == 0) execRows.Insert(0, b.Headers.Select(h => (string?)h).ToArray());
                            }
                        }
                        var stmts = CsvImporter.BuildInserts(_provider, _db, _child, _cols, execHeaders, execRows);
                        foreach (var s in stmts)
                        {
                            ct.ThrowIfCancellationRequested();
                            var list = await _provider.Execute(_db, s);
                            foreach (var qr in list)
                            {
                                if (qr.Failed())   // 审查红3＋黄9：失败判定收敛 Failed()（IsError 优先，文案子串退兜底）
                                {
                                    AddErr(qr.Message);
                                    if (plan is not null && !plan.SkipErrors) throw new ImportAbortException("错误行中止");
                                }
                                else ok++;
                            }
                        }
                        total = b.CumulativeRows;   // 批8：保持 long，防大文件行数 int 溢出
                        truncated |= b.Truncated;
                        progressText.Text = $"导入中…（累计 {total} 行）";
                    }
                    if (total == 0) { _messageBox.Text = "CSV 内容为空或格式无法识别。"; return; }
                }
                QueryHistory.Add(_provider.EngineName, _db, $"-- {(isXlsx ? "xlsx" : isJson ? "JSON" : "CSV")} 导入 {file.Name}（{total} 行）");
                _messageBox.Text = $"导入完成：共 {total} 行，成功 {ok} 行{(truncated ? "（已达行数上限，超出部分被截断）" : "")}{(errCount > 0 ? $"\n错误 {errCount} 条{(errCount > 20 ? "（仅显示前 20 条）" : "")}：\n" + errs : "")}";
                _owner.SetStatus($"{(isXlsx ? "xlsx" : isJson ? "JSON" : "CSV")} 导入 {file.Name}：{ok}/{total} 行");
                AppLog.Write($"[导入] 完成 file={file.Name} total={total} ok={ok}");
                _offset = 0;
                await RunOrRefresh();
            }
            catch (ImportAbortException)
            {
                // 发现61：错误行中止不再报成「已取消」
                ShowError($"导入中止：出错行未导入，中止前已成功导入 {ok} 行。{(errCount > 0 ? "\n" + errs : "")}");
                AppLog.Write($"[导入] 错误行中止 ok={ok}");
            }
            catch (OperationCanceledException)
            {
                // 发现60：手动取消也报已导入行数
                ShowError($"已取消：取消前已成功导入 {ok} 行。");
                AppLog.Write($"[导入] 取消 ok={ok}");
            }
            finally
            {
                popup.IsOpen = false;
                _importCts.Dispose();
                _importCts = null;
            }
        }
        catch (Exception ex)
        {
            ShowError(HumanError.Say(ex, "导入失败"));
        }
    }

    // ---------- 标签会话快照（重启恢复用） ----------

    public string SessionConnectionId => _provider.Profile.Id;
    public string SessionMode => _mode.ToString();
    public string SessionDb => _db;
    public string SessionChild => _child;
    public string SessionSql => EditorText;
    /// <summary>P1-03：文件归属随会话落盘（重启恢复后 Ctrl+S 直接回写原文件）。</summary>
    public string SessionSourceFile => SourceFile;
    /// <summary>发现135：页签打开时刻（欢迎页「最近打开」相对时间口径）。</summary>
    public DateTime SessionOpened { get; set; } = DateTime.Now;

    // ---------- 查询收藏 ----------

    private async void ShowFavorites()
        => await Safe.RunAsync(async () =>   // 修红：async void 直抛会成停存异常，统一 Safe.RunAsync 兜底
    {
        var lv = new ListView { SelectionMode = ListViewSelectionMode.Single, Height = 260 };
        List<FavoriteItem> favShown = new();   // 批8：与 lv 同步的条目快照，对话框关闭后按 Id 定位
        Action refill = () =>
        {
            lv.Items.Clear();
            favShown = Favorites.Load();
            foreach (var f in favShown)
            {
                string oneLine = f.Sql.Replace("\r", " ").Replace("\n", " ");
                if (oneLine.Length > 70) oneLine = oneLine[..70] + "…";
                lv.Items.Add(new TextBlock
                {
                    Text = $"{f.Name}　[{f.Engine}/{(f.Database.Length > 0 ? f.Database : "(默认)")}]  {oneLine}",
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 480,
                });
            }
        };
        refill();
        if (lv.Items.Count == 0)
        {
            // 页签化对账批：空态纯提示改气泡卡片，就地下拉不再弹窗
            UI.BubbleCard.ShowTip(_favBtn, "还没有收藏。把编辑器里的 SQL 写好后，点「收藏」→「保存当前 SQL」即可。", "bubble-fav-empty");
            return;
        }

        var nameBox = new TextBox { PlaceholderText = "给这段 SQL 起个名字", Text = $"SQL {DateTime.Now:MM-dd HH:mm}" };
        var saveBtn = new Button { Content = "保存当前 SQL", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        var panel = new StackPanel { Spacing = 8 };
        var saveRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        saveRow.Children.Add(nameBox);
        saveRow.Children.Add(saveBtn);
        panel.Children.Add(saveRow);
        panel.Children.Add(lv);
        var dlg = new ContentDialog
        {
            Title = "查询收藏（点选填入编辑器）",
            Content = panel,
            PrimaryButtonText = "填入所选",
            SecondaryButtonText = "删除所选",
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = _owner.Content.XamlRoot,
        };
        saveBtn.Click += (_, _) =>
        {
            var sql = EditorText.Trim();
            var name = nameBox.Text.Trim();
            if (sql.Length == 0 || name.Length == 0) return;
            var items = Favorites.Load();
            Favorites.Add(items, name, _provider.EngineName, _db, sql);
            Favorites.Save(items);
            nameBox.Text = $"SQL {DateTime.Now:MM-dd HH:mm}";
            refill();
        };
        var result = await dlg.ShowThemedAsync();
        // 批8：按选中项 Id 定位——存过新条目后重载列表索引会漂移，旧索引取值会填错 SQL
        var listNow = Favorites.Load();
        if (result == ContentDialogResult.Primary && lv.SelectedIndex >= 0 && lv.SelectedIndex < favShown.Count)
        {
            var picked = listNow.FirstOrDefault(x => x.Id == favShown[lv.SelectedIndex].Id);
            if (picked is not null) EditorText = picked.Sql;
        }
        else if (result == ContentDialogResult.Secondary && lv.SelectedIndex >= 0 && lv.SelectedIndex < favShown.Count)
        {
            Favorites.Remove(listNow, favShown[lv.SelectedIndex].Id);
            Favorites.Save(listNow);
        }
    }, "查询收藏");

    // ---------- 查询历史 ----------

    private async void ShowHistory()
        => await Safe.RunAsync(async () =>   // 修红：async void 直抛会成停存异常，统一 Safe.RunAsync 兜底
    {
        var list = QueryHistory.Items.Take(50).ToList();
        if (list.Count == 0)
        {
            // 页签化对账批：空态纯提示改气泡卡片，就地下拉不再弹窗
            UI.BubbleCard.ShowTip(_histBtn, "还没有历史记录。执行过的语句会出现在这里。", "bubble-hist-empty");
            return;
        }

        var lv = new ListView { SelectionMode = ListViewSelectionMode.Single, Height = 360 };
        foreach (var h in list)
        {
            string oneLine = h.Sql.Replace("\r", " ").Replace("\n", " ");
            if (oneLine.Length > 90) oneLine = oneLine[..90] + "…";
            lv.Items.Add(new TextBlock
            {
                Text = $"[{h.Time:MM-dd HH:mm}] {h.Engine}/{h.Database}  {oneLine}",
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 480,
            });
        }
        var dlg = new ContentDialog
        {
            Title = "查询历史（点选填入编辑器）",
            Content = lv,
            PrimaryButtonText = "填入所选",
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = _owner.Content.XamlRoot,
        };
        var result = await dlg.ShowThemedAsync();
        if (result == ContentDialogResult.Primary && lv.SelectedIndex >= 0)
            EditorText = list[lv.SelectedIndex].Sql;
    }, "查询历史");

    // ---------- 报表 ----------

    private async Task ShowReport()
    {
        var qr = _last.FirstOrDefault();
        if (qr is null) { _messageBox.Text = "没有可生成报表的结果，请先执行查询或浏览数据。"; return; }
        var (rows, stats) = ReportBuilder.Build(qr);

        var lv = new ListView { Height = 320, SelectionMode = ListViewSelectionMode.None };
        foreach (var c in stats)
        {
            string min = c.Min?.ToString("0.###") ?? "-", max = c.Max?.ToString("0.###") ?? "-", avg = c.Avg?.ToString("0.###") ?? "-";
            string top = c.Top.Count == 0 ? "-" : string.Join("，", c.Top.Select(t => $"{t.Value}（{t.Count}）"));
            lv.Items.Add(new TextBlock
            {
                Text = $"{c.Name}：空 {c.NullCount} · 去重 {c.DistinctCount}" +
                       (c.Min.HasValue ? $" · 最小 {min} · 最大 {max} · 平均 {avg}" : $" · 常见值：{top}"),
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 560,
            });
        }
        var exportBtn = new Button { Content = "导出 HTML 报表", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        var dictBtn = new Button { Content = "导出数据字典（HTML / Word）", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dictBtn, "DataDictExport");   // 批次四格7 验收锚点
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = $"共 {rows} 行 · {qr.Columns.Count} 列", Foreground = Ant.TextSub, FontSize = AntTokens.FontMinor });
        panel.Children.Add(lv);
        panel.Children.Add(exportBtn);
        panel.Children.Add(dictBtn);
        var dlg = new ContentDialog
        {
            Title = "报表 · " + qr.Title,
            Content = panel,
            CloseButtonText = "关闭",
            XamlRoot = _owner.Content.XamlRoot,
        };
        exportBtn.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeChoices.Add("HTML 报表", new List<string> { ".html" });
                picker.SuggestedFileName = $"TaoDBM-报表-{DateTime.Now:yyyyMMdd-HHmm}";
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(_owner));
                var file = await picker.PickSaveFileAsync();
                if (file is null) return;
                await Windows.Storage.FileIO.WriteTextAsync(file, ReportBuilder.ToHtml(qr, qr.Title));
                _messageBox.Text = "报表已导出到 " + file.Path;
            }
            catch (Exception ex) { ShowError(HumanError.Say(ex, "导出失败")); }
        };
        // 数据字典完整导出：当前连接的库逐表取列，HTML / Word 双口径（对账表第五章收口）
        dictBtn.Click += async (_, _) =>
        {
            try
            {
                var tables = new List<DictionaryTable>();
                var names = await _provider.GetChildren(_db);
                foreach (var name in names)
                {
                    List<ColumnSpec> cols;
                    try { cols = await _provider.GetColumns(_db, name); }
                    catch (Exception ex) { AppLog.Debug($"[数据字典] 取列失败跳过 {name}：{ex.Message}"); continue; }   // 审查黄10：静默补痕
                    if (cols.Count == 0) continue;
                    tables.Add(DataDictionary.FromSpecs(name, cols));
                }
                if (tables.Count == 0) { _messageBox.Text = "该库没有可导出的表。"; return; }
                // 批次四格7：索引/外键两段入账（ObjectTreeCatalog 目录口径，失败静默退空段）
                string Cell(object?[] row, List<string> cols, string col)
                {
                    var i = cols.FindIndex(c => string.Equals(c, col, StringComparison.OrdinalIgnoreCase));
                    return i >= 0 && i < row.Length ? Convert.ToString(row[i]) ?? "" : "";
                }
                int idxCount = 0, fkCount = 0;
                try
                {
                    var ixRs = await _provider.Execute(_db, ObjectTreeCatalog.ListIndexes(_provider.Profile.Engine, _db));
                    var ixRows = ixRs.Count > 0 ? ixRs[0].Rows : new List<object?[]>();
                    var ixCols = ixRs.Count > 0 ? ixRs[0].Columns : new List<string>();
                    foreach (var r in ixRows)
                    {
                        var t = tables.FirstOrDefault(x => string.Equals(x.Name, Cell(r, ixCols, "table_name"), StringComparison.OrdinalIgnoreCase));
                        if (t is null) continue;
                        string nu = Cell(r, ixCols, "non_unique"), iu = Cell(r, ixCols, "is_unique"), def = Cell(r, ixCols, "indexdef");
                        bool unique = nu.Length > 0 ? nu == "0"
                            : iu.Length > 0 ? (iu == "1" || string.Equals(iu, "True", StringComparison.OrdinalIgnoreCase))
                            : def.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase);
                        t.Indexes.Add(new DictionaryIndex { Table = t.Name, Name = Cell(r, ixCols, "index_name"), Unique = unique });
                        idxCount++;
                    }
                }
                catch { /* 无索引视图或权限不足：退空段 */ }
                try
                {
                    var fkRs = await _provider.Execute(_db, ObjectTreeCatalog.ListForeignKeys(_provider.Profile.Engine, _db));
                    var fkRows = fkRs.Count > 0 ? fkRs[0].Rows : new List<object?[]>();
                    var fkCols = fkRs.Count > 0 ? fkRs[0].Columns : new List<string>();
                    foreach (var r in fkRows)
                    {
                        var t = tables.FirstOrDefault(x => string.Equals(x.Name, Cell(r, fkCols, "table_name"), StringComparison.OrdinalIgnoreCase));
                        if (t is null) continue;
                        t.ForeignKeys.Add(new DictionaryForeignKey
                        {
                            Table = t.Name,
                            Column = Cell(r, fkCols, "column_name"),
                            RefTable = Cell(r, fkCols, "ref_table"),
                            RefColumn = Cell(r, fkCols, "ref_column"),
                            Name = Cell(r, fkCols, "constraint_name"),
                        });
                        fkCount++;
                    }
                }
                catch { /* 无外键视图或权限不足：退空段 */ }
                AppLog.Write($"[数据字典] 表={tables.Count} 索引={idxCount} 外键={fkCount}");   // 批次四格7 验收锚点
                var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeChoices.Add("HTML 数据字典", new List<string> { ".html" });
                picker.FileTypeChoices.Add("Word 数据字典", new List<string> { ".doc" });
                picker.SuggestedFileName = $"TaoDBM-数据字典-{_db}-{DateTime.Now:yyyyMMdd-HHmm}";
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(_owner));
                var file = await picker.PickSaveFileAsync();
                if (file is null) return;
                bool isWord = file.Path.EndsWith(".doc", StringComparison.OrdinalIgnoreCase);
                string content = isWord
                    ? DataDictionary.ToWord(tables, $"数据字典 · {_db}")
                    : DataDictionary.ToHtml(tables, $"数据字典 · {_db}");
                await Windows.Storage.FileIO.WriteTextAsync(file, content);
                _messageBox.Text = $"数据字典已导出（{tables.Count} 张表）到 " + file.Path;
            }
            catch (Exception ex) { ShowError(HumanError.Say(ex, "字典导出失败")); }
        };
        await dlg.ShowThemedAsync();
    }

    // ---------- SQL 语法高亮（RichEditBox 着色） ----------

    /// <summary>编辑器文本（Document 读写，末尾可能有段落符，执行前会 Trim）。</summary>
    public string EditorText
    {
        get
        {
            try { _editor.Document.GetText(Microsoft.UI.Text.TextGetOptions.None, out var t); return t ?? ""; }
            catch (Exception ex) { AppLog.Debug($"[编辑器] 读文本失败回空：{ex.Message}"); return ""; }   // 审查黄10：静默补痕
        }
        set
        {
            _applying = true;
            Safe.Run(() => _editor.Document?.SetText(Microsoft.UI.Text.TextSetOptions.None, value ?? ""), "编辑器写文本");
            _applying = false;
            ApplyHighlight();
        }
    }

    private void SetEditorFont()
    {
        try
        {
            var prefs = UiFontPrefs.Load();   // 发现152：编辑器字体字号随外观偏好（损坏/缺失回落默认）
            var fmt = _editor.Document.GetDefaultCharacterFormat();
            fmt.Name = prefs.EditorFontFamily;
            fmt.Size = prefs.EditorFontSize;
            _editor.Document.SetDefaultCharacterFormat(fmt);
            ApplyHighlight();
        }
        catch { /* 字体设置失败不影响使用 */ }
    }

    /// <summary>按 SqlHighlighter 词法结果着色，保留光标位置。</summary>
    /// <summary>换肤后重刷高亮：关键字取当前主题主色（ThemeApplied 在画刷变色后广播）。</summary>
    private void OnThemeApplied(IReadOnlyDictionary<string, string> pal)
    {
        if (_mode == WorkMode.Query) ApplyHighlight();
    }

    /// <summary>按 SqlHighlighter 词法结果着色，保留光标位置；批7：skipIfUnchanged=true 时全文与上次快照一致即跳过（防抖重复触发不再整篇重刷），换肤等强制刷新路径传 false。</summary>
    private void ApplyHighlight(bool skipIfUnchanged = false)
    {
        if (_mode != WorkMode.Query) return;
        var doc = _editor.Document;
        if (doc is null) return;
        _applying = true;
        try
        {
            string text = EditorText;
            if (text.Length == 0) return;
            if (skipIfUnchanged && text == _hlLastText) return;
            int caret = doc.Selection?.StartPosition ?? 0;

            // 先整体还原默认色，避免已删关键字的残色
            doc.GetRange(0, text.Length).CharacterFormat.ForegroundColor = Ant.Text.Color;

            foreach (var t in SqlHighlighter.Tokenize(text))
            {
                if (t.Kind == TokenKind.Plain) continue;
                int s = Math.Min(t.Start, text.Length);
                int e = Math.Min(t.Start + t.Length, text.Length);
                if (e <= s) continue;
                var r = doc.GetRange(s, e);
                r.CharacterFormat.ForegroundColor = t.Kind switch
                {
                    TokenKind.Keyword => Ant.Primary.Color,
                    TokenKind.TypeName => Ant.Color("722ED1"),
                    TokenKind.String => Ant.Color("D46B08"),
                    TokenKind.Comment => Ant.Color("8C8C8C"),
                    TokenKind.Number => Ant.Color("389E0D"),
                    TokenKind.QuotedIdent => Ant.Color("13C2C2"),
                    _ => Ant.Color("595959"),
                };
                if (t.Kind is TokenKind.Keyword or TokenKind.TypeName) r.CharacterFormat.Bold = Microsoft.UI.Text.FormatEffect.On;
                if (t.Kind == TokenKind.Comment) r.CharacterFormat.Italic = Microsoft.UI.Text.FormatEffect.On;
            }

            // 批次一：括号配对高亮——光标落在括号旁时给两端加底色，先整体还原底色防残色
            try
            {
                doc.GetRange(0, text.Length).CharacterFormat.BackgroundColor = Microsoft.UI.Colors.Transparent;
                if (SqlBracketMatcher.Match(text, caret) is { } pair)
                {
                    doc.GetRange(pair.Open, pair.Open + 1).CharacterFormat.BackgroundColor = Ant.Color("FFF1B8");
                    doc.GetRange(pair.Close, pair.Close + 1).CharacterFormat.BackgroundColor = Ant.Color("FFF1B8");
                }
            }
            catch { /* 配对高亮失败不影响编辑 */ }

            _hlLastText = text;   // 批7：整篇刷完才记快照，中途异常则下轮防抖照常重刷
            if (skipIfUnchanged) doc.Selection?.SetRange(caret, caret);   // 批8：换肤路径不折叠用户选区（原 SetRange 把选区收成光标）
        }
        catch { /* 高亮失败不影响编辑 */ }
        finally { _applying = false; }
    }

    // ---------- SQL 补全（㉔ 设计稿冻结 2026-11-25：输入即弹＋Ctrl+Space 兜底，候选三层，别名感知） ----------

    /// <summary>表名候选懒加载：一次取当前库子对象清单后缓存（融合远端 D-12 能力）；60 秒过期重取（设计稿口径）。</summary>
    private void EnsureTables()
    {
        if (_tablesLoading) return;
        if (_tables.Count > 0 && DateTimeOffset.UtcNow - _tablesAt < TimeSpan.FromSeconds(SqlComplete.MetaCacheSeconds)) return;
        _tablesLoading = true;
        _ = EnsureTablesAsync();
    }

    private async Task EnsureTablesAsync()
    {
        try { var kids = await _provider.GetChildren(_db); _tables = kids.ToList(); _tablesAt = DateTimeOffset.UtcNow; }
        catch { /* 元数据取不到就只用关键字＋列 */ }
        finally { _tablesLoading = false; }
    }

    private static readonly string[] Keywords =
    {
        "SELECT", "FROM", "WHERE", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE",
        "CREATE", "TABLE", "DROP", "ALTER", "JOIN", "LEFT", "RIGHT", "INNER", "OUTER",
        "GROUP", "BY", "ORDER", "HAVING", "LIMIT", "OFFSET", "AND", "OR", "NOT", "NULL",
        "IS", "IN", "AS", "DISTINCT", "COUNT", "SUM", "AVG", "MIN", "MAX", "LIKE",
        "BETWEEN", "EXISTS", "UNION", "ALL", "DESC", "ASC", "PRIMARY", "KEY", "INDEX",
    };

    private Popup? _completePopup;
    private ListView? _completeList;
    private bool _completePointerOver;   // 云460修红：指针悬停浮层时失焦不关（点列表项/滚动不误收）
    private int _completeStart;
    private List<string> _completeAll = new();
    private DateTimeOffset _tablesAt = DateTimeOffset.MinValue;   // ㉔：表名缓存水位（60 秒过期）
    private readonly Dictionary<string, (List<string> Cols, DateTimeOffset At)> _colCache = new();   // ㉔：别名/表名字段缓存
    private readonly HashSet<string> _colLoading = new();
    private bool _inserting;   // ㉔：补全插入中，挡住自动弹出（插入走 GetRange 定点编辑，保撤销）
    private string? _completeLastLoggedWord;   // 云483降频：同词根零候选连发只记首行，防刷屏冲走落账锚
    // 格7：流式导出进度与取消
    private TextBlock? _exportProgressText;
    private CancellationTokenSource? _exportCts;
    // 格3：导入取消
    private CancellationTokenSource? _importCts;

    private void ShowComplete()
    {
        // 云444修红（S76 定谳用）：三条触发路径 applog 零新增行——ShowComplete 内任何异常被
        // UnhandledException（e.Handled=true，写 crash.log 不进 applog）吞成「无日志无弹层应用不死」。
        // 入口/无候选/异常全落账，下一轮定点跑即定谳。
        // 云483降频（run46499599756 定谳）：零候选轮询触发每 250ms 一行，把 [错误横幅] 等落账锚
        // 冲出走查 tail 读取窗（S63c/S63g 全族假红实锤：S63d 横幅可见、S63h 横幅消失均过，产品行为无恙）。
        // 改同词根连发只记首行、有候选必记；弹层真打开仍必账（[补全] 打开行不动）。
        try
        {
            int caret = _editor.Document?.Selection?.StartPosition ?? 0;
            var candidates = ComputeCandidates(EditorText, caret, out int start, out string word);
            bool zeroCand = candidates is null || candidates.Count == 0;
            bool popupOpen = _completePopup?.IsOpen == true;
            if (!zeroCand || popupOpen || !string.Equals(word, _completeLastLoggedWord, StringComparison.Ordinal))
            {
                AppLog.Write($"[补全] 触发 词={word} caret={caret} 候选={(candidates is null ? "装载中" : candidates.Count.ToString())}");
                _completeLastLoggedWord = word;
            }
            if (zeroCand || candidates is null) { CloseCompletePopup(); return; }   // 云484：candidates is null 供流分析收窄（CS8601/CS8602，zeroCand 变量不携带判空态）
            _completeStart = start;
            _completeAll = candidates;
            OpenCompletePopup();
            AppLog.Write($"[补全] 打开 候选={candidates.Count} 词={word}");
        }
        catch (Exception ex)
        {
            AppLog.Write("[补全] 异常 " + ex.GetType().Name + " " + ex.Message.Replace('\r', ' ').Replace('\n', ' '));
            CloseCompletePopup();
        }
    }

    /// <summary>输入即弹（㉔）：弹层未开时，光标前是词根字符或限定点才弹；开关关、程序写文本、插入中一律不弹。</summary>
    private void OnAutoCompleteTextChanged(object? sender, RoutedEventArgs e)
    {
        if (_applying || _inserting || _mode != WorkMode.Query)
        {
            // 云444修红（S76 定谳用）：抑制路径落账（常见字符检查保持静默防刷屏）
            AppLog.Write($"[补全] 抑制 applying={_applying} inserting={_inserting} mode={_mode}");
            return;
        }
        if (_completePopup is { IsOpen: true }) return;   // 已开：走 OnCompleteTextChanged 重过滤
        if (!SqlCompletePrefs.Load()) { AppLog.Write("[补全] 抑制 开关关"); return; }
        int caret = _editor.Document?.Selection?.StartPosition ?? 0;
        string text = EditorText;
        if (caret < 1 || caret > text.Length) return;
        char prev = text[caret - 1];
        if (!(char.IsLetterOrDigit(prev) || prev == '_' || prev == '.')) return;
        ShowComplete();
    }

    /// <summary>候选三层（㉔ 设计稿）：限定词 x. → 该表字段（60 秒缓存，未命中异步装载）；否则关键字＋表名＋当前列。</summary>
    private List<string>? ComputeCandidates(string text, int caret, out int start, out string word)
    {
        start = caret;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_')) start--;
        word = text[start..caret];

        string? qualTable = SqlComplete.QualifierTable(text, caret);
        if (qualTable is not null)
        {
            var cols = CachedColumns(qualTable);
            return cols is null ? null : SqlComplete.FilterQualified(cols, word);   // null＝装载中，本轮不出候选（发现66：空词根回全量字段上限8）
        }
        if (word.Length == 0) return new List<string>();   // 无词根无限定词不弹（避免全量噪音）
        EnsureTables();
        return SqlComplete.Filter(Keywords.Concat(_tables).Concat(_cols.Select(c => c.Name)), word);
    }

    /// <summary>字段缓存命中返回清单；未命中触发异步装载（60 秒过期，失败静默降级空集）。</summary>
    private List<string>? CachedColumns(string table)
    {
        if (_colCache.TryGetValue(table, out var hit) &&
            DateTimeOffset.UtcNow - hit.At < TimeSpan.FromSeconds(SqlComplete.MetaCacheSeconds))
            return hit.Cols;
        if (_colLoading.Add(table))
        {
            _ = LoadColumnsAsync(table);
            AppLog.Write($"[补全] 字段装载中 表={table}");
        }
        return null;
    }

    private async Task LoadColumnsAsync(string table)
    {
        try
        {
            var cols = await _provider.GetColumns(_db, table);
            _colCache[table] = (cols.Select(c => c.Name).ToList(), DateTimeOffset.UtcNow);
            // 装载完成：浮层开着就重刷候选；没开且光标仍停在限定点后，就地补弹
            Safe.Run(() =>
            {
                if (_completePopup is { IsOpen: true }) RefreshCompleteList();
                else if (_mode == WorkMode.Query && !_inserting) ShowComplete();
            }, "补全刷新");
        }
        catch { _colCache[table] = (new List<string>(), DateTimeOffset.UtcNow); }   // 元数据失败静默降级
        finally { _ = _colLoading.Remove(table); }
    }

    private void RefreshCompleteList()
    {
        int caret = _editor.Document?.Selection?.StartPosition ?? 0;
        var candidates = ComputeCandidates(EditorText, caret, out int start, out _);
        if (candidates is null || candidates.Count == 0) { CloseCompletePopup(); return; }
        _completeStart = start;
        _completeAll = candidates;
        if (_completeList is not null) { FillCompleteItems(_completeList); _completeList.SelectedIndex = 0; }
    }

    private void OpenCompletePopup()
    {
        CloseCompletePopup();
        // 云470修红（真库 S65a/S20 置文族定谳）：浮层弹出即抢键盘焦点，后续字符被浮层吞掉
        //（readback 实锤首字符丢失，applog [补全] 触发/打开每 250ms 一轮）——候选列表不接焦、
        // 弹出后把焦点还给编辑器，键入全程留在编辑器，导航键仍走 OnCompleteKeyDown。
        var lv = new ListView { SelectionMode = ListViewSelectionMode.Single, Height = 280, MaxWidth = 380, IsTabStop = false, AllowFocusOnInteraction = false };
        // 云472追修（对齐批空档审码）：IsTabStop 只挡 ListView 自身，选中项的 ListViewItem 容器仍可编程接焦——
        // SelectedIndex 一设焦点就溜进容器，编辑器失焦、浮层闪开关（applog 每 250ms 一轮的第二层根因）。
        // 容器级禁焦：IsTabStop/AllowFocusOnInteraction 全关，焦点全程钉在编辑器。
        lv.ItemContainerStyle = new Style(typeof(ListViewItem));
        lv.ItemContainerStyle.Setters.Add(new Setter(Control.IsTabStopProperty, false));
        lv.ItemContainerStyle.Setters.Add(new Setter(Control.AllowFocusOnInteractionProperty, false));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(lv, "SqlCompleteList");
        FillCompleteItems(lv);
        lv.SelectedIndex = 0;
        lv.DoubleTapped += (_, _) => InsertComplete();
        _completeList = lv;
        var border = new Border
        {
            Child = lv,
            Background = (Brush?)Application.Current.Resources["AntCard"],
            BorderBrush = Ant.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(border, "SqlCompletePopup");
        var popup = new Popup { Child = border, IsLightDismissEnabled = true };
        // WinUI 3：未挂视觉树的 Popup 必须显式设 XamlRoot，否则 IsOpen 抛 COMException
        if (_owner.Content?.XamlRoot is { } xr) popup.XamlRoot = xr;
        // 光标矩形定位：编辑器在窗口内的原点＋光标矩形偏移；取不到时退编辑器左上
        try
        {
            var origin = _editor.TransformToVisual(_owner.Content).TransformPoint(new Windows.Foundation.Point(0, 0));
            _editor.Document!.Selection!.GetRect(Microsoft.UI.Text.PointOptions.None, out var rect, out _);
            popup.HorizontalOffset = origin.X + rect.X;
            popup.VerticalOffset = origin.Y + rect.Y + rect.Height + 4;
        }
        catch
        {
            try
            {
                var origin = _editor.TransformToVisual(_owner.Content).TransformPoint(new Windows.Foundation.Point(0, 0));
                popup.HorizontalOffset = origin.X + 40;
                popup.VerticalOffset = origin.Y + 40;
            }
            catch { popup.HorizontalOffset = 80; popup.VerticalOffset = 120; }
        }
        popup.Closed += (_, _) => { if (ReferenceEquals(_completePopup, popup)) { _completePopup = null; _completeList = null; } };
        _completePopup = popup;
        // 云460修红：浮层弹出后赖着不关（压住右键菜单与网格菜单）——失焦/执行/右键时主动收口；
        // 指针悬停浮层上（点列表项、滚动候选）不因失焦误关，交由 DoubleTapped/Esc 收口
        _completePointerOver = false;
        border.PointerEntered += (_, _) => _completePointerOver = true;
        border.PointerExited += (_, _) => _completePointerOver = false;
        _editor.LostFocus -= OnCompleteEditorLostFocus;
        _editor.LostFocus += OnCompleteEditorLostFocus;
        popup.IsOpen = true;
        // 云470修红：弹出后焦点显式还给编辑器（浮层不接焦），键入不中断、浮层不因失焦闪开关
        _editor.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        _editor.KeyDown -= OnCompleteKeyDown;
        _editor.KeyDown += OnCompleteKeyDown;
        _editor.TextChanged -= OnCompleteTextChanged;
        _editor.TextChanged += OnCompleteTextChanged;
    }

    private void FillCompleteItems(ListView lv)
    {
        lv.Items.Clear();
        foreach (var k in _completeAll)
            lv.Items.Add(new TextBlock { Text = k, FontFamily = (FontFamily)Application.Current.Resources["AntMono"] });
    }

    private void OnCompleteKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_completePopup is null || !_completePopup.IsOpen || _completeList is null) return;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Down:
                if (_completeList.SelectedIndex < _completeList.Items.Count - 1) _completeList.SelectedIndex++;
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Up:
                if (_completeList.SelectedIndex > 0) _completeList.SelectedIndex--;
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Enter:
            case Windows.System.VirtualKey.Tab:
                InsertComplete();
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Escape:
                CloseCompletePopup();
                e.Handled = true;
                break;
        }
    }

    private void OnCompleteTextChanged(object? sender, RoutedEventArgs e)
    {
        // 继续输入重过滤；插入路径由 _applying/_inserting 挡住（高亮定时器同款口径）
        if (_completePopup is null || !_completePopup.IsOpen || _applying || _inserting) return;
        RefreshCompleteList();
    }

    private void OnCompleteEditorLostFocus(object sender, RoutedEventArgs e)
    {
        // 云460修红：编辑器失焦且指针不在浮层上→收浮层（防浮层压住其他界面）
        if (!_completePointerOver) CloseCompletePopup();
    }

    private void InsertComplete()
    {
        if (_completeList is null || _completeList.SelectedIndex < 0) { CloseCompletePopup(); return; }
        string pick = _completeAll[_completeList.SelectedIndex];
        // ㉔：特殊字符表/字段自动 Provider.Quote；插入走 GetRange 定点替换词根，保撤销（发现 56 同口径）
        string insert = SqlComplete.NeedsQuote(pick) ? _provider.Quote(pick) : pick;
        var doc = _editor.Document;
        if (doc is null) { CloseCompletePopup(); return; }
        int caret = doc.Selection?.StartPosition ?? 0;
        int start = Math.Min(_completeStart, caret);
        CloseCompletePopup();   // 先摘钩再改文本，插入不触发补全重弹
        _inserting = true;
        try
        {
            doc.GetRange(start, caret).Text = insert;   // 修红：GetRange 是 start/end 口径，原传长度致行中补全插入错位（同文件 2821/2842 按终点用）
            doc.Selection?.SetRange(start + insert.Length, start + insert.Length);
        }
        finally { _inserting = false; }
        AppLog.Write($"[补全] 插入 {pick}");
        _editor.Focus(FocusState.Programmatic);
    }

    private void CloseCompletePopup()
    {
        if (_completePopup is not null) { var p = _completePopup; _completePopup = null; p.IsOpen = false; }
        _completeList = null;
        _editor.KeyDown -= OnCompleteKeyDown;
        _editor.TextChanged -= OnCompleteTextChanged;
        _editor.LostFocus -= OnCompleteEditorLostFocus;
    }
}
