using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using TaoDBM.Core;

namespace TaoDBM.UI;

/// <summary>气泡提示级别：信息/成功/警告/错误（色值直取 Ant 语义色）。</summary>
public enum BubbleSeverity
{
    Info,
    Success,
    Warn,
    Error,
}

/// <summary>
/// 气泡卡片公共件（页签化对账批）：纯提示与轻选择就地下拉，替代弹窗。
/// 卡面走 AntCard 釉面（画刷实例唯一，切主题即时换装）；浮层挂窗口内容之外，
/// 内容根在创建与打开两处钉当前明暗象（照 FlyoutExt 口径）。
/// 关闭即销毁不落回执——不接管系统文件框语义（S66 链教训：改结构必须同盘依赖点）。
/// </summary>
public static class BubbleCard
{
    /// <summary>在锚点下方弹纯提示气泡；automationId 供走查断言。</summary>
    public static void ShowTip(FrameworkElement anchor, string message, string automationId, BubbleSeverity severity = BubbleSeverity.Info)
    {
        var accent = severity switch
        {
            BubbleSeverity.Success => Ant.Success,
            BubbleSeverity.Warn => Ant.Warn,
            BubbleSeverity.Error => Ant.Error,
            _ => Ant.Primary,
        };
        var tint = severity switch
        {
            BubbleSeverity.Success => Ant.SuccessBg,
            BubbleSeverity.Warn => Ant.WarnBg,
            BubbleSeverity.Error => Ant.ErrorBg,
            _ => Ant.PrimaryBg,
        };

        var accentBar = new Border
        {
            Width = 4,
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusBadge),
            Background = accent,
        };

        var text = new TextBlock
        {
            Text = message,
            FontSize = AntTokens.FontBody,
            Foreground = Ant.TextSub,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 320,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var closeBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = AntTokens.FontMinor },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4),
            MinWidth = 24,
            MinHeight = 24,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = AntTokens.SpaceSm,
            Children = { accentBar, text, closeBtn },
        };

        var card = new Border
        {
            Background = tint,
            BorderBrush = Ant.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusLg),
            Padding = new Thickness(AntTokens.SpaceMd, AntTokens.SpaceSm + 2, AntTokens.SpaceSm, AntTokens.SpaceSm + 2),
            Child = row,
        };

        closeBtn.Click += (_, _) => { var f = FindFlyout(anchor); f?.Hide(); };

        Show(anchor, card, automationId);
    }

    /// <summary>在锚点下方弹自定义内容气泡（轻选择落点）；automationId 供走查断言。</summary>
    public static void Show(FrameworkElement anchor, UIElement content, string automationId)
    {
        var host = new Border { Child = content };
        host.RequestedTheme = Ant.ElementTheme;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(host, automationId);
        Core.AppLog.Write($"[气泡] open id={automationId}");

        var fly = new Flyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom,
            AllowFocusOnInteraction = false,
            Content = host,
        };
        fly.Opening += (_, _) =>
        {
            try { host.RequestedTheme = Ant.ElementTheme; }
            catch (Exception ex) { Core.AppLog.Write($"[气泡] 钉主题失败: {ex.Message}"); }
        };

        FlyoutBase.SetAttachedFlyout(anchor, fly);
        FlyoutBase.ShowAttachedFlyout(anchor);
    }

    private static Flyout? FindFlyout(FrameworkElement anchor)
        => FlyoutBase.GetAttachedFlyout(anchor) as Flyout;
}
