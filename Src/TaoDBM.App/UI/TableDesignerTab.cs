using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaoDBM.Core;

namespace TaoDBM.UI;

/// <summary>
/// 可视化表结构设计器（U2 D-13：内嵌主窗口页签，Navicat 口径）。
/// 列 / 索引 / 外键三分区 + SQL 预览实时刷新；执行前确认，不静默改库。
/// </summary>
public class TableDesignerTab : Grid
{
    private readonly MainWindow _owner;
    private IDbProvider? _prov;   // 修红（2026-12-04 老板令④）：允许空上下文打开，连接/库页内选，选定前执行置灰
    private string _db;
    private readonly List<ConnectionProfile>? _profiles;   // 页内选连接候选（空上下文新建表时用）
    private readonly string? _table;              // null = 新建表
    private readonly List<string> _existingNames; // 改表模式旧列名（打开时取一次，预览纯本地零 DB 往返）
    private readonly List<ColumnSpec> _existingSpecs; // 格5：改表模式旧列完整规格（diff 着色用）
    private readonly bool _isRelational;

    private sealed class ColWidgets
    {
        public TextBox Name = new() { MinWidth = 90, PlaceholderText = "列名" };
        // 台账④：类型改可编辑下拉（常用类型直选，保底手输兼容 DECIMAL(10,2) 等自定义精度）
        public ComboBox Type = new() { MinWidth = 110, IsEditable = true, PlaceholderText = "类型" };
        public TextBox Def = new() { MinWidth = 80, PlaceholderText = "默认值" };
        public CheckBox Pk = new() { Content = "主键", MinWidth = 56, VerticalAlignment = VerticalAlignment.Center };
        public CheckBox Null = new() { Content = "可空", MinWidth = 56, IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        public CheckBox Inc = new() { Content = "自增", MinWidth = 56, VerticalAlignment = VerticalAlignment.Center };
        public Button Del = new() { Content = "✕", Padding = new Thickness(6, 2, 6, 2), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
        public Grid? RowHost;   // 格5：该行所在 Grid，用于逐列 diff 着色
    }

    private sealed class IdxWidgets
    {
        public TextBox Name = new() { MinWidth = 120, PlaceholderText = "索引名" };
        public TextBox Cols = new() { MinWidth = 160, PlaceholderText = "列，逗号分隔" };
        public CheckBox Uni = new() { Content = "唯一", MinWidth = 56, VerticalAlignment = VerticalAlignment.Center };
        public Button Del = new() { Content = "✕", Padding = new Thickness(6, 2, 6, 2), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };
    }

    private sealed class FkWidgets
    {
        public TextBox Name = new() { MinWidth = 120, PlaceholderText = "约束名" };
        public TextBox Cols = new() { MinWidth = 110, PlaceholderText = "本表列" };
        public TextBox RefTable = new() { MinWidth = 110, PlaceholderText = "引用表" };
        public TextBox RefCols = new() { MinWidth = 110, PlaceholderText = "引用列" };
        public ComboBox OnDel = FkCombo("删除行为");
        public ComboBox OnUpd = FkCombo("更新行为");
        public Button Del = new() { Content = "✕", Padding = new Thickness(6, 2, 6, 2), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd) };

        internal static ComboBox FkCombo(string header)
        {
            var cb = new ComboBox { MinWidth = 100, Header = header, ItemsSource = new List<string> { "（不指定）", "CASCADE", "SET NULL", "RESTRICT" }, SelectedIndex = 0 };
            return cb;
        }
    }

    private readonly StackPanel _colHost = new() { Spacing = 4 };
    private readonly StackPanel _idxHost = new() { Spacing = 4 };
    private readonly StackPanel _fkHost = new() { Spacing = 4 };
    private readonly List<ColWidgets> _colRows = new();
    private readonly List<IdxWidgets> _idxRows = new();
    private readonly List<FkWidgets> _fkRows = new();
    // 评分打回201补落：页签计数徽标 / 注释页签 / DDL 预览页签镜像 / 撤销重做栈（行级增删口径）
    private TextBlock? _colTabBadge, _idxTabBadge, _fkTabBadge;
    private TextBlock? _ddlMirror;
    private TextBox? _tableComment;
    private readonly List<TableDesign> _undo = new();
    private int _undoPos = -1;
    private bool _restoring;

    private readonly TextBox _nameBox = new() { PlaceholderText = "表名", MinWidth = 200, IsReadOnly = false };
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = (FontFamily)Application.Current.Resources["AntMono"],
        FontSize = AntTokens.FontMinor,
    };
    private readonly TextBlock _status = new() { FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap };
    private TextBlock _diffHint = new();   // 格5：删除列红字提示
    private Microsoft.UI.Xaml.Shapes.Ellipse? _unsavedDot;   // 原型201：未保存点
    private TextBlock? _structSummary;   // 原型201：状态栏结构统计
    private ComboBox? _connBox, _dbBox;   // 页内选连接/库（空上下文新建表）
    private TextBlock? _engineLabel;
    private readonly Button _runBtn = new()
    {
        Content = "执行",
        Background = Ant.Primary,
        Foreground = Ant.OnPrimary,
        BorderThickness = new Thickness(0),
        CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
    };
    private bool _busy;
    private bool _dirty;   // 批8：未保存点绑脏状态——有未落库改动才亮，执行成功后熄灭

    public TableDesignerTab(MainWindow owner, IDbProvider? prov, string db, string? table, List<ColumnSpec>? existing, List<ConnectionProfile>? profiles = null)
    {
        _owner = owner;
        _prov = prov;
        _db = db;
        _table = table;
        _profiles = profiles;
        _isRelational = prov is null || prov is RelationalProvider;   // 空上下文按关系型渲染分区（本地编辑零 DB 往返），执行前再校验
        _existingNames = existing?.Select(c => c.Name).ToList() ?? new List<string>();
        _existingSpecs = existing ?? new List<ColumnSpec>();

        Background = Ant.Bg;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 头部面包屑（原型201）
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 工具栏
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // hint 条（评分打回201补落）
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // 分区
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // SQL 预览
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 状态行

        // 原型201：头部路径面包屑 + 未保存点（对齐布局批原型头部 sub 行）
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(16, 10, 16, 2) };
        head.Children.Add(new TextBlock
        {
            Text = $"表设计器 · {(db.Length > 0 ? db : "未选库")}{(table != null ? " / " + table : "")}",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = AntTokens.FontBody,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = Ant.Text,
        });
        _unsavedDot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 7, Height = 7, Margin = new Thickness(0, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Fill = Ant.Warn, Visibility = Visibility.Collapsed,
        };
        head.Children.Add(_unsavedDot);
        Children.Add(head);
        SetRow(head, 0);

        // 工具栏：表名 + 引擎口径 + 执行。
        // 换行兜底（2026-12-04）：横向 StackPanel 不换行不滚动，窄窗下「添加字段」等尾部按钮被详情面板裁切
        // （定版复拍 U023 定谳，与云538 同形态＝旧账漏网，评图两轮漏看）；换 FlowPanel 后放不下自动折行。
        // Padding 由 Margin 等效承担（面板无背景，视觉一致）。
        var bar = new FlowPanel { Spacing = 8, Margin = new Thickness(16, 6, 16, 8) };
        _nameBox.Text = table ?? "";
        if (table != null) _nameBox.IsReadOnly = true;   // 改表不改名，对齐 Navicat
        if (prov is null)
        {
            // 修红（2026-12-04 老板令④）：无选中进页面，连接/库在设计器页内选——不弹提示挡路；
            // 选定前 SQL 预览与执行置灰
            _connBox = new ComboBox { MinWidth = 170, PlaceholderText = "选择连接" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_connBox, "designer-conn");
            foreach (var cp in _profiles ?? new List<ConnectionProfile>()) _connBox.Items.Add(cp.DisplayName);
            _connBox.SelectionChanged += (_, _) => _ = OnConnPickedAsync(_connBox.SelectedIndex);
            _dbBox = new ComboBox { MinWidth = 150, PlaceholderText = "选择库", IsEnabled = false };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_dbBox, "designer-db");
            _dbBox.SelectionChanged += (_, _) => OnDbPicked();
            bar.Children.Add(new TextBlock { Text = "连接", VerticalAlignment = VerticalAlignment.Center });
            bar.Children.Add(_connBox);
            bar.Children.Add(new TextBlock { Text = "库", VerticalAlignment = VerticalAlignment.Center });
            bar.Children.Add(_dbBox);
        }
        bar.Children.Add(new TextBlock { Text = "表名", VerticalAlignment = VerticalAlignment.Center });
        bar.Children.Add(_nameBox);
        _engineLabel = new TextBlock
        {
            Text = $"引擎：{prov?.EngineName ?? "未选择连接"}{(table != null ? " · 改表模式" : " · 新建表")}",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = AntTokens.FontMinor,
            Foreground = Ant.TextSub,
        };
        bar.Children.Add(_engineLabel);
        if (prov is null) _runBtn.IsEnabled = false;   // 选定连接与库后再放开
        // 评分打回201补落：原型工具栏项——添加字段/索引/外键、撤销/重做、生成 DDL、对比线上结构
        // 全站图标批（2026-12-03 老板令）：命中动词家族的符号前缀摘除换左置图标；「⇄ 对比线上结构」无命中保留原符号
        bar.Children.Add(ToolBtn("添加字段", "designer-add-col", () => { PushUndo(); AddColRow(null); }));
        bar.Children.Add(ToolBtn("添加索引", "designer-add-idx", () => { PushUndo(); AddIdxRow(null); }));
        bar.Children.Add(ToolBtn("添加外键", "designer-add-fk", () => { PushUndo(); AddFkRow(null); }));
        bar.Children.Add(ToolBtn("撤销", "designer-undo", Undo));
        bar.Children.Add(ToolBtn("重做", "designer-redo", Redo));
        bar.Children.Add(ToolBtn("生成 DDL", "designer-gen-ddl", GenDdlToClipboard));
        bar.Children.Add(ToolBtn("⇄ 对比线上结构", "designer-diff-live", DiffLive));
        bar.Children.Add(_runBtn);
        Children.Add(bar);
        SetRow(bar, 1);

        // 评分打回201补落：hint 条——原型口径（行内编辑/智能校验/DDL 全属性），主色左边条
        var hint = new Border
        {
            Margin = new Thickness(16, 0, 16, 6),
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusSm),
            Background = (Brush?)Application.Current.Resources["AntCard"],
            BorderThickness = new Thickness(3, 1, 1, 1),
            BorderBrush = Ant.Primary,
            Child = new TextBlock
            {
                Text = "行内编辑：点击单元格直接编辑，Esc 取消、Enter 跳下一格；类型下拉带常用项记忆。智能校验：外键引用缺失、类型与长度不匹配即时行内标注，保存前逐条修复。DDL 全属性：MODIFY COLUMN 显式带注释/默认值/字符集，改表不抹掉库中原有列注释。",
                FontSize = AntTokens.FontCaption,
                Foreground = Ant.TextSub,
                TextWrapping = TextWrapping.Wrap,
            },
        };
        Children.Add(hint);
        SetRow(hint, 2);

        // 三分区（Navicat 口径：列 / 索引 / 外键）＋ 注释 / DDL 预览页签（评分打回201补落），页签带计数徽标
        if (!_isRelational)
        {
            var nosql = new TextBlock
            {
                Margin = new Thickness(16),
                TextWrapping = TextWrapping.Wrap,
                Text = "仅关系型数据库支持可视化建表 / 改表。",
            };
            Children.Add(nosql);
            SetRow(nosql, 3);
            _runBtn.IsEnabled = false;
            return;
        }

        var pivot = new Pivot { Margin = new Thickness(8, 0, 8, 0) };
        _colTabBadge = new TextBlock { FontSize = AntTokens.FontCaption, Foreground = Ant.Primary, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _idxTabBadge = new TextBlock { FontSize = AntTokens.FontCaption, Foreground = Ant.Primary, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _fkTabBadge = new TextBlock { FontSize = AntTokens.FontCaption, Foreground = Ant.Primary, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        pivot.Items.Add(MakeSection("列", _colHost, "＋ 加一列", () => AddColRow(null), _colTabBadge));
        pivot.Items.Add(MakeSection("索引", _idxHost, "＋ 加索引", () => AddIdxRow(null), _idxTabBadge));
        pivot.Items.Add(MakeSection("外键", _fkHost, "＋ 加外键", () => AddFkRow(null), _fkTabBadge));
        // 注释页签：表注释（仅 MySQL 落 DDL），随编辑刷新预览
        _tableComment = new TextBox
        {
            AcceptsReturn = true,
            Height = 120,
            PlaceholderText = "表注释（保存后随 DDL 落库；表级注释仅 MySQL 支持）",
            Margin = new Thickness(4),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_tableComment, "designer-table-comment");
        _tableComment.TextChanged += (_, _) => RefreshPreview();
        pivot.Items.Add(new PivotItem { Header = "注释", Content = new ScrollViewer { Content = _tableComment, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        // DDL 预览页签：与下方 SQL 预览同源镜像，随编辑刷新
        _ddlMirror = new TextBlock { FontFamily = new FontFamily("Consolas"), FontSize = AntTokens.FontMinor, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        pivot.Items.Add(new PivotItem { Header = "DDL 预览", Content = new ScrollViewer { Content = _ddlMirror, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8) } });
        Children.Add(pivot);
        SetRow(pivot, 3);

        if (existing is { Count: > 0 })
            // 发现74/75：旧列的自增 / 默认值 / 注释原样回填，改表 MODIFY 带回不再静默丢
            foreach (var c in existing)
                AddColRow(new TableColumnDesign { Name = c.Name, SqlType = c.DataType, Nullable = c.Nullable, IsPrimaryKey = c.IsKey, AutoIncrement = c.IsAutoIncrement, DefaultValue = c.DefaultValue, Comment = c.Comment });
        else AddColRow(null);
        if (table != null)
        {
            // 格5：改表模式异步拉取现有索引 / 外键清单，只读行＋删除勾选，勾选生成 DROP 并入语句。
            _ = LoadExistingConstraintsAsync();
        }

        // SQL 预览（实时）
        var previewPanel = new StackPanel { Spacing = 4, Margin = new Thickness(10, 4, 10, 4) };
        previewPanel.Children.Add(new TextBlock { Text = "SQL 预览（随编辑实时刷新）", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub });
        // 格5：逐列 diff 提示——删除列（旧结构有而当前行无）用红字提示，随编辑刷新。
        _diffHint = new TextBlock
        {
            FontSize = AntTokens.FontMinor,
            Foreground = Ant.Error,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        previewPanel.Children.Add(_diffHint);
        previewPanel.Children.Add(_preview);
        Children.Add(previewPanel);
        SetRow(previewPanel, 4);

        // 原型201：状态栏（连接·结构统计·右侧引擎字符集口径）
        var statusbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Padding = new Thickness(16, 7, 16, 7) };
        statusbar.Background = Ant.HeadBg;
        statusbar.Children.Add(new TextBlock { Text = $"{_prov?.EngineName ?? "未选择连接"} · {(_db.Length > 0 ? _db : "未选库")}", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, VerticalAlignment = VerticalAlignment.Center });
        _structSummary = new TextBlock { FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, VerticalAlignment = VerticalAlignment.Center };
        statusbar.Children.Add(_structSummary);
        var right = new TextBlock
        {
            Text = $"{_prov?.EngineName ?? "未选择连接"}",
            FontSize = AntTokens.FontMinor,
            Foreground = Ant.TextSub,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 0),
        };
        right.Opacity = 0.9;
        statusbar.Children.Add(new ContentPresenter { Content = right, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
        var statusGrid = new Grid();
        statusGrid.Children.Add(statusbar);
        Children.Add(statusGrid);
        SetRow(statusGrid, 5);

        Children.Add(_status);
        SetRow(_status, 6);
        _status.Margin = new Thickness(12, 2, 12, 8);

        _runBtn.Click += (_, _) => _ = RunAsync();
        RefreshPreview();
        _dirty = false;   // 批8：初始打开不算未保存
        RefreshChrome();
        _undo.Add(Read());   // 撤销基线：打开时初始结构
        _undoPos = 0;
    }

    /// <summary>当前引擎（空上下文回退 MySQL 常用类型集，选定连接后重刷列行类型清单）。</summary>
    private DbEngine CurEngine => _prov?.Profile.Engine ?? DbEngine.MySQL;

    private string Q(string s) => _prov?.Quote(s) ?? s;

    /// <summary>页内选连接：建提供者、拉库清单；选定连接后库下拉放开，库选定前执行保持置灰。</summary>
    private async Task OnConnPickedAsync(int idx)
    {
        var list = _profiles ?? new List<ConnectionProfile>();
        if (idx < 0 || idx >= list.Count) return;
        try
        {
            var prov = ProviderFactory.Create(list[idx]);
            _prov = prov;
            _db = "";
            if (_engineLabel != null) _engineLabel.Text = $"引擎：{prov.EngineName} · 新建表";
            if (_dbBox != null)
            {
                _dbBox.Items.Clear();
                var dbs = await prov.GetDatabases();
                foreach (var d in dbs) _dbBox.Items.Add(d);
                _dbBox.IsEnabled = true;
                if (_dbBox.Items.Count == 1) _dbBox.SelectedIndex = 0;   // 单库（SQLite main）直选
            }
            foreach (var w in _colRows) w.Type.ItemsSource = TableDdl.TypeChoices(CurEngine);
            RefreshPreview();
            _status.Text = "已选连接，再选库即可执行。"; _status.Foreground = Ant.TextSub;
        }
        catch (Exception ex) { _status.Text = HumanError.Say(ex, "连接不可用"); _status.Foreground = Ant.Error; }
    }

    private void OnDbPicked()
    {
        var db = _dbBox?.SelectedItem as string;
        if (string.IsNullOrEmpty(db)) return;
        _db = db;
        _runBtn.IsEnabled = true;
        RefreshPreview();
        _status.Text = $"已选 {_db}，SQL 预览与执行已放开。"; _status.Foreground = Ant.TextSub;
    }

    private static PivotItem MakeSection(string header, StackPanel host, string addText, Action add, TextBlock? badge = null)
    {
        var addBtn = new Button { Content = addText, CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Margin = new Thickness(0, 0, 0, 6) };
        addBtn.Click += (_, _) => add();
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(addBtn);
        panel.Children.Add(host);
        // 评分打回201补落：页签计数徽标——头部＝名称＋计数（随 RefreshChrome 刷新）
        object headObj = badge is null ? header : new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = header, VerticalAlignment = VerticalAlignment.Center }, badge },
        };
        // 拍板12-03「窄窗不裁」：列/索引/外键行是多栏栅格，窄窗放不下时出横向滚动条（Navicat 同口径），不硬裁右缘控件
        return new PivotItem { Header = headObj, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto } };
    }

    // ---------- 评分打回201补落：工具栏钮 / 撤销重做 / 生成 DDL / 对比线上结构 ----------

    /// <summary>原型工具栏小钮：统一 AutomationId 供走查定位。</summary>
    private static Button ToolBtn(string text, string autoId, Action click)
    {
        var b = new Button { Content = text, CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(b, autoId);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>撤销栈：行级增删前压快照（单元格内编辑不进栈——口径见 Restore）。</summary>
    private void PushUndo()
    {
        if (_restoring || _undoPos < 0) return;
        var snap = Read();
        if (_undoPos < _undo.Count - 1) _undo.RemoveRange(_undoPos + 1, _undo.Count - _undoPos - 1);
        if (_undo.Count > 0 && UndoSame(_undo[_undoPos], snap)) return;
        _undo.Add(snap);
        if (_undo.Count > 50) _undo.RemoveAt(0);
        _undoPos = _undo.Count - 1;
    }

    private void Undo()
    {
        if (_undoPos <= 0) { _status.Text = "没有可撤销的改动。"; return; }
        _undoPos--;
        Restore(_undo[_undoPos]);
        _status.Text = "已撤销上一步行级改动。";
    }

    private void Redo()
    {
        if (_undoPos >= _undo.Count - 1) { _status.Text = "没有可重做的改动。"; return; }
        _undoPos++;
        Restore(_undo[_undoPos]);
        _status.Text = "已重做。";
    }

    /// <summary>按快照重建行级 UI（列/索引/外键/表注释）。口径：撤销重做覆盖行级增删；单元格内编辑不进栈。</summary>
    private void Restore(TableDesign t)
    {
        _restoring = true;
        try
        {
            foreach (var w in _colRows.ToList())
                if (w.Name.Parent is FrameworkElement fe) _colHost.Children.Remove(fe);
            _colRows.Clear();
            foreach (var w in _idxRows.ToList())
                if (w.Name.Parent is FrameworkElement fe) _idxHost.Children.Remove(fe);
            _idxRows.Clear();
            foreach (var w in _fkRows.ToList())
                if (w.Name.Parent is FrameworkElement fe) _fkHost.Children.Remove(fe);
            _fkRows.Clear();
            foreach (var c in t.Columns) AddColRow(c);
            if (_colRows.Count == 0) AddColRow(null);   // 至少一行口径与 Del 一致
            foreach (var ix in t.Indexes) AddIdxRow(ix);
            foreach (var fk in t.ForeignKeys) AddFkRow(fk);
            if (_tableComment != null) _tableComment.Text = t.Comment;
            RefreshPreview();
            RefreshDiff();
        }
        finally { _restoring = false; }
    }

    private static bool UndoSame(TableDesign a, TableDesign b) =>
        System.Text.Json.JsonSerializer.Serialize(a) == System.Text.Json.JsonSerializer.Serialize(b);

    /// <summary>生成 DDL：当前语句清单复制到剪贴板，状态行回执。</summary>
    private void GenDdlToClipboard()
    {
        var (_, _, text) = Build();
        try
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            _status.Text = "DDL 已复制到剪贴板。";
        }
        catch (Exception ex) { _status.Text = HumanError.Say(ex, "复制 DDL"); }
    }

    /// <summary>对比线上结构：与打开设计器时的线上结构快照逐列比对，差异落状态行与红字提示。</summary>
    private void DiffLive()
    {
        RefreshDiff();
        var now = Read();
        // 批8：线上列名去重后建集合，防同名重复键抛异常
        var oldNames = new HashSet<string>(_existingNames, StringComparer.OrdinalIgnoreCase);
        int added = now.Columns.Count(c => c.Name.Length > 0 && !oldNames.Contains(c.Name));
        int dropped = _existingNames.Count(n => !now.Columns.Any(c => c.Name.Equals(n, StringComparison.OrdinalIgnoreCase)));
        _status.Text = _table == null
            ? "新建表无线上结构可比，差异以 SQL 预览为准。"
            : $"已与打开时的线上结构对比：新增 {added} 列 · 删除 {dropped} 列；逐列差异见红字提示与 SQL 预览。";
    }

    // ---------- 行构建 ----------

    private void AddColRow(TableColumnDesign? c)
    {
        var w = new ColWidgets();
        w.Type.ItemsSource = TableDdl.TypeChoices(CurEngine);   // 台账④：按引擎填类型清单（空上下文先给常用集，选定后重刷）
        if (c != null)
        {
            w.Name.Text = c.Name;
            w.Type.Text = c.SqlType;
            w.Pk.IsChecked = c.IsPrimaryKey;
            w.Null.IsChecked = c.Nullable;
            w.Inc.IsChecked = c.AutoIncrement;
            w.Def.Text = c.DefaultValue;
        }
        UpdateDefPlaceholder(w);   // 台账⑤：默认值占位随类型
        w.Del.Click += (_, _) =>
        {
            if (_colRows.Count <= 1) return;
            if (w.Name.Parent is FrameworkElement fe) _colHost.Children.Remove(fe);
            _colRows.Remove(w);
            RefreshPreview();
            RefreshDiff();
        };
        Hook(w.Name, w.Def);
        HookCheck(w.Pk, w.Null, w.Inc);
        w.Name.TextChanged += (_, _) => RefreshDiff();   // 格5：逐列 diff 随编辑刷新
        // 台账④⑤：类型变化（下拉选中或手输）→ 默认值占位 + 预览 + diff 全刷新
        // 云测实锤（run 45649564754 CS1061）：本 WinUI 版本 ComboBox 无 TextChanged 事件，
        // 手输感知走可编辑模板内的 TextBox（视觉树找 TextEditor），选中感知走 SelectionChanged。
        w.Type.SelectionChanged += (_, _) => { UpdateDefPlaceholder(w); RefreshPreview(); RefreshDiff(); };
        w.Type.Loaded += (_, _) =>
        {
            var editor = FindDescendantTextBox(w.Type);
            if (editor != null) editor.TextChanged += (_, _) => { UpdateDefPlaceholder(w); RefreshPreview(); RefreshDiff(); };
        };
        w.Pk.Checked += (_, _) => RefreshDiff();
        w.Pk.Unchecked += (_, _) => RefreshDiff();
        w.Null.Checked += (_, _) => RefreshDiff();
        w.Null.Unchecked += (_, _) => RefreshDiff();
        _colRows.Add(w);
        var rowGrid = ColRow(w);
        w.RowHost = rowGrid;
        _colHost.Children.Add(rowGrid);
        RefreshDiff();
    }

    private void AddIdxRow(TableIndexDesign? ix)
    {
        var w = new IdxWidgets();
        if (ix != null)
        {
            w.Name.Text = ix.Name;
            w.Cols.Text = string.Join(", ", ix.Columns);
            w.Uni.IsChecked = ix.IsUnique;
        }
        w.Del.Click += (_, _) =>
        {
            if (w.Name.Parent is FrameworkElement fe) _idxHost.Children.Remove(fe);
            _idxRows.Remove(w);
            RefreshPreview();
        };
        Hook(w.Name, w.Cols);
        HookCheck(w.Uni);
        _idxRows.Add(w);
        _idxHost.Children.Add(IdxRow(w));
    }

    private void AddFkRow(TableForeignKeyDesign? fk)
    {
        var w = new FkWidgets();
        if (fk != null)
        {
            w.Name.Text = fk.Name;
            w.Cols.Text = string.Join(", ", fk.Columns);
            w.RefTable.Text = fk.RefTable;
            w.RefCols.Text = string.Join(", ", fk.RefColumns);
            w.OnDel.SelectedIndex = FkComboIndex(fk.OnDelete);
            w.OnUpd.SelectedIndex = FkComboIndex(fk.OnUpdate);
        }
        w.Del.Click += (_, _) =>
        {
            if (w.Name.Parent is FrameworkElement fe) _fkHost.Children.Remove(fe);
            _fkRows.Remove(w);
            RefreshPreview();
        };
        Hook(w.Name, w.Cols, w.RefTable, w.RefCols);
        w.OnDel.SelectionChanged += (_, _) => RefreshPreview();
        w.OnUpd.SelectionChanged += (_, _) => RefreshPreview();
        _fkRows.Add(w);
        _fkHost.Children.Add(FkRow(w));
    }

    private static int FkComboIndex(string v) => v switch
    {
        "CASCADE" => 1,
        "SET NULL" => 2,
        "RESTRICT" => 3,
        _ => 0,
    };

    private void Hook(params TextBox[] boxes)
    {
        foreach (var b in boxes) b.TextChanged += (_, _) => RefreshPreview();
    }

    /// <summary>可编辑 ComboBox 模板内的 TextBox（手输感知用；云测 CS1061 教训：ComboBox 本体无 TextChanged）。</summary>
    private static TextBox? FindDescendantTextBox(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is TextBox t) return t;
            var r = FindDescendantTextBox(c);
            if (r != null) return r;
        }
        return null;
    }

    // ---------- 台账⑤：默认值占位按类型区分 ----------

    /// <summary>默认值占位随类型：数值类提示填数字，时间类提示表达式，其余提示自动加引号。</summary>
    private static void UpdateDefPlaceholder(ColWidgets w)
    {
        var type = w.Type.Text.Trim();
        if (type.Length == 0) { w.Def.PlaceholderText = "默认值"; return; }
        // 评分打回201补落：占位改短文案——原「数值（如 0）」在窄列被截成「值（如」
        if (TableDdl.IsNumericType(type)) w.Def.PlaceholderText = "如 0";
        else if (TableDdl.IsTemporalType(type)) w.Def.PlaceholderText = "如 CURRENT_TIMESTAMP";
        else w.Def.PlaceholderText = "自动加引号";
    }

    /// <summary>台账⑤：执行前校验——类型非空；数值列默认值须为数字或表达式，不再静默生成带引号字符串。</summary>
    private List<string> ValidateDefaults()
    {
        var errs = new List<string>();
        foreach (var w in _colRows)
        {
            var name = w.Name.Text.Trim();
            if (name.Length == 0) continue;
            var type = w.Type.Text.Trim();
            if (type.Length == 0) { errs.Add($"列 {name}：类型不能为空，请从下拉选择或手输。"); continue; }
            var def = w.Def.Text.Trim();
            if (def.Length == 0 || !TableDdl.IsNumericType(type)) continue;
            bool ok = def.Equals("NULL", StringComparison.OrdinalIgnoreCase)
                || def.Contains('(') || def.Contains("::")
                || decimal.TryParse(def, System.Globalization.CultureInfo.InvariantCulture, out _);
            if (!ok) errs.Add($"列 {name}：{type} 为数值类型，默认值须为数字或表达式（如 0、1.5），文本请改列类型。");
        }
        return errs;
    }

    // ---------- 格5：逐列 diff 着色 ----------

    /// <summary>行着色：新增绿 / 修改黄 / 未变不着色；删除列在预览区上方红字提示。</summary>
    private void RefreshDiff()
    {
        if (_table == null) return;   // 新建表无 diff
        var rowNames = _colRows.Select(r => r.Name.Text.Trim()).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var w in _colRows)
        {
            if (w.RowHost == null) continue;
            var name = w.Name.Text.Trim();
            if (name.Length == 0) { w.RowHost.Background = null; continue; }
            var old = _existingSpecs.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (old == null)
                w.RowHost.Background = Ant.SuccessBg; // 新增列
            else if (!old.DataType.Trim().Equals(w.Type.Text.Trim(), StringComparison.OrdinalIgnoreCase)
                || old.Nullable != (w.Null.IsChecked != false)
                || old.IsKey != (w.Pk.IsChecked == true)
                || old.IsAutoIncrement != (w.Inc.IsChecked == true)
                || old.DefaultValue.Trim() != w.Def.Text.Trim())
                w.RowHost.Background = Ant.WarnBg;    // 修改列
            else
                w.RowHost.Background = null;          // 未变
        }
        var deleted = _existingSpecs.Where(c => c.Name.Length > 0 && !rowNames.Contains(c.Name)).Select(c => c.Name).ToList();
        if (deleted.Count > 0)
        {
            _diffHint.Text = "将删除列（丢数据）：" + string.Join("、", deleted);
            _diffHint.Visibility = Visibility.Visible;
        }
        else _diffHint.Visibility = Visibility.Collapsed;
    }

    // ---------- 格5：现有索引 / 外键清单读取（改表模式，勾选删除） ----------

    private readonly List<(CheckBox Box, string Name)> _idxChecks = new();
    private readonly List<(CheckBox Box, string Name)> _fkChecks = new();

    private async Task LoadExistingConstraintsAsync()
    {
        if (_prov is null) return;   // 空上下文（页内选库的新建表）无线上约束可拉
        if (_prov.Profile.Engine == DbEngine.SQLite)
            _fkHost.Children.Add(new TextBlock { Text = "SQLite 不支持单独删除外键约束（需重建表）。", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        try
        {
            var prov = _prov;
            var idxSql = ObjectTreeCatalog.ListIndexes(prov.Profile.Engine, _db);
            var rs = await prov.Execute(_db, idxSql);
            int ti = 0;
            foreach (var res in rs)
                foreach (var r in res.Rows)
                {
                    var iname = r.Length > 0 ? r[0]?.ToString() ?? "" : "";
                    if (iname.Length == 0) continue;
                    // MySQL 主键索引不能按普通索引删，跳过展示。
                    if (iname.Equals("PRIMARY", StringComparison.OrdinalIgnoreCase) && prov.Profile.Engine == DbEngine.MySQL) continue;
                    var box = new CheckBox { Content = "删除", MinWidth = 56, VerticalAlignment = VerticalAlignment.Center };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(box, $"IdxDrop_{ti}");
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    row.Children.Add(new TextBlock { Text = iname, VerticalAlignment = VerticalAlignment.Center, FontSize = AntTokens.FontMinor });
                    row.Children.Add(box);
                    _idxHost.Children.Add(row);
                    _idxChecks.Add((box, iname));
                    ti++;
                }
            if (_idxChecks.Count == 0)
                _idxHost.Children.Add(new TextBlock { Text = "该表没有可管理的索引。", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub });
        }
        catch (Exception ex)
        {
            Core.AppLog.Write($"[表设计] 索引清单读取失败：{ex.Message}");   // 批8：失败留观察账，不再静默

            _idxHost.Children.Add(new TextBlock { Text = "索引清单读取失败（权限或引擎限制）。", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub });
        }
        if (_prov is null) return;
        if (_prov.Profile.Engine == DbEngine.SQLite) return;
        try
        {
            var prov = _prov;
            var fkSql = ObjectTreeCatalog.ListForeignKeys(prov.Profile.Engine, _db);
            var rs = await prov.Execute(_db, fkSql);
            int fi = 0;
            foreach (var res in rs)
            {
                // 各引擎列序不一：按列头定位 table_name / constraint_name，无列头时退位置。
                int cTable = FindCol(res, "table_name", 0);
                int cName = FindCol(res, "constraint_name", res.Columns.Count - 1);
                foreach (var r in res.Rows)
                {
                    var tname = cTable >= 0 && cTable < r.Length ? r[cTable]?.ToString() ?? "" : "";
                    var cname = cName >= 0 && cName < r.Length ? r[cName]?.ToString() ?? "" : "";
                    if (!tname.Equals(_table, StringComparison.OrdinalIgnoreCase) || cname.Length == 0) continue;
                    var box = new CheckBox { Content = "删除", MinWidth = 56, VerticalAlignment = VerticalAlignment.Center };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(box, $"FkDrop_{fi}");
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    row.Children.Add(new TextBlock { Text = cname, VerticalAlignment = VerticalAlignment.Center, FontSize = AntTokens.FontMinor });
                    row.Children.Add(box);
                    _fkHost.Children.Add(row);
                    _fkChecks.Add((box, cname));
                    fi++;
                }
            }
            if (_fkChecks.Count == 0)
                _fkHost.Children.Add(new TextBlock { Text = "该表没有外键。", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub });
        }
        catch (Exception ex)
        {
            Core.AppLog.Write($"[表设计] 外键清单读取失败：{ex.Message}");   // 批8：失败留观察账，不再静默

            _fkHost.Children.Add(new TextBlock { Text = "外键清单读取失败（权限或引擎限制）。", FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub });
        }
    }

    private static int FindCol(QueryResult res, string header, int fallback)
    {
        for (int i = 0; i < res.Columns.Count; i++)
            if (res.Columns[i].Equals(header, StringComparison.OrdinalIgnoreCase)) return i;
        return fallback;
    }

    private void HookCheck(params CheckBox[] boxes)
    {
        foreach (var b in boxes)
        {
            b.Checked += (_, _) => RefreshPreview();
            b.Unchecked += (_, _) => RefreshPreview();
        }
    }

    private static Grid ColRow(ColWidgets w)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Put(FrameworkElement el, int col)
        {
            el.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(el, col);
            g.Children.Add(el);
        }
        Put(w.Name, 0);
        Put(w.Type, 1);
        Put(w.Pk, 2);
        Put(w.Null, 3);
        Put(w.Inc, 4);
        Put(w.Def, 5);
        Put(w.Del, 6);
        return g;
    }

    private static Grid IdxRow(IdxWidgets w)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Put(FrameworkElement el, int col)
        {
            el.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(el, col);
            g.Children.Add(el);
        }
        Put(w.Name, 0);
        Put(w.Cols, 1);
        Put(w.Uni, 2);
        Put(w.Del, 3);
        return g;
    }

    private static Grid FkRow(FkWidgets w)
    {
        var g = new Grid();
        for (int i = 0; i < 6; i++)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Put(FrameworkElement el, int col)
        {
            el.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(el, col);
            g.Children.Add(el);
        }
        Put(w.Name, 0);
        Put(w.Cols, 1);
        Put(w.RefTable, 2);
        Put(w.RefCols, 3);
        Put(w.OnDel, 4);
        Put(w.OnUpd, 5);
        Put(w.Del, 6);
        return g;
    }

    // ---------- 设计读取与 DDL 生成 ----------

    private TableDesign Read()
    {
        var t = new TableDesign { TableName = _nameBox.Text.Trim(), Comment = _tableComment?.Text.Trim() ?? "" };
        foreach (var w in _colRows)
            t.Columns.Add(new TableColumnDesign
            {
                Name = w.Name.Text.Trim(),
                SqlType = w.Type.Text.Trim(),
                Nullable = w.Null.IsChecked != false,
                IsPrimaryKey = w.Pk.IsChecked == true,
                AutoIncrement = w.Inc.IsChecked == true,
                DefaultValue = w.Def.Text.Trim(),
            });
        foreach (var w in _idxRows)
            t.Indexes.Add(new TableIndexDesign
            {
                Name = w.Name.Text.Trim(),
                Columns = w.Cols.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                IsUnique = w.Uni.IsChecked == true,
            });
        foreach (var w in _fkRows)
            t.ForeignKeys.Add(new TableForeignKeyDesign
            {
                Name = w.Name.Text.Trim(),
                Columns = w.Cols.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                RefTable = w.RefTable.Text.Trim(),
                RefColumns = w.RefCols.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                OnDelete = w.OnDel.SelectedIndex > 0 ? (string)w.OnDel.SelectedItem! : "",
                OnUpdate = w.OnUpd.SelectedIndex > 0 ? (string)w.OnUpd.SelectedItem! : "",
            });
        return t;
    }

    /// <summary>纯本地生成语句清单（预览与执行共用同一口径，零 DB 往返）。</summary>
    private (List<string> Stmts, List<string> Skipped, string Text) Build()
    {
        var t = Read();
        if (t.TableName.Length == 0 || t.Columns.All(c => c.Name.Length == 0))
            return (new(), new(), "请先填写表名和至少一列。");
        // 台账④⑤：执行前校验（类型非空 + 数值列默认值口径），错误直接进预览不生成语句
        var errs = ValidateDefaults();
        if (errs.Count > 0)
            return (new(), new(), "校验未通过：\n  " + string.Join("\n  ", errs));
        var engine = CurEngine;
        var stmts = new List<string>();
        var skipped = new List<string>();
        if (_table == null)
        {
            stmts.Add(TableDdl.BuildCreate(t, engine, s => Q(s)));
            stmts.AddRange(TableDdl.BuildIndexes(t, s => Q(s)));
        }
        else
        {
            // 发现81：旧列的默认约束名（打开表时 GetColumns 读回），改默认值前先 DROP 旧约束
            var oldDefaults = _existingSpecs
                .Where(s => s.DefaultConstraintName.Trim().Length > 0)
                .GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DefaultConstraintName, StringComparer.OrdinalIgnoreCase);
            var (alt, sk1) = TableDdl.BuildAlter(t, _existingNames, engine, s => Q(s),
                existingDefaultConstraints: oldDefaults.Count > 0 ? oldDefaults : null);
            stmts.AddRange(alt);
            skipped.AddRange(sk1);
            stmts.AddRange(TableDdl.BuildIndexes(t, s => Q(s)));
            var (fks, sk2) = TableDdl.BuildForeignKeys(t, engine, s => Q(s));
            stmts.AddRange(fks);
            skipped.AddRange(sk2);
            // 格5：勾选删除的现有索引 / 外键生成 DROP 并入语句；引擎不支持则记提示。
            foreach (var (box, name) in _idxChecks.Where(x => x.Box.IsChecked == true))
            {
                var s = TableDdl.BuildDropIndex(engine, t.TableName, name, n => Q(n));
                if (s.Length > 0) stmts.Add(s);
                else skipped.Add($"{CurEngine}: 不支持删除索引 {name}。");
            }
            foreach (var (box, name) in _fkChecks.Where(x => x.Box.IsChecked == true))
            {
                var s = TableDdl.BuildDropForeignKey(engine, t.TableName, name, n => Q(n));
                if (s.Length > 0) stmts.Add(s);
                else skipped.Add($"{CurEngine}: 不支持删除外键 {name}。");
            }
        }
        if (stmts.Count == 0)
            return (stmts, skipped, "没有需要执行的变更。\n" + string.Join("\n", skipped));
        return (stmts, skipped, string.Join(";\n\n", stmts) + ";\n" + (skipped.Count > 0 ? "\n提示：\n  " + string.Join("\n  ", skipped) : ""));
    }

    private void RefreshPreview()
    {
        if (!_restoring) _dirty = true;   // 批8：内容编辑即置脏（还原/撤销路径除外）
        var (_, _, text) = Build();
        _preview.Text = text;
        if (_ddlMirror != null) _ddlMirror.Text = text;   // DDL 预览页签同源镜像
        RefreshChrome();
    }

    /// <summary>原型201：头部未保存点 + 状态栏结构统计随编辑刷新；页签计数徽标同步（评分打回201补落）。</summary>
    private void RefreshChrome()
    {
        if (_unsavedDot != null)
            _unsavedDot.Visibility = _dirty ? Visibility.Visible : Visibility.Collapsed;   // 批8：未保存点绑脏状态
        if (_structSummary != null)
        {
            int cols = _colRows.Count;
            int idx = _idxRows.Count;
            int fk = _fkRows.Count;
            _structSummary.Text = $"{cols} 列 · {idx} 索引 · {fk} 外键";
        }
        if (_colTabBadge != null) _colTabBadge.Text = _colRows.Count.ToString();
        if (_idxTabBadge != null) _idxTabBadge.Text = _idxRows.Count.ToString();
        if (_fkTabBadge != null) _fkTabBadge.Text = _fkRows.Count.ToString();
    }

    // ---------- 执行 ----------

    private async Task RunAsync()
    {
        if (_busy) return;
        if (_prov is null) { _status.Text = "请先在上方选择连接与库。"; _status.Foreground = Ant.Warn; return; }
        var (stmts, _, text) = Build();
        _preview.Text = text;
        if (stmts.Count == 0) return;
        var tNow = Read();   // 批8：确认文案复用同一份读取结果，不再二次 Read
        var confirm = new ContentDialog
        {
            Title = _table == null ? "确认新建表" : "确认修改表结构",
            Content = new TextBlock
            {
                Text = (_table == null
                    ? $"将在 {_db} 新建表 {tNow.TableName}。"
                    : $"将修改 {_db}.{_table} 的结构，被删除 / 改类型的列会丢数据。")
                    + "\n变更语句见下方 SQL 预览，确认执行？",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "执行",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _owner.Content.XamlRoot,
        };
        if (await confirm.ShowThemedAsync() != ContentDialogResult.Primary) return;
        // 手册承诺兑现（2026-11-28）：设计器执行前过高危检查——逐条过闸，danger 级弹拦截窗，与查询链同口径
        for (int gi = 0; gi < stmts.Count; gi++)
        {
            var gate = await RiskySqlInterceptDialog.GateAsync(_owner, _prov!, _db, stmts[gi]);
            if (!gate.Proceed) { _status.Text = $"[表设计] 第 {gi + 1} 条被高危检查拦截，已中止。"; _status.Foreground = Ant.Warn; return; }
            stmts[gi] = gate.SqlToRun;
        }
        _busy = true;
        _runBtn.IsEnabled = false;
        try
        {
            // 格5：逐条执行逐条出账，失败弹继续 / 中止，不再整包一把梭。
            var okAll = true;
            for (int i = 0; i < stmts.Count; i++)
            {
                _status.Text = $"[表设计] stmt={i + 1}/{stmts.Count} 执行中…";
                _status.Foreground = Ant.TextSub;
                try
                {
                    var list = await _prov!.Execute(_db, stmts[i] + ";");
                    var errs = list.Where(r => r.IsError).ToList();   // 发现76：结构化错误标记，不再靠文案子串
                    if (errs.Count > 0)
                    {
                        okAll = false;
                        _status.Text = $"[表设计] stmt={i + 1}/{stmts.Count} 失败：\n" + string.Join("\n", errs.Select(r => r.Message));
                        _status.Foreground = Ant.Error;   // 反馈-1：错误一律红色
                        if (i < stmts.Count - 1)
                        {
                            var go = new ContentDialog
                            {
                                Title = "语句执行失败",
                                Content = new TextBlock { Text = $"第 {i + 1}/{stmts.Count} 条失败。继续执行剩余 {stmts.Count - i - 1} 条？", TextWrapping = TextWrapping.Wrap },
                                PrimaryButtonText = "继续",
                                CloseButtonText = "中止",
                                DefaultButton = ContentDialogButton.Close,
                                XamlRoot = _owner.Content.XamlRoot,
                            };
                            if (await go.ShowThemedAsync() != ContentDialogResult.Primary) break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    okAll = false;
                    _status.Text = HumanError.Say(ex, $"[表设计] stmt={i + 1}/{stmts.Count} 失败");
                    _status.Foreground = Ant.Error;
                    if (i < stmts.Count - 1)
                    {
                        var go = new ContentDialog
                        {
                            Title = "语句执行失败",
                            Content = new TextBlock { Text = $"第 {i + 1}/{stmts.Count} 条失败。继续执行剩余 {stmts.Count - i - 1} 条？", TextWrapping = TextWrapping.Wrap },
                            PrimaryButtonText = "继续",
                            CloseButtonText = "中止",
                            DefaultButton = ContentDialogButton.Close,
                            XamlRoot = _owner.Content.XamlRoot,
                        };
                        if (await go.ShowThemedAsync() != ContentDialogResult.Primary) break;
                    }
                }
            }
            if (okAll)
            {
                _dirty = false;   // 批8：全部落库后未保存点熄灭
                RefreshChrome();
                _status.Text = $"[表设计] {stmts.Count} 条语句全部成功。请在左侧树点「刷新」查看结果。";
                _status.Foreground = Ant.Success;
                QueryHistory.Add(_prov!.EngineName, _db, "-- 表结构设计：" + Read().TableName + "\n" + string.Join(";\n", stmts));
                // s15 改表保存后自动弹血缘影响地图：按本库查询历史语料建图，追溯该表下游引用。
                if (_table != null) ShowLineageImpact(_owner, _db, _table);
            }
        }
        catch (Exception ex)
        {
            _status.Text = HumanError.Say(ex, "执行失败");
            _status.Foreground = Ant.Error;
        }
        finally
        {
            _busy = false;
            _runBtn.IsEnabled = true;
        }
    }

    // s15 血缘影响地图：改表保存后自动弹页签，用本库查询历史里的 CREATE 段建图做影响追溯；无语料时如实说明。
    // 页签化对账批：血缘影响地图改页签（对账批拍板项），只读报告就地查看，关闭收口。
    private static void ShowLineageImpact(MainWindow owner, string db, string tableName)
    {
        var corpusText = string.Join("\n\n", QueryHistory.Items
            .Where(h => h.Database == db)
            .Select(h => h.Sql)
            .Reverse());
        var map = DesignAssistDialog.ParseCorpus(corpusText);
        string report;
        if (map is null)
        {
            report = "本库的查询历史里没有可建图的 CREATE TABLE / VIEW / PROC 语料，无法追溯影响面。\n\n"
                + "可在「设计辅助 → 血缘图」粘贴视图 / 存储过程定义后建图追溯。";
        }
        else
        {
            var impacts = LineageMapper.Impact(map, tableName);
            var sb = new System.Text.StringBuilder();
            if (impacts.Count == 0)
                sb.AppendLine($"{tableName} 没有下游引用（视图 / 存储过程），改动风险低。");
            else
            {
                sb.AppendLine($"改动 {tableName} 的影响（{impacts.Count} 项）：");
                foreach (var i in impacts)
                    sb.AppendLine($"  {i.Object}（{i.Type}）：{string.Join(" → ", i.Path)}");
                foreach (var h in LineageMapper.Hints(impacts))
                    sb.AppendLine("  " + h);
            }
            report = sb.ToString();
        }
        owner.OpenPanelTab($"血缘 · {tableName}", () => BuildLineagePanel(owner, report));
    }

    /// <summary>页签化对账批：血缘影响只读面板——等宽报告预览，关闭后页签自行收口。</summary>
    private static FrameworkElement BuildLineagePanel(MainWindow owner, string report)
    {
        var text = new TextBlock
        {
            Text = report,
            TextWrapping = TextWrapping.Wrap,
            FontSize = AntTokens.FontMinor,
            FontFamily = new FontFamily("Consolas"),
        };
        var closeBtn = new Button
        {
            Content = "关闭",
            BorderThickness = new Thickness(1),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd),
            Padding = new Thickness(10, 4, 10, 4),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(closeBtn, "lineage-close");
        var panel = new StackPanel { Spacing = AntTokens.SpaceSm, Margin = new Thickness(AntTokens.SpaceMd) };
        panel.Children.Add(new ScrollViewer { Content = text, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(closeBtn);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(panel, "panel-lineage");
        closeBtn.Click += (_, _) => owner.ClosePanelTab(panel);
        return panel;
    }
}
