using System.Reflection;

namespace TaoDBM.Core;

/// <summary>问库运行时：进程内共享的问答记忆（阶段 0 喂养通路的载体）。
/// 首次使用时从内嵌种子播种（B1B2 158 题＋B3B4 231 题投喂集，cron 21 题先于接线入库）；
/// 之后记忆随用户确认自成长（Record/Confirm 人工闸），落盘在用户数据根 qa/ 下。</summary>
public static class QaRuntime
{
    static readonly object _lock = new();
    static QaMemoryStore? _memory;

    /// <summary>喂忆落盘路径（TaoPaths 数据根 qa/qa-memory.jsonl，随 TaoPaths 根回退规则走）。</summary>
    public static string MemoryPath => TaoPaths.FilePathIn("qa", "qa-memory.jsonl");

    /// <summary>进程内共享记忆；首次访问播种，之后同一实例复用（线程安全）。</summary>
    public static QaMemoryStore Memory
    {
        get
        {
            lock (_lock)
            {
                if (_memory is null)
                {
                    _memory = QaMemoryStore.Load(MemoryPath);
                    SeedIfEmpty(_memory);
                }
                return _memory;
            }
        }
    }

    /// <summary>空记忆才播种（首启一次）；种子来自内嵌资源，坏行跳过不中断，与 LoadSeed 口径一致。</summary>
    public static void SeedIfEmpty(QaMemoryStore store)
    {
        if (store.Count > 0) return;
        foreach (var name in new[] { "B1B2-Seed.jsonl", "B3B4-Seed.jsonl" })
        {
            var stream = typeof(QaRuntime).Assembly.GetManifestResourceStream($"TaoDBM.Core.Feeding.{name}");
            if (stream is null) continue; // 种子缺失不致命：记忆为空时全部走规则层/拒答层
            var tmp = Path.Combine(Path.GetTempPath(), "taodbm_seed_" + name);
            using (stream)
            using (var f = File.Create(tmp))
                stream.CopyTo(f);
            QaFeedingLoader.LoadSeed(store, tmp, name.Split('-')[0]);
            try { File.Delete(tmp); } catch (Exception ex) { AppLog.Debug($"[问库] 记忆临时文件清理失败：{ex.Message}"); }   // 审查黄2：静默补痕，清理失败不影响功能
        }
    }

    /// <summary>内嵌种子资源是否齐全（自检用：LogicTest 与启动冒烟共用）。</summary>
    public static bool SeedsEmbedded()
    {
        var asm = typeof(QaRuntime).Assembly;
        return asm.GetManifestResourceStream("TaoDBM.Core.Feeding.B1B2-Seed.jsonl") is not null
            && asm.GetManifestResourceStream("TaoDBM.Core.Feeding.B3B4-Seed.jsonl") is not null;
    }
}
