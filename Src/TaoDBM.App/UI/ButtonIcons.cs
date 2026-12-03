using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TaoDBM.UI;

/// <summary>全站图标批（2026-12-03 老板令「全站菜单功能按钮加图标在左侧」，与顶栏对齐一批全落）：
/// 按钮与菜单文案按动词家族匹配 Segoe 码点，图标统一在文字左侧；零第三方包，字体走系统自带
/// Segoe Fluent Icons / Segoe MDL2 Assets。码点取自微软官方 Segoe MDL2 Assets 字符表，
/// 个别为高置信推断（E76C/E8A9/E8F1/E8CB/E9D9 等），真机复拍发现错字形按根因修一批。
/// 走查按 AutomationId 定位，图标不进文案、不影响定位。</summary>
internal static class ButtonIcons
{
    /// <summary>图标字体族：优先 Fluent，回退 MDL2（Win10 旧系统无 Fluent 时仍可渲染）。</summary>
    public const string FontFamily = "Segoe Fluent Icons,Segoe MDL2 Assets";

    // 动词家族→码点；顺序即优先级，长键在前（更具体的词组先命中）。
    // 纯符号短文案（…、✕、«、»、▪、⇄、（空）、操作 ▾、每 X 秒）不命中即不加图标。
    private static readonly (string Key, string Glyph)[] Families =
    {
        ("任务中心", "\uE823"),   // Recent
        ("ER 图", "\uE8A9"), ("ER图", "\uE8A9"),   // ViewAll
        ("上一步", "\uE72B"),     // Back
        ("下一步", "\uE76C"),     // Forward
        ("操作手册", "\uE8F1"), ("手册", "\uE8F1"), ("帮助", "\uE8F1"),   // Library
        ("验证", "\uE73E"), ("校验", "\uE73E"), ("验包", "\uE73E"),       // CheckMark
        ("诊断", "\uE9D9"), ("检测", "\uE9D9"), ("评估", "\uE9D9"), ("追溯", "\uE9D9"), ("分析", "\uE9D9"),   // Diagnostic
        ("备份", "\uE896"), ("导出", "\uE896"), ("下载", "\uE896"),       // Download
        ("导入", "\uE898"), ("上传", "\uE898"),                           // Upload
        ("传输", "\uE8CB"),       // Sort
        ("新建", "\uE710"), ("添加", "\uE710"), ("新增", "\uE710"),       // Add
        ("取消", "\uE711"), ("关闭", "\uE711"),                           // Cancel
        ("刷新", "\uE72C"),       // Refresh
        ("返回", "\uE72B"), ("后退", "\uE72B"),                           // Back
        ("前进", "\uE76C"),       // Forward
        ("删除", "\uE74D"),       // Delete
        ("保存", "\uE74E"),       // Save
        ("设置", "\uE713"), ("配置", "\uE713"), ("偏好", "\uE713"),       // Settings
        ("筛选", "\uE721"), ("查询", "\uE721"), ("搜索", "\uE721"), ("查找", "\uE721"),   // Search
        ("预览", "\uE7B3"), ("查看", "\uE7B3"),                           // RedEye
        ("打开", "\uE8A5"),       // OpenFile
        ("生成", "\uE8C8"), ("复制", "\uE8C8"),                           // Copy
        ("外键", "\uE7BE"), ("链接", "\uE7BE"),                           // Link
        ("浏览", "\uE8B7"), ("目录", "\uE8B7"),                           // Folder
        ("打印", "\uE749"),       // Print
        ("关于", "\uE946"), ("信息", "\uE946"),                           // Info
        ("主题", "\uE790"), ("颜色", "\uE790"),                           // Color
        ("执行", "\uE768"), ("运行", "\uE768"),                           // Play
        ("停止", "\uE71A"), ("终止", "\uE71A"),                           // Stop
        ("钉", "\uE718"),         // Pinned（钉住到看板 / 钉到报表页 / 仅钉住）
        ("编辑", "\uE70F"),       // Edit
        ("撤销", "\uE7A7"),       // Undo
        ("重做", "\uE7A6"),       // Redo
        ("专注", "\uE740"),       // FullScreen
        ("表", "\uE7C3"),         // Page（设计表等；单字宽匹配放最后兜底）
    };

    /// <summary>按动词家族匹配码点；未命中返回 null（调用方保持纯文字，不硬凑图标）。</summary>
    public static string? GlyphFor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var (key, glyph) in Families)
            if (text.Contains(key)) return glyph;
        return null;
    }

    /// <summary>造一枚 14px 图标（按钮/菜单统一口径）。</summary>
    public static FontIcon Make(string glyph) => new()
    {
        FontFamily = new FontFamily(FontFamily),
        Glyph = glyph,
        FontSize = 14,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>给菜单项按文案挂图标；未命中不动。ToggleMenuFlyoutItem 为其子类，通用。</summary>
    public static void Apply(MenuFlyoutItem item)
    {
        var glyph = GlyphFor(item.Text);
        if (glyph is not null) item.Icon = Make(glyph);
    }

    /// <summary>子菜单项重载：MenuFlyoutSubItem 与 MenuFlyoutItem 同级（共同基类 MenuFlyoutItemBase 无 Icon/Text），
    /// 不能按原注释当 MenuFlyoutItem 子类传（run47142630059 三处 CS1503 定谳），单独重载同口径挂图标。</summary>
    public static void Apply(MenuFlyoutSubItem item)
    {
        var glyph = GlyphFor(item.Text);
        if (glyph is not null) item.Icon = Make(glyph);
    }
}

/// <summary>按钮隐式 ContentTemplate 渲染器：字符串命中动词家族→FontIcon+TextBlock（图标在左）；
/// 未命中→纯 TextBlock；非字符串（StackPanel 等复合内容）→ContentPresenter 原样呈现。
/// 不改写 Content 本体，运行时动态改文案的按钮随 DataContextChanged 自动重渲染，安全。</summary>
public sealed class IconTextView : StackPanel
{
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentPresenter _presenter = new();
    private FontIcon? _icon;

    public IconTextView()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 6;
        DataContextChanged += (_, _) => Render(DataContext);
        Children.Add(_text);
        Children.Add(_presenter);
    }

    private void Render(object? content)
    {
        if (content is string s)
        {
            _presenter.Content = null;
            _presenter.Visibility = Visibility.Collapsed;
            _text.Text = s;
            _text.Visibility = Visibility.Visible;
            var glyph = ButtonIcons.GlyphFor(s);
            if (glyph is not null)
            {
                if (_icon is null)
                {
                    _icon = ButtonIcons.Make(glyph);
                    Children.Insert(0, _icon);
                }
                else
                {
                    _icon.Glyph = glyph;
                }
                _icon.Visibility = Visibility.Visible;
            }
            else if (_icon is not null)
            {
                _icon.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            // 复合内容（如域导航的 StackPanel）：原样呈现，不参与图标匹配
            _text.Visibility = Visibility.Collapsed;
            if (_icon is not null) _icon.Visibility = Visibility.Collapsed;
            _presenter.Content = content;
            _presenter.Visibility = content is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
