using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using TaoDBM.Core;

namespace TaoDBM.UI;

/// <summary>
/// 主题取色入口：画刷实例全程唯一，切主题时只改 Color ——
/// XAML ThemeResource 与代码引用同刻生效，全窗口无需重启即时换装。
/// 色值来自 Core/ThemePalette（水墨默认，Ant 蓝可切回）。
/// </summary>
public static class Ant
{
    public static Windows.UI.Color Color(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 6) hex = "FF" + hex;
        return new Windows.UI.Color
        {
            A = Convert.ToByte(hex[..2], 16),
            R = Convert.ToByte(hex.Substring(2, 2), 16),
            G = Convert.ToByte(hex.Substring(4, 2), 16),
            B = Convert.ToByte(hex.Substring(6, 2), 16),
        };
    }

    public static SolidColorBrush Brush(string hex) => new(Color(hex));

    /// <summary>全透明画刷单例：系统焦点框内线去显用（随 Primary 一样全程唯一实例）。WinUI3 无 Windows.UI.Colors（CS0234），全透明改 FromArgb。</summary>
    public static readonly SolidColorBrush Transparent = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));

    public static readonly SolidColorBrush Primary = Brush("#1677FF");
    public static readonly SolidColorBrush PrimaryDark = Brush("#0958D9");
    public static readonly SolidColorBrush Bg = Brush("#F5F6F8");
    public static readonly SolidColorBrush Card = Brush("#FFFFFF");
    public static readonly SolidColorBrush Border = Brush("#E5E7EB");
    public static readonly SolidColorBrush Text = Brush("#1F2329");
    public static readonly SolidColorBrush TextSub = Brush("#6B7280");
    public static readonly SolidColorBrush Success = Brush("#52C41A");
    public static readonly SolidColorBrush Warn = Brush("#FAAD14");
    public static readonly SolidColorBrush Error = Brush("#FF4D4F");
    public static readonly SolidColorBrush HeadBg = Brush("#F0F5FF");
    public static readonly SolidColorBrush AltRow = Brush("#FAFBFC");
    /// <summary>语义浅底色（设计稿分级确认浅底）：错误浅底/主色浅底/警示浅底/成功浅底。</summary>
    public static readonly SolidColorBrush ErrorBg = Brush("#FFF1F0");
    public static readonly SolidColorBrush PrimaryBg = Brush("#E6F4FF");
    public static readonly SolidColorBrush WarnBg = Brush("#FFF7E8");
    public static readonly SolidColorBrush SuccessBg = Brush("#F6FFED");
    /// <summary>主色底上的文字（按钮字）：水墨/天青白字、墨夜近黑字（WCAG 按钮字 4.0 口径）。</summary>
    public static readonly SolidColorBrush OnPrimary = Brush("#FFFFFF");
    /// <summary>主色底上的描边（顶栏按钮描边）：白 40% 透明，墨夜随 OnPrimary 走近黑 40%。
    /// 令牌化收口 MainWindow.xaml 4 处写死 #66FFFFFF（全界面风格审计 A 级唯一写死色值）。</summary>
    public static readonly SolidColorBrush OnPrimaryBorder = Brush("#66FFFFFF");

    private static bool _installed;

    /// <summary>换肤后广播配色（标题栏等非客户区随象而染，订阅方即时重钉）。</summary>
    public static event Action<IReadOnlyDictionary<string, string>>? ThemeApplied;

    /// <summary>系统明暗象：水墨 / 天青走 Light，墨夜走 Dark。
    /// ContentDialog、MenuFlyout、ComboBox 下拉、TextBox 等系统控件按象取肤，
    /// 由窗口根元素重钉（FrameworkElement.RequestedTheme），子窗体与弹层全部随象而染。</summary>
    public static ElementTheme ElementTheme { get; private set; } = ElementTheme.Light;

    /// <summary>把画刷实例挂进应用资源（ThemeResource 按键可取）；重复调用安全。
    /// 系统强调色族一并挂到会变色的画刷上，弹窗按钮等系统控件随主题走（A2 教训）。</summary>
    public static void InstallResources()
    {
        var res = Application.Current.Resources;
        res["AntPrimary"] = Primary;
        res["AntPrimaryDark"] = PrimaryDark;
        res["AntBg"] = Bg;
        res["AntCard"] = Card;
        res["AntBorder"] = Border;
        res["AntText"] = Text;
        res["AntTextSub"] = TextSub;
        res["AntSuccess"] = Success;
        res["AntWarn"] = Warn;
        res["AntError"] = Error;
        res["AntHeadBg"] = HeadBg;
        res["AntAltRow"] = AltRow;
        res["AntOnPrimary"] = OnPrimary;
        res["AntOnPrimaryBorder"] = OnPrimaryBorder;
        res["SystemAccentColor"] = Primary.Color;
        res["SystemAccentColorLight1"] = Primary.Color;
        res["SystemAccentColorLight2"] = Primary.Color;
        res["SystemAccentColorLight3"] = Primary.Color;
        res["SystemAccentColorDark1"] = PrimaryDark.Color;
        res["SystemAccentColorDark2"] = PrimaryDark.Color;
        res["SystemAccentColorDark3"] = PrimaryDark.Color;
        res["SystemControlHighlightAccentBrush"] = Primary;
        res["SystemControlForegroundAccentBrush"] = Primary;
        res["SystemControlBackgroundAccentBrush"] = Primary;
        res["ToggleSwitchFillOn"] = Primary;
        // 评图12-03 黑焦点框家族根修：系统焦点框默认黑外框＋白内线，在页签条/树项上观感重
        // （复拍评图批A组②页签条×6、批④树项）。改强调色外框＋去内线：键盘焦点仍可见，随象换肤同色。
        res["SystemControlFocusVisualPrimaryBrush"] = Primary;
        res["SystemControlFocusVisualSecondaryBrush"] = Transparent;
        _installed = true;
    }

    /// <summary>应用指定主题（未知名字回落水墨）；未 InstallResources 时先安装。</summary>
    public static void ApplyTheme(string? name)
    {
        if (!_installed) InstallResources();
        var pal = ThemePalette.Get(name);
        Primary.Color = Color(pal["AntPrimary"]);
        PrimaryDark.Color = Color(pal["AntPrimaryDark"]);
        Bg.Color = Color(pal["AntBg"]);
        Card.Color = Color(pal["AntCard"]);
        Border.Color = Color(pal["AntBorder"]);
        Text.Color = Color(pal["AntText"]);
        TextSub.Color = Color(pal["AntTextSub"]);
        Success.Color = Color(pal["AntSuccess"]);
        Warn.Color = Color(pal["AntWarn"]);
        Error.Color = Color(pal["AntError"]);
        HeadBg.Color = Color(pal["AntHeadBg"]);
        AltRow.Color = Color(pal["AntAltRow"]);
        ApplyCeramicCard(pal);
        ApplyHeadGlaze(pal);
        OnPrimary.Color = ThemePalette.Normalize(name) == "night" ? Color("#131211") : Color("#FFFFFF");
        OnPrimaryBorder.Color = ThemePalette.Normalize(name) == "night" ? Color("#66131211") : Color("#66FFFFFF");
        ElementTheme = ThemePalette.Normalize(name) == "night" ? ElementTheme.Dark : ElementTheme.Light;
        Application.Current.Resources["SystemAccentColor"] = Primary.Color;
        ThemeApplied?.Invoke(pal);
    }

    /// <summary>陶瓷质感（2026-11-06 用户定稿，对齐 TaoAgent）：卡片面换纵向釉面微渐变——
    /// 上亮(+15/通道)-主体(0.55 处)-下暗(-12/通道)，三套主题统一生效。
    /// 只换 XAML 资源项，代码单例画刷仍为主体纯色；任一异常退回纯色，不阻断换肤。</summary>
    private static void ApplyCeramicCard(IReadOnlyDictionary<string, string> pal)
    {
        try
        {
            var main = Color(pal["AntCard"]);
            byte Up(int v) => (byte)Math.Min(255, v + 15);
            byte Down(int v) => (byte)Math.Max(0, v - 12);
            var brush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, Up(main.R), Up(main.G), Up(main.B)), Offset = 0.0 },
                    new GradientStop { Color = main, Offset = 0.55 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, Down(main.R), Down(main.G), Down(main.B)), Offset = 1.0 },
                }
            };
            Application.Current.Resources["AntCard"] = brush;
        }
        catch
        {
            Application.Current.Resources["AntCard"] = Card;
        }
    }

    /// <summary>顶栏釉面（还原度对齐批·顶栏站，对齐全保真原型 topbar）：头部底色由品牌纯色改为
    /// 纵向釉面微渐变（glaze-hi → glaze-lo）＋釉缘描边，三套主题随色板生效；
    /// 文字与按钮描边由 OnPrimary 族改随 AntText/AntGlazeEdge。任一异常退回纯色，不阻断换肤。</summary>
    private static void ApplyHeadGlaze(IReadOnlyDictionary<string, string> pal)
    {
        try
        {
            var hi = Color(pal["AntGlazeHi"]);
            var lo = Color(pal["AntGlazeLo"]);
            var brush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = hi, Offset = 0.0 },
                    new GradientStop { Color = lo, Offset = 1.0 },
                }
            };
            Application.Current.Resources["AntHeadGlaze"] = brush;
            Application.Current.Resources["AntGlazeEdge"] = Brush(pal["AntGlazeEdge"]);
        }
        catch
        {
            Application.Current.Resources["AntHeadGlaze"] = HeadBg;
            Application.Current.Resources["AntGlazeEdge"] = Border;
        }
    }
}

/// <summary>视觉尺规令牌（需求合并稿第十五章，2026-11-19 23:50 老板令）：
/// 字号六档 / 间距五档 / 圆角三档，界面落码一律取令牌、不再手写零散值。</summary>
public static class AntTokens
{
    /// <summary>字号九档（px 对应 XAML 像素）：微字号/说明文字/次要/正文/强调/标题/页面标题/展示数字/大展示数字（格19口径）。</summary>
    public const double FontTiny = 10;
    public const double FontCaption = 11;
    public const double FontMinor = 12;
    public const double FontBody = 13;
    public const double FontEmphasis = 14;
    public const double FontTitle = 16;
    public const double FontPage = 20;
    public const double FontDisplay = 24;
    public const double FontDisplayLg = 28;

    /// <summary>间距五档：紧凑/默认/宽松/区块/页面留白。</summary>
    public const double SpaceXs = 4;
    public const double SpaceSm = 8;
    public const double SpaceMd = 12;
    public const double SpaceLg = 16;
    public const double SpaceXl = 24;

    /// <summary>圆角四档：直角感/默认/卡片/徽标（状态点小胶囊 3px）。</summary>
    public const double RadiusSm = 2;
    public const double RadiusMd = 4;
    public const double RadiusLg = 6;
    public const double RadiusBadge = 3;

    /// <summary>胶囊圆角（徽标/状态点）：设计稿 99px 胶囊口径。</summary>
    public const double RadiusPill = 99;

    public static CornerRadius CornerRadius(double token) => new(token);
}

/// <summary>内容弹窗扩展：弹层挂在窗口内容之外，继承不到根元素明暗象，须在显示前显式钉定。</summary>
public static class ContentDialogExt
{
    // 覆盖度量对账：弹窗按钮锚点常量（const string 形式供覆盖度量静态扫描纳入声明全集）
    public const string DlgPrimaryId = "dlg-primary";
    public const string DlgSecondaryId = "dlg-secondary";
    public const string DlgCloseId = "dlg-close";

    public static async Task<ContentDialogResult> ShowThemedAsync(this ContentDialog dlg)
    {
        dlg.RequestedTheme = Ant.ElementTheme;
        // 覆盖补充批（2026-12-07 穷极覆盖令）：系统弹窗按钮统一挂置文锚点（primary→dlg-primary / secondary→dlg-secondary / close→dlg-close），
        // 走查可点确认/取消；锚点失败只跳过不影响弹窗本身
        dlg.Opened += (_, _) =>
        {
            try
            {
                void Walk(Microsoft.UI.Xaml.DependencyObject d)
                {
                    var n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(d);
                    for (int i = 0; i < n; i++)
                    {
                        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(d, i) is not Microsoft.UI.Xaml.DependencyObject c) continue;
                        if (c is Microsoft.UI.Xaml.Controls.Button b)
                        {
                            string? id = null;
                            if (b.Name == "PrimaryButton") id = DlgPrimaryId;
                            else if (b.Name == "SecondaryButton") id = DlgSecondaryId;
                            else if (b.Name == "CloseButton") id = DlgCloseId;
                            if (id != null) Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(b, id);
                        }
                        Walk(c);
                    }
                }
                Walk(dlg);
            }
            catch { /* 锚点失败不影响弹窗 */ }
        };
        return await dlg.ShowAsync();
    }
}

/// <summary>弹层（MenuFlyout 等）主题钉定：弹层挂窗口内容之外，继承不到根钉。
/// 每次打开前把弹出层样式里的明暗象重钉到当前象，换肤后再开也随象。</summary>
public static class FlyoutExt
{
    public static void PinTheme(this FlyoutBase fly)
    {
        fly.Opening += (_, _) =>
        {
            // #88 S11 红场：本回调由 WinRT 原生层直接调用，内部抛错会成为 stowed exception（0xC000027B）带崩整个进程——
            // 钉主题失败只落账不外溢；另留 opening 落账供崩溃定位（崩溃发生在 Click 之前时靠它分辨段位）。
            Core.AppLog.Write("[Flyout] opening");
            try
            {
                if (fly is MenuFlyout mf)
                {
                    mf.MenuFlyoutPresenterStyle = new Style
                    {
                        TargetType = typeof(MenuFlyoutPresenter),
                        Setters = { new Setter(FrameworkElement.RequestedThemeProperty, Ant.ElementTheme) }
                    };
                }
            }
            catch (Exception ex) { Core.AppLog.Write($"[Flyout] 钉主题失败: {ex.Message}"); }
        };
    }
}
