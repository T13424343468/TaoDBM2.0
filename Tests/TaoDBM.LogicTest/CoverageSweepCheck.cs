using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TaoDBM.Core;
using TaoDBM.Infrastructure;

namespace TaoDBM.LogicTest;

/// <summary>
/// 覆盖补充批（2026-12-07 老板令「穷极补充测试覆盖」断言清单第 21–23 项，独立文件 ComboMatrix 家法）：
/// ① 畸形 SQL 灌入（盲区 R3）：守卫/美化器喂空串、超长、嵌套注释、引号不闭合、Unicode 控制字符、数字边界——不抛未捕获异常、危险输入不放行；
/// ② 连接配置机械遍历（盲区 R3）：固定种子随机字段轮序列化→反序列化往返一致，损坏 JSON 不崩；
/// ③ 覆盖度量（盲区 R8）：走查计划引用的 automationId 必须在源码可查（防计划漂移），声明总量出账。
/// </summary>
public static class CoverageSweepCheck
{
    public delegate void CheckD(string name, bool ok, string detail = "");
    static CheckD _check = (n, o, d) => { };

    public static void RunAll(Action<string, bool, string> check)
    {
        _check = (name, ok, detail) => check(name, ok, detail ?? "");
        Console.WriteLine("\n== 覆盖补充批 纯逻辑用例（2026-12-07 穷极覆盖令）==");
        RunFuzzGuard();
        RunFuzzBeautifier();
        RunProfileRoundtrip();
        RunCoverageMeter();
    }

    static void Check(string name, bool ok, string detail = "") => _check(name, ok, detail);

    // ── ① 畸形 SQL 灌入 ──
    static void RunFuzzGuard()
    {
        var engines = new[] { DbEngine.SQLite, DbEngine.MySQL, DbEngine.SqlServer };
        string[] malformed =
        {
            "",
            "   ",
            new string('A', 100_000),
            "/* /* /* 嵌套注释 */",
            "DELETE FROM users WHERE id IN ('未闭合",
            "UPDATE t SET c=\x01\x02\x03 WHERE x='\u0000'",
            "DROP TABLE \"users -- 未闭合标识",
            "INSERT INTO t VALUES (99999999999999999999999999)",
            ";;;\n\n;;",
            "TRUNCATE TABLE \u2028\u2029users",
            "SELECT * FROM t WHERE c = N'\ud800'",   // 孤立代理项
            "ALTER TABLE t DROP CONSTRAINT; DROP TABLE users; --",
        };
        foreach (var eng in engines)
        {
            foreach (var sql in malformed)
            {
                RiskCheck? worst = null;
                var threw = false;
                try
                {
                    var checks = RiskySqlGuard.InspectScript(sql, eng, q => q);
                    worst = RiskySqlGuard.Worst(checks);
                }
                catch { threw = true; }
                Check($"畸形灌入不抛未捕获异常[{eng}]", !threw, sql.Length > 40 ? sql[..40] + "…" : sql);
            }
        }
        // 危险语义必须拦：畸形不等于放行——删表/清空语句在任一引擎下最坏档不得是 ok
        string[] dangerous = { "DROP TABLE users", "TRUNCATE TABLE users", "DELETE FROM users", "ALTER TABLE users DROP COLUMN c" };
        foreach (var eng in engines)
            foreach (var sql in dangerous)
            {
                var w = RiskySqlGuard.Worst(RiskySqlGuard.InspectScript(sql, eng, q => q));
                Check($"危险语句不放行[{eng}]", w.Level != "ok", sql);
            }
    }

    static void RunFuzzBeautifier()
    {
        string[] malformed =
        {
            "", ";;;", "SELECT", "SELECT FROM WHERE", "SELECT * FROM", "'''", "\"\"\"",
            new string('(', 5000), new string(')', 5000), "SELECT '未闭合",
            "SELECT /* 未闭合注释", "WITH " + string.Join(",", Enumerable.Range(0, 500).Select(i => $"t{i} AS (SELECT {i})")) + " SELECT 1",
        };
        foreach (var sql in malformed)
        {
            string? outSql = null;
            var threw = false;
            try { outSql = SqlBeautifier.Beautify(sql); }
            catch { threw = true; }
            Check($"美化器畸形不炸[{Math.Min(sql.Length, 12)}]", !threw, sql.Length > 30 ? sql[..30] + "…" : sql);
        }
    }

    // ── ② 连接配置机械遍历 ──
    static void RunProfileRoundtrip()
    {
        var rnd = new Random(20261207);   // 固定种子：可复现
        string[] weirdStrings =
        {
            "", " ", "普通名", "带空格 名", "引号\"名", "单引'号", "反斜\\杠", "emoji🚀", "换行\n名", "制表\t名",
            new string('长', 2000), "<script>alert(1)</script>", "'; DROP TABLE profiles; --", "\u0000\u0001", "中文«»𝕌𝕁",
        };
        for (int i = 0; i < 100; i++)
        {
            var p = new ConnectionProfile
            {
                Id = Guid.NewGuid().ToString(),
                DisplayName = weirdStrings[rnd.Next(weirdStrings.Length)],
                Engine = (DbEngine)rnd.Next(0, 8),
                Host = weirdStrings[rnd.Next(weirdStrings.Length)],
                Port = rnd.Next(1, 65536),
                User = weirdStrings[rnd.Next(weirdStrings.Length)],
                Database = weirdStrings[rnd.Next(weirdStrings.Length)],
                Group = weirdStrings[rnd.Next(weirdStrings.Length)],
                Starred = rnd.Next(2) == 0,
                Hidden = rnd.Next(2) == 0,
            };
            string json;
            try { json = JsonSerializer.Serialize(p); }
            catch (Exception ex) { Check("配置序列化不抛", false, ex.Message); continue; }
            ConnectionProfile? back = null;
            var threw = false;
            try { back = JsonSerializer.Deserialize<ConnectionProfile>(json); }
            catch (Exception ex) { threw = true; Check("配置反序列化不抛", false, ex.Message); }
            if (threw || back is null) continue;
            var ok = back.Id == p.Id && back.DisplayName == p.DisplayName && back.Engine == p.Engine
                  && back.Host == p.Host && back.Port == p.Port && back.User == p.User
                  && back.Database == p.Database && back.Group == p.Group
                  && back.Starred == p.Starred && back.Hidden == p.Hidden;
            Check($"配置往返一致轮{i:D3}", ok, p.DisplayName.Length > 20 ? "" : p.DisplayName);
        }
        // 损坏 JSON 不崩：截断/空/非对象/超长数组
        string[] corrupt = { "", "{", "[]", "null", "{\"Id\":", new string('[', 10000), "{\"Engine\":\"不是引擎\"}" };
        foreach (var bad in corrupt)
        {
            ConnectionProfile? back = null;
            var threw = false;
            try { back = JsonSerializer.Deserialize<ConnectionProfile>(bad); }
            catch { threw = true; }
            Check("损坏配置不崩（抛或空手而归）", threw || back is null, bad.Length > 20 ? bad[..20] + "…" : bad);
        }
    }

    // ── ③ 覆盖度量 ──
    static void RunCoverageMeter()
    {
        var root = ProjRoot();
        // 源码声明的 automationId 全集
        var declared = new HashSet<string>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(root, "Src"), "*.cs", SearchOption.AllDirectories))
        {
            var src = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(src, @"SetAutomationId\([^,]+,\s*""([\w\-]+)"""))
                declared.Add(m.Groups[1].Value);
            // 插值拼接（$\"GridCell_{rowIdx}_{i}\"）：取首个 { 之前的字面前缀，动态标识靠前缀命中
            foreach (Match m in Regex.Matches(src, @"SetAutomationId\([^,]+,\s*\$""([^""{]+)"))
                declared.Add(m.Groups[1].Value);
            // 常量锚点（public const string XxxId = "dlg-primary"）：变量赋值形式静态扫描纳入声明全集
            foreach (Match m in Regex.Matches(src, @"const string \w+\s*=\s*""([\w\-]+)"""))
                declared.Add(m.Groups[1].Value);
        }
        // XAML 声明（AutomationProperties.AutomationId="BtnLogo" 等）
        foreach (var f in Directory.EnumerateFiles(Path.Combine(root, "Src"), "*.xaml", SearchOption.AllDirectories))
        {
            var src = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(src, @"AutomationId=""([\w\-]+)"""))
                declared.Add(m.Groups[1].Value);
        }
        // 走查计划引用的 automationId 全集
        var referenced = new HashSet<string>();
        var planDir = Path.Combine(root, "Scripts");
        foreach (var f in Directory.EnumerateFiles(planDir, "ui-walk-plan-*.json"))
        {
            var txt = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(txt, @"""automationId""\s*:\s*""([^""]+)"""))
                referenced.Add(m.Groups[1].Value);
        }
        // 动态构造标识（运行时拼接，源码无字面量）：前缀在源码可查即算命中
        bool InSource(string id)
        {
            if (declared.Contains(id)) return true;
            var m = Regex.Match(id, @"^(.+?)_\d+$");
            if (m.Success && declared.Contains(m.Groups[1].Value)) return true;
            foreach (var d in declared) if (id.StartsWith(d)) return true;
            return false;
        }
        var stale = referenced.Where(r => !InSource(r)).ToList();
        Check("走查计划无漂移标识", stale.Count == 0, stale.Count > 0 ? "漂移: " + string.Join(",", stale.Take(5)) : $"引用{referenced.Count}全部可查");
        Check("覆盖度量出账（声明标识总量）", declared.Count >= referenced.Count, $"源码声明{declared.Count} / 走查引用{referenced.Count}");
    }

    static string ProjRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && d != null; i++, d = d.Parent!)
            if (File.Exists(Path.Combine(d.FullName, "Src", "TaoDBM.App", "MainWindow.xaml"))) return d.FullName;
        return AppContext.BaseDirectory;
    }
}
