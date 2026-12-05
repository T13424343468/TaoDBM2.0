using System;

namespace TaoDBM.Core;

/// <summary>
/// 自然语言问数的时间表达式按引擎出口（修红批4方言族：原「非 MySQL 一律拼标准 INTERVAL」
/// 对 SQL Server/SQLite 均非合法语法，「最近N天/昨天/上周/上个月」问法必报错）。
/// MySQL 与 PostgreSQL 维持原口径（既有测试锚定）；SQL Server/SQLite/Oracle 按各自方言生成。
/// </summary>
internal static class NLTimeExpr
{
    /// <summary>今天 0 点（当天起点）。</summary>
    public static string Today(DbEngine e) => e switch
    {
        DbEngine.MySQL => "CURDATE()",
        DbEngine.SqlServer => "CAST(GETDATE() AS DATE)",
        DbEngine.SQLite => "date('now','localtime')",
        DbEngine.Oracle => "TRUNC(CURRENT_DATE)",
        _ => "CURRENT_DATE",   // PostgreSQL 及 PG 兼容协议
    };

    /// <summary>N 天前（「最近N天」「上周」的起点）。</summary>
    public static string DaysAgo(DbEngine e, int n) => e switch
    {
        DbEngine.MySQL => $"NOW() - INTERVAL {n} DAY",
        DbEngine.SqlServer => $"DATEADD(DAY, -{n}, CAST(GETDATE() AS DATE))",
        DbEngine.SQLite => $"date('now','localtime','-{n} day')",
        DbEngine.Oracle => $"TRUNC(CURRENT_DATE) - {n}",
        _ => $"CURRENT_DATE - INTERVAL '{n} DAY'",
    };

    /// <summary>本月第一天（月初口径）。</summary>
    public static string MonthStart(DbEngine e) => e switch
    {
        DbEngine.MySQL => "DATE_FORMAT(CURDATE(), '%Y-%m-01')",
        DbEngine.SqlServer => "DATEFROMPARTS(YEAR(GETDATE()), MONTH(GETDATE()), 1)",
        DbEngine.SQLite => "date('now','localtime','start of month')",
        DbEngine.Oracle => "TRUNC(CURRENT_DATE, 'MM')",
        _ => "DATE_TRUNC('month', CURRENT_DATE)",
    };

    /// <summary>上个月第一天（与本月起点配对圈定上月区间）。</summary>
    public static string LastMonthStart(DbEngine e) => e switch
    {
        DbEngine.MySQL => "DATE_FORMAT(CURDATE(), '%Y-%m-01') - INTERVAL 1 MONTH",
        DbEngine.SqlServer => "DATEADD(MONTH, -1, DATEFROMPARTS(YEAR(GETDATE()), MONTH(GETDATE()), 1))",
        DbEngine.SQLite => "date('now','localtime','start of month','-1 month')",
        DbEngine.Oracle => "ADD_MONTHS(TRUNC(CURRENT_DATE, 'MM'), -1)",
        _ => "DATE_TRUNC('month', CURRENT_DATE) - INTERVAL '1 MONTH'",
    };

    /// <summary>今年第一天（年初口径）。</summary>
    public static string YearStart(DbEngine e) => e switch
    {
        DbEngine.MySQL => "DATE_FORMAT(CURDATE(), '%Y-01-01')",
        DbEngine.SqlServer => "DATEFROMPARTS(YEAR(GETDATE()), 1, 1)",
        DbEngine.SQLite => "date('now','localtime','start of year')",
        DbEngine.Oracle => "TRUNC(CURRENT_DATE, 'YYYY')",
        _ => "DATE_TRUNC('year', CURRENT_DATE)",
    };
}
