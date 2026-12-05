using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TaoDBM.Core;

namespace TaoDBM.UI;

/// <summary>AI 建表对话框（随 AI 首包，2026-12-04 老板令「随包内置」）：中文描述 → 规则层解析成
/// CREATE TABLE DDL → 只读预览 → 人点「确认落库」才执行。解析失败如实报原因不猜测；
/// DROP/TRUNCATE 在规则层生成闸＋出口闸双重拦截；执行前再核产物必须是 CREATE TABLE。</summary>
public static class AiTableDialog
{
    public static async Task ShowAsync(MainWindow owner, NodeInfo info)
    {
        var prov = info.Provider ?? ProviderFactory.Create(info.Profile);
        string db = info.Db.Length > 0 ? info.Db : info.Profile.Database;

        var descBox = new TextBox
        {
            Header = "建表描述（中文）",
            PlaceholderText = "例如：表名：users。字段：id 整数 主键 自增；name 文本 50 非空；created_at 时间",
            AcceptsReturn = true,
            MinHeight = 88,
            TextWrapping = TextWrapping.Wrap,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(descBox, "ai-ddl-desc");

        var sqlBox = new TextBox
        {
            Header = "DDL 预览（只读，确认后再落库）",
            IsReadOnly = true,
            AcceptsReturn = true,
            MinHeight = 120,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            FontSize = AntTokens.FontMinor,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(sqlBox, "ai-ddl-sql");

        var msg = new TextBlock { FontSize = AntTokens.FontMinor, Foreground = Ant.TextSub, TextWrapping = TextWrapping.Wrap };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(msg, "ai-ddl-msg");

        var buildBtn = new Button { Content = "生成预览", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), FontSize = AntTokens.FontMinor };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(buildBtn, "ai-ddl-build");
        var runBtn = new Button { Content = "确认落库", CornerRadius = AntTokens.CornerRadius(AntTokens.RadiusMd), FontSize = AntTokens.FontMinor, IsEnabled = false };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(runBtn, "ai-ddl-run");

        AiTableResult? last = null;

        buildBtn.Click += (_, _) =>
        {
            last = null;
            sqlBox.Text = "";
            runBtn.IsEnabled = false;
            var r = AiTableDdl.Build(descBox.Text, prov.Profile.Engine);
            if (!r.Ok)
            {
                msg.Text = r.UnsupportedReason ?? "没解析出来，请调整描述。";
                msg.Foreground = Ant.Warn;
                return;
            }
            last = r;
            sqlBox.Text = r.Sql;
            msg.Text = r.Interpretation;
            msg.Foreground = Ant.TextSub;
            runBtn.IsEnabled = true;
        };

        runBtn.Click += async (_, _) =>
        {
            if (last is not { Ok: true } r) return;
            // 执行前再核一遍：落库的必须是预览里那条 CREATE TABLE（防预览后被改动）
            if (!string.Equals(sqlBox.Text, r.Sql, StringComparison.Ordinal))
            {
                msg.Text = "预览已变动，请重新生成后再落库。";
                msg.Foreground = Ant.Warn;
                return;
            }
            runBtn.IsEnabled = false;
            try
            {
                var list = await prov.Execute(db, r.Sql);
                var qr = list.LastOrDefault();
                AppLog.Write($"[AI建表] 已落库 db={db} engine={prov.EngineName} sql={r.Sql.Replace('\n', ' ')}");
                msg.Text = qr is { HasRows: true } ? "建表完成。" : (qr?.Message.Length > 0 ? qr.Message : "建表完成，可在对象树刷新后查看新表。");
                msg.Foreground = Ant.Success;
                sqlBox.Text = "";
                last = null;
            }
            catch (Exception ex)
            {
                AppLog.Write($"[AI建表] 落库失败 db={db} engine={prov.EngineName}：{ex.Message}");
                msg.Text = HumanError.Say(ex, "落库失败");
                msg.Foreground = Ant.Error;
                runBtn.IsEnabled = last is { Ok: true };
            }
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 480 };
        panel.Children.Add(descBox);
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        btnRow.Children.Add(buildBtn);
        btnRow.Children.Add(runBtn);
        panel.Children.Add(btnRow);
        panel.Children.Add(sqlBox);
        panel.Children.Add(msg);

        var dlg = new ContentDialog
        {
            Title = "AI 建表（描述 → DDL 预览 → 确认落库）",
            Content = new ScrollViewer { Content = panel, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            CloseButtonText = "关闭",
            XamlRoot = owner.Content.XamlRoot,
        };
        await dlg.ShowAsync();
    }
}
