using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TaoDBM.Core;
using TaoDBM.Core.Streaming;

namespace TaoDBM.UI;

/// <summary>把 QueryResult 渲染成表格（纯代码构建，Ant 风格表头）。</summary>
public static class GridBuilder
{
    /// <summary>P0 网格就地编辑（2026-11-25 老板令「用产品思维优化」）：onCellEdit(rowIdx, colIdx, cell) 供双击单元格原地改；
    /// onEditRow/onDeleteRow 供右键菜单弹窗编辑/删除（单击不再弹窗后，弹窗全口径从右键进）。</summary>
    public static FrameworkElement Build(QueryResult r, Action<int>? onRowTap = null, string? sourceSql = null, string? engine = null,
        Dictionary<string, double>? colWidths = null, string? widthKey = null, MainWindow? owner = null, NodeInfo? info = null,
        Action<int, int, Border>? onCellEdit = null, Action<int>? onEditRow = null, Action<int>? onDeleteRow = null,
        Action<int, int>? onSetCellNull = null)
    {
        // 批次F：宽表懒加载结果（列数超虚拟阈值）走等宽占位网格，横向滚动增量拉列
        // P0 就地编辑未接：懒加载宽表列未物化，保持只读（后续批次再接）
        if (r is LazyQueryResult lz && lz.Store.TotalColumns > 64)
            return LazyWideGrid.Build(lz, onRowTap, sourceSql, engine);

        if (r.Columns.Count == 0)
        {
            string msg = r.Affected >= 0
                ? $"{(r.Message.Length > 0 ? r.Message + "　" : "")}执行成功，影响 {r.Affected} 行 · {r.Elapsed.TotalMilliseconds:N0} ms"
                : (r.Message.Length > 0 ? r.Message : "执行成功，无结果集。");
            var ok = new TextBlock
            {
                Text = msg,
                Margin = new Thickness(16, 12, 16, 12),
                Foreground = Ant.Success,
                FontSize = AntTokens.FontMinor,
            };
            return new Border { Child = ok, Background = Ant.AltRow, CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusLg), Margin = new Thickness(4, 8, 4, 8) };
        }

        if (r.Rows.Count > VirtualThreshold)
        {
            // 虚拟滚动（2026-11-20 夜批②）：大数据量窗口化渲染，万行级不卡；列宽规则与普通渲染一致
            return VirtualizedResultGrid.Build(r, onRowTap, sourceSql, engine, owner, info, onCellEdit, onEditRow, onDeleteRow, onSetCellNull);
        }

        // 整改二批 #03（2026-11-23）：表头点击循环排序（内存序，不回库）＋表头冻结（滚动时钉在视口顶部）
        // 整改二批格9（2026-11-23）：列宽拖拽可调——用户宽度优先，无记录回退自动宽公式
        var grid = new Grid { RowSpacing = 0 };
        int nCols = Math.Min(r.Columns.Count, 64);
        string WKey(int i) => $"{widthKey ?? sourceSql ?? ""}|{r.Columns[i]}";
        double[] widths = new double[nCols];
        for (int i = 0; i < nCols; i++)
        {
            widths[i] = colWidths != null && colWidths.TryGetValue(WKey(i), out double uw) ? uw : AutoWidth(r.Columns[i]);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[i]) });
        }

        int sortCol = -1, sortMode = ResultGridOps.SortOriginal;
        var order = Enumerable.Range(0, r.Rows.Count).ToArray();
        var rowsHost = new StackPanel { Orientation = Orientation.Vertical };
        // 批3 键盘操作批：宿主滚动器先建，键盘导航器随行物化逐格挂接
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var keyNav = new GridKeyNav(rowsHost, scroll, r.Rows.Count, null, nCols, onCellEdit);

        // 表头（含排序指示与点击循环）
        var header = new Grid { Background = Ant.HeadBg };
        var headerTt = new TranslateTransform();
        header.RenderTransform = headerTt;
        var arrows = new TextBlock[nCols];
        for (int i = 0; i < nCols; i++)
            header.ColumnDefinitions.Add(ColDef(r, i, widths[i]));
        for (int i = 0; i < nCols; i++)
        {
            var arrow = new TextBlock { Foreground = Ant.Primary, FontSize = AntTokens.FontCaption, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            arrows[i] = arrow;
            var headPanel = new StackPanel { Orientation = Orientation.Horizontal };
            headPanel.Children.Add(new TextBlock
            {
                Text = r.Columns[i],
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Ant.Text,
                Margin = new Thickness(10, 8, 0, 8),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            headPanel.Children.Add(arrow);
            // 格9：表头右缘 6px 拖拽分隔条（Pointer 捕获拖拽，双击恢复自动宽；与 Tapped 排序互不触发）
            var cellHost = new Grid();
            cellHost.Children.Add(headPanel);
            // WinUI 3 Border 为 sealed 且无公开光标 API，悬停光标特性无走查依赖，撤除保零警硬门禁
            var splitter = new Border
            {
                Width = 6,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(splitter, $"ColSplitter_{r.Columns[i]}");
            cellHost.Children.Add(splitter);
            var cell = new Border { Child = cellHost, BorderBrush = Ant.Border, BorderThickness = new Thickness(0, 0, 1, 1), Background = Ant.HeadBg };
            AttachSplitter(splitter, i, r, grid, header, rowsHost, widths, colWidths, WKey);
            ResultGridMenu.Attach(cell, r, i, sourceSql, engine, null, owner, info);   // 列头右键 → 分析/钉住；三-10 设计助手入口
            int colIdx = i;
            cell.Tapped += (_, _) => CycleSort(colIdx);
            Grid.SetColumn(cell, i);
            header.Children.Add(cell);
        }
        Grid.SetRow(header, grid.RowDefinitions.Count);
        Grid.SetColumnSpan(header, nCols);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(header);
        Canvas.SetZIndex(header, 10);   // 冻结：数据行从表头下滚过

        // 数据行（排序后按显示序物化；小结果集直渲染，虚拟阈值之上走 VirtualizedResultGrid）
        Grid.SetRow(rowsHost, grid.RowDefinitions.Count);
        Grid.SetColumnSpan(rowsHost, nCols);   // 修红 2026-11-22 同批：行宿主跨全列，避免被首列宽度裁切
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(rowsHost);

        void PopulateRows()
        {
            rowsHost.Children.Clear();
            keyNav.ClearCells();   // 批8：重渲（排序/翻页）前清格映射，旧 Border 引用不随页签生命周期累积
            int shown = Math.Min(r.Rows.Count, 1000);
            for (int d = 0; d < shown; d++)
                rowsHost.Children.Add(BuildRow(r, order[d], nCols, onRowTap, sourceSql: sourceSql, engine: engine, widths: widths, owner: owner, info: info,
                    onCellEdit: onCellEdit, onEditRow: onEditRow, onDeleteRow: onDeleteRow, onSetCellNull: onSetCellNull, keyNav: keyNav));
        }
        PopulateRows();

        void CycleSort(int colIdx)
        {
            if (sortCol != colIdx) { sortCol = colIdx; sortMode = ResultGridOps.SortAsc; }
            else if (sortMode == ResultGridOps.SortAsc) sortMode = ResultGridOps.SortDesc;
            else { sortCol = -1; sortMode = ResultGridOps.SortOriginal; }
            order = ResultGridOps.SortOrder(r.Rows, colIdx, sortMode);
            AppLog.Write($"[网格] 排序 col={r.Columns[colIdx]} mode={sortMode} rows={r.Rows.Count}");   // 走查 S22 实效断言锚点
            for (int i = 0; i < nCols; i++)
                arrows[i].Text = i == colIdx && sortMode != ResultGridOps.SortOriginal ? (sortMode == ResultGridOps.SortAsc ? "▲" : "▼") : "";
            PopulateRows();
        }

        var outer = new Grid();
        scroll.Content = grid;
        // 表头冻结：滚动时表头平移钉在视口左上角（内容随滚动上移 V，表头补回 +V 抵消），数据行从其下滚过
        scroll.ViewChanged += (s, e) =>
        {
            headerTt.X = scroll.HorizontalOffset;
            headerTt.Y = scroll.VerticalOffset;
        };
        outer.Children.Add(scroll);

        // 批8：原 Rows.Count>1000 截断提示块为死代码（>500 已走虚拟渲染进不去），删除
        if (r.Columns.Count > nCols)
        {
            // 批8：普通渲染列数硬截 64，超出列补提示（原静默不显示）
            var note = new TextBlock
            {
                Text = $"共 {r.Columns.Count} 列，界面渲染前 {nCols} 列（导出不受影响）。",
                Margin = new Thickness(12, 4, 4, 4),
                Foreground = Ant.TextSub,
                FontSize = AntTokens.FontMinor,
            };
            var sp = new StackPanel { Orientation = Orientation.Vertical };
            sp.Children.Add(scroll);
            sp.Children.Add(note);
            outer.Children.Clear();
            outer.Children.Add(sp);
        }
        return outer;
    }

    /// <summary>虚拟渲染的行数阈值：之上走窗口化虚拟滚动（万行级不卡）。</summary>
    public const int VirtualThreshold = 500;

    /// <summary>单行物化（普通渲染与虚拟渲染共用）：nCols 列单元格 + 隔行底色 + 可选行点选。
    /// fixedHeight 供虚拟渲染锁行高（位移映射需要统一行高）；null 保持原自适应高度。
    /// sourceSql/engine 非空时给单元格挂右键分析/钉住（批次E）；null 保持原状（浏览详情等只读场景）。
    /// 整改二批 #03：单元格一律挂右键菜单（复制该行/单元格/全部＋分析）；displayIdx 提供时按显示位次取隔行底色（排序后斑马纹不乱）。
    /// P0 就地编辑：onCellEdit 挂单元格双击；onEditRow/onDeleteRow 进右键菜单；onSetCellNull 供右键「置为 NULL」直提。</summary>
    public static Grid BuildRow(QueryResult r, int rowIdx, int nCols, Action<int>? onRowTap, double? fixedHeight = null,
        string? sourceSql = null, string? engine = null, int? displayIdx = null, double[]? widths = null, MainWindow? owner = null, NodeInfo? info = null,
        Action<int, int, Border>? onCellEdit = null, Action<int>? onEditRow = null, Action<int>? onDeleteRow = null,
        Action<int, int>? onSetCellNull = null, GridKeyNav? keyNav = null)
    {
        var row = r.Rows[rowIdx];
        var rowGrid = new Grid { Background = (displayIdx ?? rowIdx) % 2 == 1 ? Ant.AltRow : null };
        if (fixedHeight is double h) rowGrid.Height = h;
        for (int i = 0; i < nCols; i++)
            rowGrid.ColumnDefinitions.Add(ColDef(r, i, widths is null ? double.NaN : widths[i]));   // 修红 2026-11-22：行 Grid 补列定义；格9 沿用用户宽度
        for (int i = 0; i < nCols; i++)
        {
            string text = Exporter.DisplayFormat(i < row.Length ? row[i] : null);   // 格8：网格显示口径（NULL→(NULL)、大 BLOB 显体积）；CSV/INSERT 导出仍走 Format
            var tb = new TextBlock
            {
                Text = text,
                Margin = new Thickness(10, 6, 10, 6),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Ant.Text,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var cell = new Border { Child = tb, BorderBrush = Ant.Border, BorderThickness = new Thickness(0, 0, 1, 1) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(cell, $"GridCell_{rowIdx}_{i}");   // 走查取证（run517 定谳）：网格数据格 UIA 不可见（云437 实锤），补自动化定位供右键菜单/行编辑器实拍
            if (onCellEdit != null)
            {
                int ri = rowIdx, ci = i;
                cell.DoubleTapped += (_, e) => { e.Handled = true; onCellEdit(ri, ci, cell); };   // P0：双击原地改
            }
            keyNav?.AttachCell(cell, rowIdx, displayIdx ?? rowIdx, i);   // 批3：键盘导航逐格挂接（点选即选中）
            ResultGridMenu.Attach(cell, r, i, sourceSql, engine, rowIdx, owner, info, onEditRow, onDeleteRow, onCellEdit, onSetCellNull);   // #03：复制该行/单元格/全部 ＋ 分析/钉住；三-10 设计助手入口；P0 就地编辑/编辑该行（弹窗）/删除该行/置 NULL
            Grid.SetColumn(cell, i);
            rowGrid.Children.Add(cell);
        }
        if (onRowTap != null)
        {
            int idx = rowIdx;
            rowGrid.Tapped += (_, _) => onRowTap(idx);
        }
        return rowGrid;
    }

    /// <summary>列宽规则唯一出口：外层网格、表头、数据行共用，保证三处列宽一致；width 非 NaN 时用指定宽度（格9 用户宽度）。</summary>
    internal static ColumnDefinition ColDef(QueryResult r, int i, double width = double.NaN) =>
        new() { Width = new GridLength(double.IsNaN(width) ? AutoWidth(r.Columns[i]) : width) };

    /// <summary>自动宽公式（格9 回退口径）：按列样例长度估算，夹在 120-280。</summary>
    internal static double AutoWidth(string col) => Math.Clamp(80 + col.Length * 8, 120, 280);

    /// <summary>格9：列宽拖拽——PointerPressed 捕获拖拽改三处列宽（外层/表头/行），位移阈值 4px 与排序 Tapped 互不触发；
    /// 双击恢复自动宽并清除用户记录；拖拽结束记 AppLog [列宽]。</summary>
    private static void AttachSplitter(Border splitter, int i, QueryResult r, Grid outer, Grid header, StackPanel rowsHost,
        double[] widths, Dictionary<string, double>? colWidths, Func<int, string> wkey)
    {
        bool dragging = false;
        double startX = 0, startW = 0, moved = 0;

        // C② affordance：悬停高亮＋加宽（WinUI 3 Border 为 sealed 且无公开光标 API，↔光标撤除，与主分栏条同一套规范）
        splitter.PointerEntered += (_, _) =>
        {
            splitter.Width = 8;
            splitter.Background = Ant.Primary;
        };
        splitter.PointerExited += (_, _) =>
        {
            if (dragging) return;
            splitter.Width = 6;
            splitter.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        };

        void ApplyWidth(double w)
        {
            widths[i] = w;
            outer.ColumnDefinitions[i].Width = new GridLength(w);
            header.ColumnDefinitions[i].Width = new GridLength(w);
            foreach (var child in rowsHost.Children)
                if (child is Grid rowGrid && i < rowGrid.ColumnDefinitions.Count)
                    rowGrid.ColumnDefinitions[i].Width = new GridLength(w);
        }

        splitter.PointerPressed += (_, e) =>
        {
            dragging = true;
            moved = 0;
            startX = e.GetCurrentPoint(splitter).Position.X;
            startW = widths[i];
            splitter.CapturePointer(e.Pointer);
            e.Handled = true;   // 拦下指针，避免触发表头 Tapped 排序
        };
        splitter.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            double dx = e.GetCurrentPoint(splitter).Position.X - startX;
            moved = Math.Abs(dx);
            if (moved < 4) return;
            ApplyWidth(Math.Clamp(startW + dx, 60, 800));
            e.Handled = true;
        };
        splitter.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            splitter.ReleasePointerCapture(e.Pointer);
            splitter.Width = 6;
            splitter.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            if (moved >= 4)
            {
                if (colWidths != null) colWidths[wkey(i)] = widths[i];
                AppLog.Write($"[列宽] col={r.Columns[i]} width={widths[i]:F0}");   // 走查 S76 实效断言锚点
            }
            e.Handled = true;
        };
        splitter.DoubleTapped += (_, e) =>
        {
            ApplyWidth(AutoWidth(r.Columns[i]));
            colWidths?.Remove(wkey(i));
            AppLog.Write($"[列宽] col={r.Columns[i]} 自动");
            e.Handled = true;
        };
    }
}

/// <summary>批3 键盘操作批（2026-12-04 老板令「全部落码上云测」）：结果网格键盘导航——
/// 方向键移动、Tab/Shift+Tab 横移折行、Enter 下移、F2/打字进就地编辑、Ctrl+C 复制格文本、Ctrl+V 进编辑（编辑框内原生粘贴）；
/// 焦点格高亮 PrimaryBg，移开还原。自绘网格（Border 非控件）无原生焦点语义，导航状态全手记：
/// 焦点落在宿主 ScrollViewer 上，键事件统一 HandleKey 分发；修饰键状态在宿主 KeyDown/KeyUp 本地自记
///（云测 run399 定谳：本项目 WinAppSDK 2.6.5 无 InputKeyboardSource API）。</summary>
public sealed class GridKeyNav   // public：BuildRow 公开签名收 GridKeyNav 参数（run47336171303 CS0051 定谳），类可见性须不低于方法
{
    private readonly Panel _rowsHost;
    private readonly ScrollViewer _scroll;
    private readonly int _totalRows;
    private readonly double? _rowH;   // 虚拟渲染行高：越窗导航用位移滚动兜底；普通渲染 null
    private readonly int _nCols;
    private readonly Action<int, int, Border>? _onCellEdit;
    private readonly Dictionary<Border, (int Data, int Disp)> _cellRows = new();
    private int _row = -1, _col = -1;
    private Border? _cur;
    private Brush? _origBg;
    private bool _ctrlDown, _shiftDown;

    public GridKeyNav(Panel rowsHost, ScrollViewer scroll, int totalRows, double? rowH, int nCols, Action<int, int, Border>? onCellEdit)
    {
        _rowsHost = rowsHost;
        _scroll = scroll;
        _totalRows = totalRows;
        _rowH = rowH;
        _nCols = nCols;
        _onCellEdit = onCellEdit;
        _scroll.IsTabStop = true;   // Tab 可从 SQL 编辑器进网格；进格后由 HandleKey 接管
        _scroll.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Control) { _ctrlDown = true; return; }
            if (e.Key == Windows.System.VirtualKey.Shift) { _shiftDown = true; return; }
            HandleKey(e);
        };
        _scroll.KeyUp += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Control) _ctrlDown = false;
            if (e.Key == Windows.System.VirtualKey.Shift) _shiftDown = false;
        };
        _scroll.LostFocus += (_, _) => { _ctrlDown = false; _shiftDown = false; };   // 批8：失焦复位修饰键，防焦点丢失后状态卡住
    }

    /// <summary>批8：重渲前清空格映射，旧 Border 引用随字典释放。</summary>
    public void ClearCells() => _cellRows.Clear();

    /// <summary>BuildRow 逐格挂接：点选即选中（高亮＋焦点落宿主），并记数据行号/显示位次供编辑与定位。</summary>
    public void AttachCell(Border cell, int dataRowIdx, int displayIdx, int colIdx)
    {
        _cellRows[cell] = (dataRowIdx, displayIdx);
        cell.Tapped += (_, _) => MoveTo(displayIdx, colIdx, cell);
    }

    private Border? CellAt(int dispRow, int col)
    {
        foreach (var child in _rowsHost.Children)
        {
            if (child is not Grid rowGrid) continue;
            foreach (var c in rowGrid.Children)
                if (c is Border b && _cellRows.TryGetValue(b, out var rr) && rr.Disp == dispRow && Grid.GetColumn(b) == col) return b;
        }
        return null;
    }

    private void MoveTo(int row, int col, Border? cell = null)
    {
        if (_cur is not null) _cur.Background = _origBg;   // 还原旧格
        _row = Math.Clamp(row, 0, Math.Max(0, _totalRows - 1));
        _col = Math.Clamp(col, 0, Math.Max(0, _nCols - 1));
        _cur = cell ?? CellAt(_row, _col);
        if (_cur is null)
        {
            // 虚拟渲染越窗：格未物化，按行高滚动窗口兜底（普通渲染行全物化，不会走到）
            if (_rowH is double rh) _scroll.ChangeView(null, Math.Max(0, _row * rh - rh * 2), null, false);
            return;
        }
        _origBg = _cur.Background;
        _cur.Background = Ant.PrimaryBg;
        _scroll.Focus(FocusState.Pointer);   // 焦点落宿主，后续键才进 HandleKey
        _cur.StartBringIntoView();           // 普通/虚拟两口径都滚到可见
    }

    private void HandleKey(KeyRoutedEventArgs e)
    {
        if (_totalRows == 0 || _nCols == 0) return;
        if (_row < 0 || _row >= _totalRows || _col < 0 || _col >= _nCols) { _row = 0; _col = 0; }

        switch (e.Key)
        {
            case Windows.System.VirtualKey.Tab:
                if (_shiftDown) { if (--_col < 0) { _col = _nCols - 1; if (--_row < 0) _row = 0; } }   // Shift+Tab：左移，首列折上一行末列
                else { if (++_col >= _nCols) { _col = 0; if (++_row >= _totalRows) _row = _totalRows - 1; } }   // Tab：右移，末列折下一行首列
                break;
            case Windows.System.VirtualKey.Enter:
                _row = Math.Min(_row + 1, _totalRows - 1);   // Enter：下移一格（编辑中由编辑框自行提交，不进这里）
                break;
            case Windows.System.VirtualKey.Up: _row = Math.Max(_row - 1, 0); break;
            case Windows.System.VirtualKey.Down: _row = Math.Min(_row + 1, _totalRows - 1); break;
            case Windows.System.VirtualKey.Left: _col = Math.Max(_col - 1, 0); break;
            case Windows.System.VirtualKey.Right: _col = Math.Min(_col + 1, _nCols - 1); break;
            case Windows.System.VirtualKey.F2:
                BeginEdit(e);
                return;
            case Windows.System.VirtualKey.C when _ctrlDown:
            {
                var cell = CellAt(_row, _col);
                string text = cell?.Child switch
                {
                    TextBox tbx => tbx.Text ?? "",
                    TextBlock tbl => tbl.Text ?? "",
                    _ => "",
                };
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(text);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                AppLog.Write("[网格复制] rows=1 keys");   // 与右键复制同锚点族，走查可断言
                e.Handled = true;
                return;
            }
            case Windows.System.VirtualKey.V when _ctrlDown:
                BeginEdit(e);   // 进就地编辑后编辑框内 Ctrl+V 原生粘贴
                return;
            default:
                // 打字编辑：字母/数字直接进就地编辑（Ctrl 组合除外，避免拦快捷键）
                bool letter = e.Key is >= Windows.System.VirtualKey.A and <= Windows.System.VirtualKey.Z;
                bool digit = e.Key is >= Windows.System.VirtualKey.Number0 and <= Windows.System.VirtualKey.Number9;
                if (!_ctrlDown && (letter || digit)) BeginEdit(e);
                return;   // 其余键不处理也不落 Handled（空格/功能键保持原行为）
        }
        e.Handled = true;
        MoveTo(_row, _col);
    }

    private void BeginEdit(KeyRoutedEventArgs e)
    {
        if (_onCellEdit is null) return;
        var cell = CellAt(_row, _col);
        if (cell is null || !_cellRows.TryGetValue(cell, out var cellRow)) return;
        e.Handled = true;
        _onCellEdit(cellRow.Data, _col, cell);
    }
}
