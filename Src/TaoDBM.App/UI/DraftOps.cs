using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaoDBM.Core;

namespace TaoDBM.UI;

/// <summary>危险语句草稿的公共执行口径：逐条勾选预览，确认后才执行；每次执行追加本地操作历史 permops.log（语句+时间）。
/// 页签化对账批：确认改内嵌主窗口页签（对账批拍板项），勾选列表就地确认执行，执行/取消后页签自行收口。</summary>
public static class DraftOps
{
    public static void ConfirmExecute(MainWindow owner, IDbProvider prov, string title, List<string> drafts, TextBlock status, Action? onExecuted = null)
        => owner.OpenPanelTab(title, () => BuildDraftPanel(owner, prov, title, drafts, status, onExecuted));

    /// <summary>页签化对账批：危险草稿确认面板——警示＋勾选列表＋执行/取消，执行后回写调用方面板状态并收口页签。</summary>
    private static FrameworkElement BuildDraftPanel(MainWindow owner, IDbProvider prov, string title, List<string> drafts, TextBlock status, Action? onExecuted = null)
    {
        var checks = drafts.Select(d => new CheckBox { Content = new TextBlock { Text = d, FontFamily = new FontFamily("Consolas"), FontSize = AntTokens.FontMinor, TextWrapping = TextWrapping.Wrap }, IsChecked = true }).ToList();
        var list = new StackPanel { Spacing = 6 };
        foreach (var c in checks) list.Children.Add(c);
        var warn = new TextBlock
        {
            Text = "仅执行勾选项。执行前请确认连接账号具备对应权限；回收类草稿即授权的回滚路径。",
            FontSize = AntTokens.FontMinor,
            Foreground = Ant.Error,
            TextWrapping = TextWrapping.Wrap,
        };
        var runBtn = new Button { Content = "执行勾选项", Background = Ant.Primary, Foreground = Ant.OnPrimary, BorderThickness = new Thickness(0), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(14, 5, 14, 5) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(runBtn, "draft-run");
        var closeBtn = new Button { Content = "取消", BorderThickness = new Thickness(1), CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), Padding = new Thickness(10, 4, 10, 4) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(closeBtn, "draft-cancel");
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = AntTokens.SpaceSm };
        btnRow.Children.Add(runBtn);
        btnRow.Children.Add(closeBtn);
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(AntTokens.SpaceMd) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(panel, "panel-draft");
        panel.Children.Add(warn);
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(btnRow);
        runBtn.Click += async (_, _) =>
        {
            var picked = checks.Where(c => c.IsChecked == true)
                .Select(c => ((TextBlock)((CheckBox)c).Content).Text)
                .Where(s => s.Length > 0).ToList();
            if (picked.Count == 0) { status.Text = "未勾选任何语句，未执行。"; return; }
            try
            {
                await prov.Execute("", string.Join("\n", picked));
                Safe.Run(() => File.AppendAllLines(TaoPaths.FilePath("permops.log"),
                    picked.Select(s => $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{s}")), "权限操作历史");
                status.Text = $"已执行 {picked.Count} 条语句。";
                onExecuted?.Invoke();   // 批8：执行成功后回调调用方刷新，避免矩阵停留在旧数据
            }
            catch (Exception ex)
            {
                status.Text = HumanError.Say(ex, "执行失败");
            }
            owner.ClosePanelTab(panel);
        };
        closeBtn.Click += (_, _) => owner.ClosePanelTab(panel);
        return panel;
    }
}
