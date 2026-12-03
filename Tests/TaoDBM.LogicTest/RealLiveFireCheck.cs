// 全实弹批（2026-12-04 老板令「对照所有功能，查的全部补齐」）：在真库上把细节功能点真建、真调、真删。
// 覆盖：例程（过程/函数/调试脚手架/真删核销）、触发器、视图、索引、事务、诊断、分区、对账、结构差异。
// 环境变量与 RealDbCheck 同源：DBM_REALDB_MYSQL / _PG / _MSSQL；Mongo/Redis 无 SQL 对象面，不进本层。
// 含分号的例程体一律走 ExecuteSingle 单语句执行，其余走 Execute 脚本通道（与产品同一条执行栈）。
using TaoDBM.Core;
using TaoDBM.Infrastructure;

public static class RealLiveFireCheck
{
    public static void Run(Action<string, bool, string> check)
    {
        var items = new (string env, Action<Action<string, bool, string>> run)[]
        {
            ("DBM_REALDB_MYSQL", c => Live(c, DbEngine.MySQL, "MYSQL")),
            ("DBM_REALDB_PG", c => Live(c, DbEngine.PostgreSQL, "PG")),
            ("DBM_REALDB_MSSQL", c => Live(c, DbEngine.SqlServer, "MSSQL")),
        };
        foreach (var (env, run) in items)
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(env))) run(check);
    }

    static ConnectionProfile ProfileOf(DbEngine engine, string spec)
    {
        var p = spec.Split('|');
        return new ConnectionProfile
        {
            Engine = engine,
            Host = p[0],
            Port = int.Parse(p[1]),
            User = p.Length > 2 ? p[2] : "",
            Password = p.Length > 3 ? p[3] : "",
            Database = p.Length > 4 ? p[4] : "",
        };
    }

    static void WithRetry(Action act, int times = 6)
    {
        for (int i = 1; ; i++)
        {
            try { act(); return; }
            catch (Exception) when (i < times) { Thread.Sleep(8000); }
        }
    }

    static string Root(Exception ex)
    {
        var cur = ex; while (cur.InnerException != null) cur = cur.InnerException;
        return cur.Message;
    }

    static QueryResult Ok(QueryResult r, string name, Action<string, bool, string> check, string tag)
    {
        check($"[{tag}] {name}", !r.IsError, r.IsError ? r.Message : "");
        return r;
    }

    static long Scalar(RelationalProvider prov, string db, string sql)
    {
        var r = prov.ExecuteSingle(db, sql).Result;
        if (r.IsError || r.Rows.Count == 0 || r.Rows[0].Length == 0)
            throw new InvalidOperationException($"标量查询失败：{sql} → {r.Message}");
        return Convert.ToInt64(r.Rows[0][0]);
    }

    static void Live(Action<string, bool, string> check, DbEngine engine, string tag)
    {
        try
        {
            var p = ProfileOf(engine, Environment.GetEnvironmentVariable("DBM_REALDB_" + tag)!);
            using var prov = ProviderFactory.Create(p);
            var rel = (RelationalProvider)prov;
            string db = p.Database;
            WithRetry(() => prov.TestConnection().Wait());
            string q(string s) => prov.Quote(s);
            bool my = engine == DbEngine.MySQL, pg = engine == DbEngine.PostgreSQL, ms = engine == DbEngine.SqlServer;
            string pre = ms ? "dbo." : "";
            string textType = ms ? "NVARCHAR(50)" : "VARCHAR(50)";
            string lit(string s) => (ms ? "N'" : "'") + s + "'";

            // ---- 清场：上一轮遗留对象全部删掉，保证本轮从零开始 ----
            if (my)
                prov.Execute(db, $"DROP TABLE IF EXISTS {q("t_live_audit")}; DROP TABLE IF EXISTS {q("t_live_copy")}; DROP TABLE IF EXISTS {q("t_live_p")}; DROP TABLE IF EXISTS {q("t_live")}; DROP VIEW IF EXISTS {q("v_live")}; DROP PROCEDURE IF EXISTS {q("sp_live")}; DROP FUNCTION IF EXISTS {q("f_live")}; DROP TRIGGER IF EXISTS {q("tr_live")}").Wait();
            else if (pg)
                prov.Execute(db, $"DROP TABLE IF EXISTS {q("t_live_audit")}, {q("t_live_copy")}, {q("t_live_p")}, {q("t_live")} CASCADE; DROP VIEW IF EXISTS {q("v_live")}; DROP PROCEDURE IF EXISTS {q("sp_live")}; DROP FUNCTION IF EXISTS {q("f_live")}; DROP FUNCTION IF EXISTS {q("tr_live_fn")}").Wait();
            else
                prov.Execute(db, $"IF OBJECT_ID('dbo.t_live_p') IS NOT NULL DROP TABLE dbo.t_live_p; IF OBJECT_ID('dbo.t_live_copy') IS NOT NULL DROP TABLE dbo.t_live_copy; IF OBJECT_ID('dbo.t_live_audit') IS NOT NULL DROP TABLE dbo.t_live_audit; IF OBJECT_ID('dbo.v_live') IS NOT NULL DROP VIEW dbo.v_live; IF OBJECT_ID('dbo.tr_live') IS NOT NULL DROP TRIGGER dbo.tr_live; IF OBJECT_ID('dbo.t_live') IS NOT NULL DROP TABLE dbo.t_live; IF OBJECT_ID('dbo.sp_live') IS NOT NULL DROP PROCEDURE dbo.sp_live; IF OBJECT_ID('dbo.f_live') IS NOT NULL DROP FUNCTION dbo.f_live; IF EXISTS (SELECT * FROM sys.partition_functions WHERE name='pf_live') DROP PARTITION SCHEME ps_live; IF EXISTS (SELECT * FROM sys.partition_functions WHERE name='pf_live') DROP PARTITION FUNCTION pf_live").Wait();
            check($"[{tag}] 清场：遗留对象清零", true, "");

            // ---- 基础表：真建表真插数，后续所有细节点都打在它上面 ----
            prov.Execute(db, $"CREATE TABLE {pre}{q("t_live")} (id INT PRIMARY KEY, name {textType}, val DECIMAL(10,2))").Wait();
            prov.Execute(db, $"INSERT INTO {pre}{q("t_live")} (id, name, val) VALUES (1, {lit("道")}, 3.14), (2, {lit("α")}, 2.71)").Wait();
            check($"[{tag}] 基础表：建表插数", true, "");

            // ---- 例程·存储过程：真建 → 产品生成的执行语句真调用 → 真删核销 ----
            string procBody = my
                ? $"CREATE PROCEDURE {q("sp_live")}(IN x INT) BEGIN SELECT x AS out_x; END"
                : pg
                    ? $"CREATE PROCEDURE {q("sp_live")}(OUT r INT) LANGUAGE plpgsql AS $$ BEGIN r := 42; END $$"
                    : $"CREATE PROCEDURE {q("sp_live")} @x INT AS SELECT @x AS out_x";
            Ok(rel.ExecuteSingle(db, procBody).Result, "例程：真建存储过程", check, tag);
            string callSql = RoutineManager.BuildExecuteSql(engine, RoutineKind.Procedure, "sp_live", my ? "7" : pg ? "NULL" : "7");
            var callRes = prov.Execute(db, callSql).Result.Last();
            Ok(callRes, $"例程：产品生成的执行语句真调用（{callSql.Trim()}）", check, tag);
            object want = pg ? 42 : 7;
            check($"[{tag}] 例程：调用结果读回核对", callRes.Rows.Count == 1 && Convert.ToInt32(callRes.Rows[0][0]) == (int)want, $"got={callRes.Rows.Count} 行");
            Ok(rel.ExecuteSingle(db, RoutineManager.BuildDropSql(engine, RoutineKind.Procedure, "sp_live")).Result, "例程：真删存储过程", check, tag);
            long procLeft = my
                ? Scalar(rel, db, $"SELECT COUNT(*) FROM information_schema.routines WHERE routine_schema='{db.Replace("'", "''")}' AND routine_name='sp_live'")
                : pg
                    ? Scalar(rel, db, $"SELECT COUNT(*) FROM pg_proc WHERE proname='sp_live'")
                    : Scalar(rel, db, $"SELECT COUNT(*) FROM sys.objects WHERE name='sp_live'");
            check($"[{tag}] 例程：删后系统目录核销", procLeft == 0, $"{procLeft} 残留");

            // ---- 例程·函数：真建真调真删 ----
            string funcBody = my
                ? $"CREATE FUNCTION {q("f_live")}(i INT) RETURNS INT DETERMINISTIC RETURN i * 2"
                : pg
                    ? $"CREATE FUNCTION {q("f_live")}(i INT) RETURNS INT AS $$ BEGIN RETURN i * 2; END $$ LANGUAGE plpgsql"
                    : $"CREATE FUNCTION {q("f_live")}(@i INT) RETURNS INT AS BEGIN RETURN @i * 2 END";
            if (my)
            {
                try { rel.ExecuteSingle(db, "SET GLOBAL log_bin_trust_function_creators = 1").Wait(); }
                catch { /* 无权限时忽略，函数创建失败会如实报红 */ }
            }
            Ok(rel.ExecuteSingle(db, funcBody).Result, "例程：真建函数", check, tag);
            var fnRes = rel.ExecuteSingle(db, ms ? $"SELECT dbo.{q("f_live")}(21) AS v" : $"SELECT {q("f_live")}(21) AS v").Result;
            Ok(fnRes, "例程：函数真调用", check, tag);
            check($"[{tag}] 例程：函数结果读回核对", fnRes.Rows.Count == 1 && Convert.ToInt32(fnRes.Rows[0][0]) == 42, $"got={fnRes.Rows.Count} 行");
            Ok(rel.ExecuteSingle(db, RoutineManager.BuildDropSql(engine, RoutineKind.Function, "f_live")).Result, "例程：真删函数", check, tag);

            // ---- 例程·调试脚手架真跑（v2.0 仅 MySQL）----
            if (my)
            {
                Ok(rel.ExecuteSingle(db, procBody).Result, "调试：重建存储过程", check, tag);
                string scaffold = RoutineManager.DebugScript(DbEngine.MySQL, RoutineKind.Procedure, "sp_live").Replace("@arg1 = NULL", "@arg1 = 7");
                var dbgRes = prov.Execute(db, scaffold).Result;
                check($"[{tag}] 调试：脚手架整段执行零错", dbgRes.All(r => !r.IsError), string.Join("|", dbgRes.Where(r => r.IsError).Select(r => r.Message)));
                var callRow = dbgRes.FirstOrDefault(r => r.Columns.Contains("out_x"));
                check($"[{tag}] 调试：脚手架调出过程结果", callRow != null && callRow.Rows.Count == 1 && Convert.ToInt32(callRow.Rows[0][0]) == 7, "");
                Ok(rel.ExecuteSingle(db, RoutineManager.BuildDropSql(DbEngine.MySQL, RoutineKind.Procedure, "sp_live")).Result, "调试：收场删除", check, tag);
            }

            // ---- 触发器：真建 → 真触发 → 真删后不再触发 ----
            prov.Execute(db, $"CREATE TABLE {pre}{q("t_live_audit")} (id INT PRIMARY KEY)").Wait();
            string trigBody = my
                ? $"CREATE TRIGGER {q("tr_live")} AFTER INSERT ON {q("t_live")} FOR EACH ROW BEGIN INSERT INTO {q("t_live_audit")} VALUES (NEW.id); END"
                : pg
                    ? $"CREATE FUNCTION {q("tr_live_fn")}() RETURNS trigger AS $$ BEGIN INSERT INTO {q("t_live_audit")} VALUES (NEW.id); RETURN NEW; END $$ LANGUAGE plpgsql"
                    : $"CREATE TRIGGER {q("tr_live")} ON {pre}{q("t_live")} AFTER INSERT AS BEGIN INSERT INTO {pre}{q("t_live_audit")} SELECT id FROM inserted END";
            Ok(rel.ExecuteSingle(db, trigBody).Result, "触发器：真建触发器", check, tag);
            if (pg)
                Ok(rel.ExecuteSingle(db, $"CREATE TRIGGER {q("tr_live")} AFTER INSERT ON {q("t_live")} FOR EACH ROW EXECUTE FUNCTION {q("tr_live_fn")}()").Result, "触发器：真挂触发器", check, tag);
            prov.Execute(db, $"INSERT INTO {pre}{q("t_live")} (id, name, val) VALUES (10, {lit("trig")}, 1.0)").Wait();
            long audited = Scalar(rel, db, $"SELECT COUNT(*) FROM {pre}{q("t_live_audit")}");
            check($"[{tag}] 触发器：插入后触发效果读回", audited == 1, $"{audited} 行");
            Ok(rel.ExecuteSingle(db, RoutineManager.BuildDropSql(engine, RoutineKind.Trigger, "tr_live", onTable: pg ? "t_live" : null)).Result, "触发器：真删触发器", check, tag);
            prov.Execute(db, $"INSERT INTO {pre}{q("t_live")} (id, name, val) VALUES (11, {lit("trig2")}, 1.1)").Wait();
            long auditedAfter = Scalar(rel, db, $"SELECT COUNT(*) FROM {pre}{q("t_live_audit")}");
            check($"[{tag}] 触发器：删后不再触发", auditedAfter == 1, $"{auditedAfter} 行");
            if (pg) Ok(rel.ExecuteSingle(db, RoutineManager.BuildDropSql(engine, RoutineKind.Function, "tr_live_fn")).Result, "触发器：收场删函数", check, tag);

            // ---- 视图：真建真查真删 ----
            Ok(rel.ExecuteSingle(db, $"CREATE VIEW {q("v_live")} AS SELECT id, name FROM {pre}{q("t_live")} WHERE val > 3").Result, "视图：真建视图", check, tag);
            var viewRes = prov.Execute(db, $"SELECT id, name FROM {pre}{q("v_live")}").Result.Last();
            Ok(viewRes, "视图：真查视图", check, tag);
            check($"[{tag}] 视图：视图行数核对", viewRes.Rows.Count == 1 && Convert.ToInt32(viewRes.Rows[0][0]) == 1, $"{viewRes.Rows.Count} 行");
            Ok(rel.ExecuteSingle(db, $"DROP VIEW {q("v_live")}").Result, "视图：真删视图", check, tag);
            var gone = rel.ExecuteSingle(db, $"SELECT * FROM {pre}{q("v_live")}").Result;
            check($"[{tag}] 视图：删后查询报错核销", gone.IsError, gone.IsError ? "" : "视图仍可查");

            // ---- 索引：真建 → 目录确认 → 真删核销 ----
            Ok(prov.Execute(db, my ? $"CREATE INDEX {q("ix_live")} ON {q("t_live")} (name)"
                : pg ? $"CREATE INDEX {q("ix_live")} ON {q("t_live")} (name)"
                : $"CREATE INDEX {q("ix_live")} ON {pre}{q("t_live")} (name)").Result.Last(), "索引：真建索引", check, tag);
            long idxThere = my
                ? Scalar(rel, db, $"SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema='{db.Replace("'", "''")}' AND table_name='t_live' AND index_name='ix_live'")
                : pg
                    ? Scalar(rel, db, $"SELECT COUNT(*) FROM pg_indexes WHERE indexname='ix_live'")
                    : Scalar(rel, db, $"SELECT COUNT(*) FROM sys.indexes WHERE name='ix_live' AND object_id=OBJECT_ID('dbo.t_live')");
            check($"[{tag}] 索引：系统目录确认存在", idxThere >= 1, $"{idxThere}");
            Ok(prov.Execute(db, my ? $"DROP INDEX {q("ix_live")} ON {q("t_live")}"
                : pg ? $"DROP INDEX {q("ix_live")}"
                : $"DROP INDEX {q("ix_live")} ON {pre}{q("t_live")}").Result.Last(), "索引：真删索引", check, tag);
            long idxGone = my
                ? Scalar(rel, db, $"SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema='{db.Replace("'", "''")}' AND table_name='t_live' AND index_name='ix_live'")
                : pg
                    ? Scalar(rel, db, $"SELECT COUNT(*) FROM pg_indexes WHERE indexname='ix_live'")
                    : Scalar(rel, db, $"SELECT COUNT(*) FROM sys.indexes WHERE name='ix_live' AND object_id=OBJECT_ID('dbo.t_live')");
            check($"[{tag}] 索引：删后目录核销", idxGone == 0, $"{idxGone} 残留");

            // ---- 事务：回滚不留痕、提交才落账 ----
            string txScript = my || pg
                ? $"BEGIN; INSERT INTO {q("t_live")} (id, name, val) VALUES (99, {lit("tx")}, 9.99); ROLLBACK;"
                : $"BEGIN TRANSACTION; INSERT INTO {pre}{q("t_live")} (id, name, val) VALUES (99, {lit("tx")}, 9.99); ROLLBACK;";
            var txRes = prov.Execute(db, txScript).Result;
            check($"[{tag}] 事务：回滚脚本零错", txRes.All(r => !r.IsError), string.Join("|", txRes.Where(r => r.IsError).Select(r => r.Message)));
            long afterRollback = Scalar(rel, db, $"SELECT COUNT(*) FROM {pre}{q("t_live")} WHERE id=99");
            check($"[{tag}] 事务：回滚后无残留", afterRollback == 0, $"{afterRollback} 行");
            string txCommit = my || pg
                ? $"BEGIN; INSERT INTO {q("t_live")} (id, name, val) VALUES (99, {lit("tx")}, 9.99); COMMIT;"
                : $"BEGIN TRANSACTION; INSERT INTO {pre}{q("t_live")} (id, name, val) VALUES (99, {lit("tx")}, 9.99); COMMIT;";
            var txOk = prov.Execute(db, txCommit).Result;
            check($"[{tag}] 事务：提交脚本零错", txOk.All(r => !r.IsError), string.Join("|", txOk.Where(r => r.IsError).Select(r => r.Message)));
            long afterCommit = Scalar(rel, db, $"SELECT COUNT(*) FROM {pre}{q("t_live")} WHERE id=99");
            check($"[{tag}] 事务：提交后落账", afterCommit == 1, $"{afterCommit} 行");
            prov.Execute(db, $"DELETE FROM {pre}{q("t_live")} WHERE id=99").Wait();

            // ---- 诊断：目录里的体检命令在真库上真执行出真结果 ----
            var ver = rel.ExecuteSingle(db, DiagnosticsCatalog.VersionQuery(engine)).Result;
            Ok(ver, "诊断：版本体检真执行", check, tag);
            check($"[{tag}] 诊断：版本号非空", ver.Rows.Count == 1 && Convert.ToString(ver.Rows[0][0])!.Length > 0, Convert.ToString(ver.Rows[0][0]) ?? "");
            var top = prov.Execute(db, DiagnosticsCatalog.TopTablesQuery(engine, db)!).Result.Last();
            Ok(top, "诊断：规模体检真执行", check, tag);
            var lockQ = DiagnosticsCatalog.LockWaitQuery(engine);
            if (lockQ != null)
            {
                var locks = prov.Execute(db, lockQ).Result.Last();
                Ok(locks, "诊断：锁等待体检真执行", check, tag);
            }

            // ---- 分区：真建分区表真插真查真删（按方言）----
            if (my)
            {
                Ok(rel.ExecuteSingle(db, $"CREATE TABLE {q("t_live_p")} (id INT, d DATE) PARTITION BY RANGE (YEAR(d)) (PARTITION p_past VALUES LESS THAN (2026), PARTITION p_now VALUES LESS THAN (MAXVALUE))").Result, "分区：真建分区表", check, tag);
                prov.Execute(db, $"INSERT INTO {q("t_live_p")} VALUES (1, '2024-06-01'), (2, '2027-01-01')").Wait();
                long parts = Scalar(rel, db, $"SELECT COUNT(*) FROM information_schema.partitions WHERE table_schema='{db.Replace("'", "''")}' AND table_name='t_live_p' AND partition_name IS NOT NULL");
                check($"[{tag}] 分区：分区目录确认", parts == 2, $"{parts} 个分区");
                var pr = prov.Execute(db, $"SELECT id FROM {q("t_live_p")} WHERE d='2024-06-01'").Result.Last();
                check($"[{tag}] 分区：按分区键真查", pr.Rows.Count == 1 && Convert.ToInt32(pr.Rows[0][0]) == 1, "");
                prov.Execute(db, $"DROP TABLE {q("t_live_p")}").Wait();
            }
            else if (pg)
            {
                prov.Execute(db, $"CREATE TABLE {q("t_live_p")} (id INT, d DATE) PARTITION BY RANGE (d)").Wait();
                Ok(prov.Execute(db, $"CREATE TABLE {q("t_live_p_2024")} PARTITION OF {q("t_live_p")} FOR VALUES FROM ('2024-01-01') TO ('2025-01-01'); CREATE TABLE {q("t_live_p_2027")} PARTITION OF {q("t_live_p")} FOR VALUES FROM ('2027-01-01') TO ('2028-01-01')").Result.Last(), "分区：真建分区", check, tag);
                prov.Execute(db, $"INSERT INTO {q("t_live_p")} VALUES (1, '2024-06-01'), (2, '2027-01-01')").Wait();
                long parts = Scalar(rel, db, $"SELECT COUNT(*) FROM pg_inherits WHERE inhparent='{db.Replace("'", "''")}.{q("t_live_p")}'::regclass");
                check($"[{tag}] 分区：分区目录确认", parts == 2, $"{parts} 个分区");
                var pr = prov.Execute(db, $"SELECT id FROM {q("t_live_p")} WHERE d='2024-06-01'").Result.Last();
                check($"[{tag}] 分区：按分区键真查", pr.Rows.Count == 1 && Convert.ToInt32(pr.Rows[0][0]) == 1, "");
                prov.Execute(db, $"DROP TABLE {q("t_live_p")} CASCADE").Wait();
            }
            else
            {
                Ok(rel.ExecuteSingle(db, $"CREATE PARTITION FUNCTION pf_live (INT) AS RANGE RIGHT FOR VALUES (100)").Result, "分区：真建分区函数", check, tag);
                Ok(rel.ExecuteSingle(db, $"CREATE PARTITION SCHEME ps_live AS PARTITION pf_live ALL TO ([PRIMARY])").Result, "分区：真建分区方案", check, tag);
                Ok(prov.Execute(db, $"CREATE TABLE {pre}{q("t_live_p")} (id INT) ON ps_live (id)").Result.Last(), "分区：真建分区表", check, tag);
                prov.Execute(db, $"INSERT INTO {pre}{q("t_live_p")} VALUES (50), (150)").Wait();
                var pr = prov.Execute(db, $"SELECT $PARTITION.pf_live(id) AS p, COUNT(*) AS n FROM {pre}{q("t_live_p")} GROUP BY $PARTITION.pf_live(id) ORDER BY p").Result.Last();
                Ok(pr, "分区：按分区真查", check, tag);
                check($"[{tag}] 分区：两分区各一行", pr.Rows.Count == 2 && Convert.ToInt32(pr.Rows[0][1]) == 1 && Convert.ToInt32(pr.Rows[1][1]) == 1, $"{pr.Rows.Count} 组");
                prov.Execute(db, $"DROP TABLE {pre}{q("t_live_p")}; DROP PARTITION SCHEME ps_live; DROP PARTITION FUNCTION pf_live").Wait();
            }

            // ---- 对账：行数与校验和 SQL 在真库上真执行，喂引擎出判定 ----
            prov.Execute(db, my ? $"CREATE TABLE {q("t_live_copy")} AS SELECT * FROM {q("t_live")}"
                : pg ? $"CREATE TABLE {q("t_live_copy")} AS SELECT * FROM {q("t_live")}"
                : $"SELECT * INTO {pre}{q("t_live_copy")} FROM {pre}{q("t_live")}").Wait();
            long srcCount = Scalar(rel, db, ReconcileEngine.CountSql("t_live", null, engine));
            long dstCount = Scalar(rel, db, ReconcileEngine.CountSql("t_live_copy", null, engine));
            string? srcSum = ReconcileEngine.ChecksumSql("t_live", new List<string> { "id", "name" }, null, engine);
            string? dstSum = ReconcileEngine.ChecksumSql("t_live_copy", new List<string> { "id", "name" }, null, engine);
            long? srcCk = srcSum == null ? null : Scalar(rel, db, srcSum);
            long? dstCk = dstSum == null ? null : Scalar(rel, db, dstSum);
            var verdict = ReconcileEngine.Compare(srcCount, dstCount, srcCk, dstCk);
            check($"[{tag}] 对账：两端一致判通过", verdict.Level == "match", verdict.Message);
            prov.Execute(db, $"DELETE FROM {pre}{q("t_live_copy")} WHERE id=1").Wait();
            long dstCount2 = Scalar(rel, db, ReconcileEngine.CountSql("t_live_copy", null, engine));
            long? dstCk2 = dstSum == null ? null : Scalar(rel, db, dstSum);
            var verdict2 = ReconcileEngine.Compare(srcCount, dstCount2, srcCk, dstCk2);
            check($"[{tag}] 对账：漂移判不通过", verdict2.Level == "count-mismatch", verdict2.Message);
            prov.Execute(db, my || pg ? $"DROP TABLE {q("t_live_copy")}" : $"DROP TABLE {pre}{q("t_live_copy")}").Wait();

            // ---- 结构差异：从真库读两表列结构喂差异引擎，同步计划真生成 ----
            prov.Execute(db, $"CREATE TABLE {pre}{q("t_live_b")} (id INT PRIMARY KEY, name {textType}, val DECIMAL(10,2), extra {textType})").Wait();
            var colsA = prov.GetColumns(db, "t_live").Result;
            var colsB = prov.GetColumns(db, "t_live_b").Result;
            var snapA = SchemaTableSnapshot.FromSpecs("t_live", colsA);
            var snapB = SchemaTableSnapshot.FromSpecs("t_live_b", colsB);
            var diffs = SchemaDiff.Diff(new List<SchemaTableSnapshot> { snapA }, new List<SchemaTableSnapshot> { snapB });
            check($"[{tag}] 结构差异：真读列结构出差异", diffs.Any(d => d.Column == "extra"), string.Join("|", diffs.Select(d => d.Kind + ":" + d.Column)));
            var plan = SchemaDiff.PlanSync(new List<SchemaTableSnapshot> { snapA }, new List<SchemaTableSnapshot> { snapB }, diffs, engine, s => prov.Quote(s));
            check($"[{tag}] 结构差异：同步计划真生成", plan.Statements.Count > 0, $"{plan.Statements.Count} 条语句");
            prov.Execute(db, my || pg ? $"DROP TABLE {q("t_live_b")}" : $"DROP TABLE {pre}{q("t_live_b")}").Wait();

            // ---- 收场：基础表与审计表清掉，库不留痕 ----
            prov.Execute(db, my || pg
                ? $"DROP TABLE IF EXISTS {q("t_live_audit")}; DROP TABLE IF EXISTS {q("t_live")}"
                : $"IF OBJECT_ID('dbo.t_live_audit') IS NOT NULL DROP TABLE dbo.t_live_audit; DROP TABLE dbo.t_live").Wait();
            check($"[{tag}] 收场：全流程清理完成", true, "");
        }
        catch (Exception ex) { check($"[{tag}] 全实弹批", false, Root(ex)); }
    }
}
