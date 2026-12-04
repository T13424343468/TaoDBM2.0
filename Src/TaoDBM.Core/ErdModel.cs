using System.Text.Json;

namespace TaoDBM.Core;

/// <summary>ER 图：一张实体表的框（名称、列、画布位置）。</summary>
public class ErdTable
{
    public string Name { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public List<ErdColumn> Columns { get; set; } = new();
}

public class ErdColumn
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool IsKey { get; set; }
}

/// <summary>关系线端点符号（批次五格3，2026-11-23）：鸦爪（多端）/ 圆圈（可选）/ 双线（强制一）。</summary>
public enum ErdEdgeSymbol
{
    None,
    CrowFoot,
    Circle,
    DoubleLine,
}

/// <summary>表间关系（推断或手加）：from 表.fromCol → to 表主键。端点符号随基数自动标注（N 端鸦爪、1 端双线），可手改。</summary>
public class ErdEdge
{
    public string FromTable { get; set; } = "";
    public string FromCol { get; set; } = "";
    public string ToTable { get; set; } = "";
    // 批8：补目标列——真库外键/SQL 导入可得 ref_column；为空时回落目标表主键列
    public string ToCol { get; set; } = "";
    public ErdEdgeSymbol FromSymbol { get; set; } = ErdEdgeSymbol.None;
    public ErdEdgeSymbol ToSymbol { get; set; } = ErdEdgeSymbol.None;
}

/// <summary>整张图；JSON 持久化可往返。</summary>
public class ErdModel
{
    public List<ErdTable> Tables { get; set; } = new();
    public List<ErdEdge> Edges { get; set; } = new();

    private static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>由表结构建框；x/y 由布局器分配。</summary>
    public static ErdTable FromSpecs(string table, List<ColumnSpec> cols) => new()
    {
        Name = table,
        Columns = cols.Select(c => new ErdColumn { Name = c.Name, Type = c.DataType, IsKey = c.IsKey }).ToList(),
    };

    /// <summary>网格布局：每行 4 个，间距 300x260。</summary>
    public static void AutoLayout(ErdModel m)
    {
        for (int i = 0; i < m.Tables.Count; i++)
        {
            m.Tables[i].X = (i % 4) * 300 + 40;
            m.Tables[i].Y = (i / 4) * 260 + 40;
        }
    }

    /// <summary>按命名约定推断关系：外键列 user_id / userId → 表 user(s) 的主键 id。</summary>
    public static List<ErdEdge> InferEdges(ErdModel m)
    {
        var edges = new List<ErdEdge>();
        var byName = m.Tables.Select(t => (t.Name, t)).ToDictionary(p => p.Name, p => p.t, StringComparer.OrdinalIgnoreCase);
        foreach (var t in m.Tables)
        {
            foreach (var c in t.Columns)
            {
                if (c.IsKey) continue;
                var stem = c.Name.EndsWith("_id", StringComparison.OrdinalIgnoreCase) ? c.Name[..^3]
                    : c.Name.EndsWith("Id", StringComparison.OrdinalIgnoreCase) ? c.Name[..^2] : null;
                if (string.IsNullOrEmpty(stem)) continue;
                // 目标表：单数 / 复数两种形式
                var target = byName.ContainsKey(stem) ? stem
                    : byName.ContainsKey(stem + "s") ? stem + "s"
                    : null;
                if (target is null) continue;
                var targetTable = byName[target];
                // 目标表需有 id 主键列
                if (!targetTable.Columns.Any(p => p.IsKey && p.Name.Equals("id", StringComparison.OrdinalIgnoreCase))) continue;
                if (target.Equals(t.Name, StringComparison.OrdinalIgnoreCase)) continue; // 自引用跳过（避免自环线）
                if (edges.Any(e => e.FromTable == t.Name && e.FromCol == c.Name)) continue;
                edges.Add(new ErdEdge { FromTable = t.Name, FromCol = c.Name, ToTable = targetTable.Name, FromSymbol = ErdEdgeSymbol.CrowFoot, ToSymbol = ErdEdgeSymbol.DoubleLine });
            }
        }
        return edges;
    }

    /// <summary>
    /// 深度推断（对账表第七章「逆向建模升级」收口）：命名约定之外，优先采用真库外键清单
    /// （ObjectTreeCatalog.ListForeignKeys 的查询结果行：table_name / column_name / ref_table / ref_column），
    /// 命中即建边并去重；命名约定只补真值未覆盖的边。多表关系边全量保留，不设上限。
    /// </summary>
    public static List<ErdEdge> InferEdgesDeep(ErdModel m, IReadOnlyList<object?[]>? fkRows)
    {
        var edges = new List<ErdEdge>();
        var byName = m.Tables.Select(t => (t.Name, t)).ToDictionary(p => p.Name, p => p.t, StringComparer.OrdinalIgnoreCase);
        if (fkRows is not null)
        {
            foreach (var row in fkRows)
            {
                if (row.Length < 3) continue;
                string tbl = row[0]?.ToString() ?? "";
                string col = row[1]?.ToString() ?? "";
                string refTbl = row[2]?.ToString() ?? "";
                string refCol = row.Length > 3 ? row[3]?.ToString() ?? "" : "";
                if (tbl.Length == 0 || refTbl.Length == 0) continue;
                if (!byName.ContainsKey(tbl) || !byName.ContainsKey(refTbl)) continue;
                if (refTbl.Equals(tbl, StringComparison.OrdinalIgnoreCase)) continue; // 自引用跳过
                if (edges.Any(e => e.FromTable.Equals(tbl, StringComparison.OrdinalIgnoreCase)
                    && e.FromCol.Equals(col, StringComparison.OrdinalIgnoreCase))) continue;
                edges.Add(new ErdEdge { FromTable = byName[tbl].Name, FromCol = col, ToTable = byName[refTbl].Name, ToCol = refCol, FromSymbol = ErdEdgeSymbol.CrowFoot, ToSymbol = ErdEdgeSymbol.DoubleLine });
            }
        }
        // 命名约定补边：只补真值未覆盖的（按 FromTable+FromCol 去重）
        foreach (var e in InferEdges(m))
            if (!edges.Any(x => x.FromTable.Equals(e.FromTable, StringComparison.OrdinalIgnoreCase)
                && x.FromCol.Equals(e.FromCol, StringComparison.OrdinalIgnoreCase)))
                edges.Add(e);
        return edges;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Opt);

    public static ErdModel? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<ErdModel>(json); }
        catch { return null; }
    }
}
