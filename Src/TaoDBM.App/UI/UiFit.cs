using Microsoft.UI.Xaml;

namespace TaoDBM.UI;

/// <summary>网页端响应式尺寸（2026-12-04 老板令「元素按设备分辨率缩放不写死＋网页端响应式感觉」）：
/// 弹层尺寸按宿主窗口比例实时绑定——窗口拖动即时跟随重排（同 CSS min/max 视口口径），
/// 内容变化不牵动尺寸（「一律不跳变」令同口径）。字体与布局走 DIP 随系统 DPI 自动缩放。</summary>
public static class UiFit
{
    /// <summary>宿主窗口当前宽的 ratio 比例，夹在 [min,max]（DIP）内。</summary>
    public static double W(Window? owner, double ratio, double min, double max)
    {
        double w = 0;
        try { if (owner?.Content is FrameworkElement fe) w = fe.ActualWidth; } catch { /* 批8：宿主树异常时走下方 1280 兜底 */ }
        if (w <= 0) w = 1280;   // 取不到宿主时按主流分辨率兜底
        return Math.Clamp(w * ratio, min, max);
    }

    /// <summary>宿主窗口当前高的 ratio 比例，夹在 [min,max]（DIP）内。</summary>
    public static double H(Window? owner, double ratio, double min, double max)
    {
        double h = 0;
        try { if (owner?.Content is FrameworkElement fe) h = fe.ActualHeight; } catch { /* 批8：宿主树异常时走下方 800 兜底 */ }
        if (h <= 0) h = 800;
        return Math.Clamp(h * ratio, min, max);
    }

    /// <summary>把元素宽（可选高）实时钉到宿主窗口比例上：窗口拖动即时跟随，返回退订器（弹层关闭时 Dispose）。</summary>
    public static IDisposable Bind(Window? owner, FrameworkElement el, double wRatio, double wMin, double wMax,
        double? hRatio = null, double hMin = 0, double hMax = double.MaxValue)
    {
        el.Width = W(owner, wRatio, wMin, wMax);
        if (hRatio is { } hr0) el.Height = H(owner, hr0, hMin, hMax);
        if (owner is null) return new Unsubscriber(null, null);

        Windows.Foundation.TypedEventHandler<object, Microsoft.UI.Xaml.WindowSizeChangedEventArgs> h = (sender, args) =>
        {
            el.Width = Math.Clamp(args.Size.Width * wRatio, wMin, wMax);
            if (hRatio is { } hr) el.Height = Math.Clamp(args.Size.Height * hr, hMin, hMax);
        };
        owner.SizeChanged += h;
        return new Unsubscriber(owner, h);
    }

    private sealed class Unsubscriber(Window? owner, Delegate? h) : IDisposable
    {
        private Window? _owner = owner;
        private Delegate? _h = h;
        public void Dispose()
        {
            if (_owner is not null && _h is not null)
                _owner.SizeChanged -= (Windows.Foundation.TypedEventHandler<object, Microsoft.UI.Xaml.WindowSizeChangedEventArgs>)_h;
            _owner = null; _h = null;
        }
    }
}
