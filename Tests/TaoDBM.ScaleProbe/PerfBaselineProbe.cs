using System.Diagnostics;
using TaoDBM.Core;

// 性能基线探针（2026-12-04 老板令：性能基线批）——首轮只记数不判红，立基线供后续对照。
// 三项：P1 大表滚动（10 万行 SQLite 真库建表→翻到底→回顶）、P2 大结果集流式渲染（5 万行 SELECT 全量出）。
// 启动时长属 UI 进程口径，由走查计划 ev-perf 账落（此处为引擎侧两项）。
// 用法：dotnet run -c Release --project Tests/TaoDBM.ScaleProbe -- perf-baseline <sqlite文件路径>
// 落账：stdout 逐行 [perf] key=value，走查侧抓取归 ev-perf 账。

public static class PerfBaselineProbe
{
    public static int Run(string[] args)
    {
        var dbPath = args.Length > 0 ? args[0] : "perf-baseline.db";
        var sw = Stopwatch.StartNew();

        var profile = new ConnectionProfile
        {
            DisplayName = "perf-baseline",
            Engine = DbEngine.SQLite,
            Database = dbPath,
        };
        using var prov = ProviderFactory.Create(profile);
        prov.TestConnection().GetAwaiter().GetResult();

        // P1 准备：10 万行表（分批 INSERT，每批 1000）
        prov.Execute(dbPath, "DROP TABLE IF EXISTS perf_big").GetAwaiter().GetResult();
        prov.Execute(dbPath, "CREATE TABLE perf_big (id INTEGER PRIMARY KEY, name TEXT, val REAL, pad TEXT)").GetAwaiter().GetResult();
        var buildSw = Stopwatch.StartNew();
        for (int batch = 0; batch < 100; batch++)
        {
            var sb = new System.Text.StringBuilder("INSERT INTO perf_big (name, val, pad) VALUES ");
            for (int i = 0; i < 1000; i++)
            {
                int n = batch * 1000 + i;
                if (i > 0) sb.Append(',');
                sb.Append($"('row{n}',{n % 10000}.5,'{n:D8}')");
            }
            prov.Execute(dbPath, sb.ToString()).GetAwaiter().GetResult();
        }
        Console.WriteLine($"[perf] build_100k_rows_s={buildSw.Elapsed.TotalSeconds:0.00}");

        // P1 大表滚动：分页翻到底（每页 500 行，模拟滚动浏览），再回顶
        var scrollSw = Stopwatch.StartNew();
        long downRows = 0, upRows = 0;
        for (int offset = 0; offset < 100000; offset += 500)
        {
            var rs = prov.Execute(dbPath, $"SELECT id, name, val, pad FROM perf_big LIMIT 500 OFFSET {offset}").GetAwaiter().GetResult();
            downRows += rs.Sum(t => t.Rows.Count);
        }
        for (int offset = 99500; offset >= 0; offset -= 500)
        {
            var rs = prov.Execute(dbPath, $"SELECT id, name, val, pad FROM perf_big LIMIT 500 OFFSET {offset}").GetAwaiter().GetResult();
            upRows += rs.Sum(t => t.Rows.Count);
        }
        scrollSw.Stop();
        Console.WriteLine($"[perf] scroll_100k_total={downRows}");
        Console.WriteLine($"[perf] scroll_100k_total_s={scrollSw.Elapsed.TotalSeconds:0.00} down={downRows} up={upRows}");

        // P2 大结果集流式渲染：5 万行全量流出（引擎 5000 行护栏生效，单条 SELECT 只回 5000 行，
        // 故按 500 行分页流式拉全量，走产品真实 Execute 路径，口径=全量流出 5 万行）
        var streamSw = Stopwatch.StartNew();
        long streamRows = 0;
        for (int offset = 0; offset < 50000; offset += 500)
        {
            var rsBig = prov.Execute(dbPath, $"SELECT id, name, val, pad FROM perf_big LIMIT 500 OFFSET {offset}").GetAwaiter().GetResult();
            streamRows += rsBig.Sum(t => t.Rows.Count);
        }
        streamSw.Stop();
        Console.WriteLine($"[perf] stream_50k_total={streamRows}");
        Console.WriteLine($"[perf] stream_50k_total_s={streamSw.Elapsed.TotalSeconds:0.00}");

        Console.WriteLine($"[perf] total_s={sw.Elapsed.TotalSeconds:0.00}");
        return 0;
    }
}
