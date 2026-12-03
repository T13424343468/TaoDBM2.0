using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace TaoDBM.UI;

/// <summary>自研换行面板：子元素横向排列，宽度不足时自动换行（WinUI3 无内置 WrapPanel，零第三方包）。
/// 用于工具行等横向 StackPanel 的窄窗兜底：横向 StackPanel 不换行不滚动，窄窗必溢出裁切，
/// 换 FlowPanel 后放不下的控件折到下一行，不再被窗口边缘裁切。
/// 度量与横向 StackPanel 同口径（子元素宽度不受限），单行放得下时布局结果与原 StackPanel 一致；
/// 跨轴按子元素 VerticalAlignment 对齐（Stretch 撑满行高，与 StackPanel 行为一致）。</summary>
public class FlowPanel : Panel
{
    /// <summary>子元素间距，与原工具行 StackPanel Spacing=8 对齐。</summary>
    public double Spacing { get; set; } = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        double lineW = 0, lineH = 0, totalH = 0, maxLineW = 0;
        bool finiteW = !double.IsInfinity(availableSize.Width);
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var w = child.DesiredSize.Width;
            var h = child.DesiredSize.Height;
            if (finiteW && lineW > 0 && lineW + Spacing + w > availableSize.Width)
            {
                maxLineW = Math.Max(maxLineW, lineW);
                totalH += lineH + Spacing;
                lineW = w;
                lineH = h;
            }
            else
            {
                if (lineW > 0) lineW += Spacing;
                lineW += w;
                lineH = Math.Max(lineH, h);
            }
        }
        maxLineW = Math.Max(maxLineW, lineW);
        totalH += lineH;
        return new Size(finiteW ? Math.Min(maxLineW, availableSize.Width) : maxLineW, totalH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0, lineX = 0, lineH = 0;
        var line = new List<UIElement>();

        void Flush()
        {
            double x = 0;
            foreach (var child in line)
            {
                var w = child.DesiredSize.Width;
                var h = child.DesiredSize.Height;
                double cy = y, ch = h;
                // WinUI3 中 VerticalAlignment 定义在 FrameworkElement 而非 UIElement；缺省 Stretch 与 StackPanel 行为一致
                var vAlign = (child as FrameworkElement)?.VerticalAlignment ?? VerticalAlignment.Stretch;
                switch (vAlign)
                {
                    case VerticalAlignment.Center: cy = y + (lineH - h) / 2; break;
                    case VerticalAlignment.Bottom: cy = y + lineH - h; break;
                    case VerticalAlignment.Stretch: ch = lineH; break;
                }
                child.Arrange(new Rect(x, cy, w, ch));
                x += w + Spacing;
            }
            y += lineH + Spacing;
            line.Clear();
            lineX = 0;
            lineH = 0;
        }

        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var w = child.DesiredSize.Width;
            if (lineX > 0 && lineX + Spacing + w > finalSize.Width) Flush();
            if (lineX > 0) lineX += Spacing;
            line.Add(child);
            lineX += w;
            lineH = Math.Max(lineH, child.DesiredSize.Height);
        }
        Flush();
        return finalSize;
    }
}
