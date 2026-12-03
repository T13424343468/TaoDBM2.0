using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace TaoDBM;

/// <summary>对象树↔主区分栏拖动条（#135 修红）：
/// WinUI 3 无内置 GridSplitter，工程亦不引 CommunityToolkit，改为零依赖 Border 自绘拖动；
/// 拖完即存（SaveWindowState 在 WindowStateLifecycle partial），重启按第十五章恢复。</summary>
public partial class MainWindow
{
    private bool _splitterDragging;
    private double _splitterStartX;
    private double _splitterStartWidth;

    private void OnSplitterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        fe.CapturePointer(e.Pointer);
        _splitterDragging = true;
        _splitterStartX = e.GetCurrentPoint(fe).Position.X;
        _splitterStartWidth = TreeCol.Width.IsAbsolute ? TreeCol.Width.Value : TreeCol.ActualWidth;
    }

    private void OnSplitterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_splitterDragging || sender is not FrameworkElement fe) return;
        double dx = e.GetCurrentPoint(fe).Position.X - _splitterStartX;
        // 布局三问（12-01）：详情展开时为详情栏＋其拖动条预留宽度，主区仍保 480
        double reserved = 480 + fe.ActualWidth;
        reserved += DetailCol.ActualWidth;   // 展开态＝详情栏宽；收起态＝右缘窄条 28
        if (DetailPanel.Visibility == Visibility.Visible)
            reserved += DetailSplitter.ActualWidth;
        double maxW = 480;
        if (WorkTabs.Parent is Grid inner && inner.ActualWidth > 0)
            maxW = inner.ActualWidth - reserved;
        TreeCol.Width = new GridLength(Math.Clamp(_splitterStartWidth + dx, 200, Math.Max(200, maxW)));
    }

    private void OnSplitterPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_splitterDragging) return;
        _splitterDragging = false;
        if (sender is FrameworkElement fe)
        {
            fe.ReleasePointerCapture(e.Pointer);
            fe.Width = 6;
            if (fe is Border b) b.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        SaveWindowState();
    }

    // C② affordance：悬停高亮＋加宽（WinUI 3 Border 为 sealed 且无公开光标 API，↔光标撤除，同 GridBuilder 口径），拖完记忆宽度由 SaveWindowState 承担
    private void OnSplitterPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border b) return;
        b.Width = 8;
        b.Background = TaoDBM.UI.Ant.Primary;
    }

    private void OnSplitterPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border b || _splitterDragging) return;
        b.Width = 6;
        b.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    // ---------- 布局三问（12-01 老板令）：主区↔详情拖动条＋详情折叠，口径同对象树拖动条 ----------

    private bool _detailCollapsed;
    private bool _detailSplitterDragging;
    private double _detailStartX;
    private double _detailStartWidth;
    private double _detailSavedWidth = 260;   // 折叠前详情栏宽度，展开时恢复

    /// <summary>详情栏宽度夹取：最窄 200，主区保 480（同 ClampLeftPane 口径）。</summary>
    internal double ClampDetailWidth(double detailWidth, double totalWidth)
    {
        var max = Math.Max(200, totalWidth - TreeCol.ActualWidth - 480 - 12);
        return Math.Clamp(detailWidth, 200, max);
    }

    private void OnDetailSplitterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        fe.CapturePointer(e.Pointer);
        _detailSplitterDragging = true;
        _detailStartX = e.GetCurrentPoint(fe).Position.X;
        _detailStartWidth = DetailCol.Width.IsAbsolute ? DetailCol.Width.Value : DetailCol.ActualWidth;
    }

    private void OnDetailSplitterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_detailSplitterDragging || sender is not FrameworkElement fe) return;
        // 详情在右缘：向左拖（dx<0）加宽
        double dx = e.GetCurrentPoint(fe).Position.X - _detailStartX;
        double maxW = 200;
        if (WorkTabs.Parent is Grid inner && inner.ActualWidth > 0)
            maxW = inner.ActualWidth - TreeCol.ActualWidth - 480 - 12;
        DetailCol.Width = new GridLength(Math.Clamp(_detailStartWidth - dx, 200, Math.Max(200, maxW)));
    }

    private void OnDetailSplitterPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_detailSplitterDragging) return;
        _detailSplitterDragging = false;
        if (sender is FrameworkElement fe)
        {
            fe.ReleasePointerCapture(e.Pointer);
            fe.Width = 6;
            if (fe is Border b) b.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        SaveWindowState();
    }

    private void OnDetailSplitterPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border b) return;
        b.Width = 8;
        b.Background = TaoDBM.UI.Ant.Primary;
    }

    private void OnDetailSplitterPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border b || _detailSplitterDragging) return;
        b.Width = 6;
        b.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    /// <summary>折叠详情：主区拿回全部宽度，操作栏补「详情·对象」展开入口，状态落盘。</summary>
    private void OnDetailCollapse(object sender, RoutedEventArgs e)
    {
        _detailCollapsed = true;
        ApplyDetailState();
        RefreshActionBar();
        SaveWindowState();
    }

    /// <summary>展开详情：恢复上次宽度（窄条与拖动条让位），状态落盘。</summary>
    private void OnDetailExpand(object sender, RoutedEventArgs e)
    {
        _detailCollapsed = false;
        ApplyDetailState();
        RefreshActionBar();
        SaveWindowState();
    }

    /// <summary>按收起态切换详情面板 / 拖动条 / 右缘窄条可见性，并回收列宽：
    /// 收起时 DetailCol 收到 28（只留右缘窄条），主区（MainCol Width=*）拿回全部剩余宽度；
    /// 展开时恢复折叠前宽度。只切 Visibility 不回收列宽会导致工具栏仍裁在原位（复拍评图根因）。</summary>
    private void ApplyDetailState()
    {
        DetailPanel.Visibility = _detailCollapsed ? Visibility.Collapsed : Visibility.Visible;
        DetailSplitter.Visibility = DetailPanel.Visibility;
        DetailRail.Visibility = _detailCollapsed ? Visibility.Visible : Visibility.Collapsed;
        if (_detailCollapsed)
        {
            if (DetailCol.Width.IsAbsolute && DetailCol.Width.Value > 28)
                _detailSavedWidth = DetailCol.Width.Value;
            DetailCol.Width = new GridLength(28);
        }
        else
        {
            if (DetailCol.Width.IsAbsolute && DetailCol.Width.Value >= 200)
                _detailSavedWidth = DetailCol.Width.Value;
            DetailCol.Width = new GridLength(Math.Max(200, _detailSavedWidth));
        }
    }
}
