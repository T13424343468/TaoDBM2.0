using System.Text;
using System.Text.RegularExpressions;

namespace TaoDBM.Core;

/// <summary>AI 建表结果：Ok=能否生成；Sql=生成的 CREATE TABLE DDL（只读预览，人确认后才落库）；
/// Interpretation=人话解释；UnsupportedReason=解析失败原因（Ok=false 时给出）。</summary>
public sealed record AiTableResult(bool Ok, string Sql, string Interpretation, string? UnsupportedReason = null);

/// <summary>AI 建表规则层（随 AI 首包，2026-12-04 老板令「随包内置」）：中文自然语言描述 → 确定性解析成
/// CREATE TABLE DDL → 只读预览 → 人确认后才落库。规则层优先、禁思考链（与问库同口径）；
/// 解析不了的描述如实报原因，不猜测、不拼凑；DROP/TRUNCATE 等破坏性语句在生成闸与出口闸双重拦截，
/// 本层只可能产出 CREATE TABLE。</summary>
public static class AiTableDdl
{
    /// <summary>把中文建表描述解析成建表 DDL。engine 决定方言细节；兼容协议引擎归并到宿主方言。</summary>
    public static AiTableResult Build(string description, DbEngine engine)
    {
        var desc = (description ?? "").Trim();
        if (desc.Length == 0)
            return Fail("请先输入建表描述。");

        // 生成闸：破坏性语句一律拒绝（不区分大小写），AI 建表只做建新表这一件事
        if (Regex.IsMatch(desc, @"\b(drop|truncate)\b", RegexOptions.IgnoreCase))
            return Fail("AI 建表只支持建新表：描述里含 DROP/TRUNCATE 等破坏性语句，已拦截。");

        var family = Family(engine);
        if (family is null)
            return Fail($"{engine} 连接不支持 AI 建表，请改用关系型数据库连接。");
        var fam = family.Value;

        // 表名：「表名：xxx」或「创建 xxx 表」
        string? table = null;
        var mName = Regex.Match(desc, @"表名\s*[：:是]?\s*([A-Za-z_\u4e00-\u9fa5][\w\u4e00-\u9fa5]*)");
        if (!mName.Success)
            mName = Regex.Match(desc, @"(?:创建|新建|建)(?:一张|一个|个)?\s*([A-Za-z_\u4e00-\u9fa5][\w\u4e00-\u9fa5]*)\s*表");
        if (mName.Success) table = mName.Groups[1].Value;
        if (table is null || table.Length == 0)
            return Fail("没解析到表名：请写明「表名：xxx」或「创建 xxx 表」。");
        if (IsReserved(table))
            return Fail($"表名「{table}」是保留字，请换一个表名。");

        // 字段清单：「字段：…；…；…」（分号/逗号/换行分隔），每项「名称 类型 [长度] [主键] [自增] [非空] [唯一] [默认 x]」
        var mFields = Regex.Match(desc, @"字段\s*[：:]\s*(.+)$", RegexOptions.Singleline);
        if (!mFields.Success)
            return Fail("没解析到字段清单：请按「字段：名称 类型；名称 类型；…」描述，类型支持整数/长整数/短整数/文本/长文本/小数/金额/时间/日期/布尔/二进制/JSON。");
        var items = mFields.Groups[1].Value
            .Split(new[] { '；', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0 && !s.StartsWith("表名", StringComparison.Ordinal))
            .ToList();
        if (items.Count == 0)
            return Fail("字段清单是空的：请至少描述一个字段。");

        var defs = new List<string>();
        foreach (var (item, idx) in items.Select((v, i) => (v, i)))
        {
            var def = BuildColumn(item, idx + 1, fam);
            if (!def.Ok) return Fail(def.Error!);
            defs.Add(def.Sql!);
        }

        string qTable = QuoteCol(fam, table);
        var sb = new StringBuilder();
        sb.Append("CREATE TABLE ").Append(qTable).Append(" (\n  ");
        sb.Append(string.Join(",\n  ", defs));
        sb.Append("\n)");
        if (fam == FamilyKind.SqlServer) sb.Append(" ON [PRIMARY]");
        sb.Append(';');

        var sql = sb.ToString();

        // 出口闸：产物必须是 CREATE TABLE 且不含破坏性语句（防解析改动引入意外产物，双保险）
        if (!Regex.IsMatch(sql, @"^\s*CREATE\s+TABLE\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(sql, @"\b(drop|truncate|alter|insert|update|delete)\b", RegexOptions.IgnoreCase))
            return Fail("生成的语句没过出口校验，已放弃（请调整描述重试）。");

        return new AiTableResult(true, sql, $"已生成 {table} 的建表 DDL（{defs.Count} 列，方言：{engine}）。请核对预览，确认后落库。", null);
    }

    // ---------- 方言 ----------

    private enum FamilyKind { MySql, Pg, SqlServer, SQLite, Oracle }

    private static FamilyKind? Family(DbEngine engine) => engine switch
    {
        DbEngine.MySQL or DbEngine.OceanBase or DbEngine.PolarDB or DbEngine.Tdsql => FamilyKind.MySql,
        DbEngine.PostgreSQL or DbEngine.GaussDB or DbEngine.Kingbase => FamilyKind.Pg,
        DbEngine.SqlServer => FamilyKind.SqlServer,
        DbEngine.SQLite => FamilyKind.SQLite,
        DbEngine.Oracle or DbEngine.Dameng => FamilyKind.Oracle,
        _ => null,
    };

    private static string QuoteCol(FamilyKind f, string ident) => f switch
    {
        FamilyKind.MySql => "`" + ident.Replace("`", "") + "`",
        FamilyKind.SqlServer => "[" + ident.Replace("]", "") + "]",
        _ => "\"" + ident.Replace("\"", "") + "\"",
    };

    // ---------- 单列解析 ----------

    private static AiTableResult Fail(string error) => new(false, "", "", error);

    private static (bool Ok, string? Sql, string? Error) BuildColumn(string item, int ordinal, FamilyKind f)
    {
        var parts = item.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return (false, null, $"第 {ordinal} 个字段是空的。");
        var name = parts[0];
        if (!Regex.IsMatch(name, @"^[A-Za-z_\u4e00-\u9fa5][\w\u4e00-\u9fa5]*$"))
            return (false, null, $"第 {ordinal} 个字段名「{name}」不是合法标识符（字母/数字/下划线/中文，且不以数字开头）。");
        if (IsReserved(name))
            return (false, null, $"第 {ordinal} 个字段名「{name}」是保留字，请换一个字段名。");

        var rest = string.Join(' ', parts.Skip(1));

        // 默认值先摘出来，避免「默认 0」的数字被当成裸长度
        string? dft = null;
        var mDft = Regex.Match(rest, @"默认\s*([^\s；;]+)");
        if (mDft.Success) { dft = mDft.Groups[1].Value; rest = (rest.Remove(mDft.Index, mDft.Length) + " ").Trim(); }

        // 长度：括号式「文本(50)」或裸数字「文本 50」
        int? len = null;
        var mLen = Regex.Match(rest, @"[（(]\s*(\d+)\s*[)）]|\s(\d+)\b");
        if (mLen.Success)
        {
            len = int.Parse(mLen.Groups[1].Success ? mLen.Groups[1].Value : mLen.Groups[2].Value);
            rest = (rest.Remove(mLen.Index, mLen.Length) + " ").Trim();
        }

        string? type = null;
        foreach (var (kw, t) in TypeKeywords)
        {
            if (!rest.Contains(kw)) continue;
            type = t;
            rest = rest.Replace(kw, " ");
            break;
        }
        if (type is null)
            return (false, null, $"第 {ordinal} 个字段「{name}」的类型没认出来：支持 整数/长整数/短整数/文本/长文本/小数/金额/时间/日期/布尔/二进制/JSON。");

        bool pk = rest.Contains("主键");
        bool auto = rest.Contains("自增");
        bool notNull = rest.Contains("非空");
        bool unique = rest.Contains("唯一");

        string colType = TypeSql(f, type, len);
        var q = QuoteCol(f, name);

        // SQLite 自增主键固定写法：INTEGER PRIMARY KEY AUTOINCREMENT
        if (f == FamilyKind.SQLite && pk && auto)
            return (true, $"{q} INTEGER PRIMARY KEY AUTOINCREMENT", null);

        var sb = new StringBuilder();
        sb.Append(q).Append(' ').Append(colType);
        if (auto)
        {
            sb.Append(f switch
            {
                FamilyKind.MySql => " AUTO_INCREMENT",
                FamilyKind.SqlServer => " IDENTITY(1,1)",
                FamilyKind.Pg or FamilyKind.Oracle => " GENERATED BY DEFAULT AS IDENTITY",
                _ => "",
            });
        }
        if (pk) sb.Append(" PRIMARY KEY");
        if (notNull) sb.Append(" NOT NULL");
        if (unique) sb.Append(" UNIQUE");
        if (dft is not null)
        {
            var isNum = Regex.IsMatch(dft, @"^-?\d+(\.\d+)?$");
            var quoted = dft.StartsWith('\'') && dft.EndsWith('\'') && dft.Length >= 2;
            sb.Append(" DEFAULT ").Append(isNum || quoted ? dft : "'" + dft.Replace("'", "''") + "'");
        }
        return (true, sb.ToString(), null);
    }

    private static readonly (string Kw, string Type)[] TypeKeywords =
    {
        ("长整数", "bigint"), ("大整数", "bigint"), ("短整数", "smallint"), ("整数", "int"),
        ("长文本", "text"), ("字符串", "varchar"), ("字符", "varchar"), ("文本", "varchar"),
        ("金额", "money"), ("小数", "decimal"), ("数值", "decimal"), ("钱", "money"),
        ("日期时间", "datetime"), ("时间", "datetime"), ("日期", "date"),
        ("布尔", "bool"), ("是否", "bool"),
        ("二进制", "blob"), ("json", "json"), ("JSON", "json"),
    };

    private static string TypeSql(FamilyKind f, string type, int? len) => (f, type) switch
    {
        (_, "int") => f switch { FamilyKind.Pg => "INTEGER", FamilyKind.Oracle => "NUMBER(10)", FamilyKind.SQLite => "INTEGER", _ => "INT" },
        (_, "bigint") => f == FamilyKind.Oracle ? "NUMBER(19)" : "BIGINT",
        (_, "smallint") => f == FamilyKind.Oracle ? "NUMBER(5)" : "SMALLINT",
        (_, "varchar") => f switch
        {
            FamilyKind.SQLite => "TEXT",
            FamilyKind.SqlServer => $"NVARCHAR({len ?? 255})",
            FamilyKind.Oracle => $"VARCHAR2({len ?? 255})",
            _ => $"VARCHAR({len ?? 255})",
        },
        (_, "text") => f switch
        {
            FamilyKind.SqlServer => "NVARCHAR(MAX)",
            FamilyKind.Oracle => "CLOB",
            _ => "TEXT",
        },
        (_, "decimal") => f switch
        {
            FamilyKind.SQLite => "NUMERIC",
            FamilyKind.Oracle => $"NUMBER({len ?? 12},2)",
            _ => $"DECIMAL({len ?? 12},2)",
        },
        (_, "money") => f switch
        {
            FamilyKind.SQLite => "NUMERIC",
            FamilyKind.Oracle => "NUMBER(12,2)",
            FamilyKind.Pg => "NUMERIC(12,2)",
            _ => "DECIMAL(12,2)",
        },
        (_, "datetime") => f switch
        {
            FamilyKind.Pg => "TIMESTAMP",
            FamilyKind.SqlServer => "DATETIME2",
            FamilyKind.Oracle => "TIMESTAMP",
            _ => "DATETIME",
        },
        (_, "date") => "DATE",
        (_, "bool") => f switch
        {
            FamilyKind.MySql => "TINYINT(1)",
            FamilyKind.Pg => "BOOLEAN",
            FamilyKind.SqlServer => "BIT",
            FamilyKind.Oracle => "NUMBER(1)",
            _ => "INTEGER",
        },
        (_, "blob") => f switch
        {
            FamilyKind.Pg => "BYTEA",
            FamilyKind.SqlServer => "VARBINARY(MAX)",
            _ => "BLOB",
        },
        (_, "json") => f switch
        {
            FamilyKind.MySql => "JSON",
            FamilyKind.Pg => "JSONB",
            FamilyKind.SqlServer => "NVARCHAR(MAX)",
            FamilyKind.Oracle => "CLOB",
            _ => "TEXT",
        },
        _ => "TEXT",
    };

    private static bool IsReserved(string ident) =>
        Regex.IsMatch(ident, @"^(drop|truncate|alter|delete|update|insert|select|table|database|schema)$", RegexOptions.IgnoreCase);
}
