using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace JwSteel.Data;

/// <summary>
/// ローカル（SQLite）のデータベースの構造を、実体クラス（EF のモデル）に合わせる。
/// 起動時に毎回比べ、違いがあれば直す（新しい版で表や列が増えても、今のデータをそのまま使えるようにする）。
/// ・無い表 → 作る　・無い列 → 追加する（NOT NULL の列は型ごとの初期値で埋める）　・無い索引 → 作る
/// ・列の型や NULL 可否が違う／モデルに無い NOT NULL の列がある → 表を作り直して、共通の列のデータを写す
/// ・モデルに無い表、NULL でよい余分な列 → そのまま残す（データを消さない。記録だけする）
/// </summary>
public static class SqliteSchemaSync
{
    private sealed record ModelColumn(string Name, string Type, bool Nullable, bool PrimaryKey, string DefaultSql);
    private sealed record ModelIndex(string Name, string Sql);
    private sealed record ModelTable(string Name, string CreateSql, List<ModelColumn> Columns, List<ModelIndex> Indexes);
    private sealed record DbColumn(string Name, string Type, bool NotNull, bool HasDefault, bool PrimaryKey);

    /// <summary>1 つの表に対して行うこと</summary>
    private sealed class TablePlan
    {
        public required ModelTable Table { get; init; }
        public bool Create;
        public bool Rebuild;
        public List<ModelColumn> AddColumns { get; } = new();
        public List<ModelIndex> AddIndexes { get; } = new();
        /// <summary>作り直すときに写す列（今の表にもモデルにもある列）</summary>
        public List<ModelColumn> CopyColumns { get; } = new();
        public List<string> Notes { get; } = new();
        public bool HasWork => Create || Rebuild || AddColumns.Count > 0 || AddIndexes.Count > 0;
    }

    /// <summary>
    /// 構造を比べて、違いがあれば直す。直した内容（1 行ずつ）を返す。違いが無ければ空。
    /// backup は直す前に 1 回だけ呼ぶ（接続を閉じた状態で呼ばれる）。
    /// </summary>
    public static List<string> Apply(Func<AppDbContext> open, Func<string?>? backup = null)
    {
        List<TablePlan> plans;
        var remarks = new List<string>();
        using (var db = open())
        {
            var model = ReadModel(db);
            var conn = db.Database.GetDbConnection();
            conn.Open();
            try { plans = Compare(conn, model, remarks); }
            finally { conn.Close(); }
        }
        foreach (var r in remarks) AppLog.Info("データベースの構造: " + r);
        var work = plans.Where(p => p.HasWork).ToList();
        if (work.Count == 0) return new List<string>();

        string? saved = backup?.Invoke();
        var done = new List<string>();
        if (saved != null) done.Add("更新前のバックアップ: " + saved);
        using (var db = open())
        {
            var conn = db.Database.GetDbConnection();
            conn.Open();
            try
            {
                // 表の作り直しでは一時的に参照先が無くなるので、外部キーの検査を止める（トランザクションの外でしか切り替えられない）
                Exec(conn, null, "PRAGMA foreign_keys = OFF");
                using (var tx = conn.BeginTransaction())
                {
                    foreach (var p in work) Execute(conn, tx, p, done);
                    tx.Commit();
                }
                int broken = Query(conn, "PRAGMA foreign_key_check", r => 1).Count;
                if (broken > 0) done.Add($"注意: 参照先の無い行が {broken} 件あります（外部キーの検査）");
            }
            finally
            {
                try { Exec(conn, null, "PRAGMA foreign_keys = ON"); } catch { /* 閉じるだけ */ }
                conn.Close();
            }
        }
        foreach (var line in done) AppLog.Info("データベースの構造を更新: " + line);
        return done;
    }

    // ------------------------------------------------------------------ モデル（あるべき構造）

    private static readonly Regex CreateTable = new("^CREATE TABLE \"(?<t>[^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex CreateIndex = new("^CREATE (UNIQUE )?INDEX \"(?<i>[^\"]+)\" ON \"(?<t>[^\"]+)\"", RegexOptions.Compiled);

    private static List<ModelTable> ReadModel(AppDbContext db)
    {
        // CREATE 文は EF が作るものをそのまま使う（新しく作ったデータベースと同じ構造になる）
        var tableSql = new Dictionary<string, string>();
        var indexSql = new Dictionary<string, List<ModelIndex>>();
        foreach (var raw in Regex.Split(db.Database.GenerateCreateScript(), @";\s*\r?\n"))
        {
            string sql = raw.Trim();
            if (sql.Length == 0) continue;
            if (CreateTable.Match(sql) is { Success: true } t) tableSql[t.Groups["t"].Value] = sql;
            else if (CreateIndex.Match(sql) is { Success: true } i)
            {
                if (!indexSql.TryGetValue(i.Groups["t"].Value, out var list)) indexSql[i.Groups["t"].Value] = list = new List<ModelIndex>();
                list.Add(new ModelIndex(i.Groups["i"].Value, sql));
            }
        }

        var result = new List<ModelTable>();
        foreach (var table in db.GetService<IDesignTimeModel>().Model.GetRelationalModel().Tables)
        {
            if (!tableSql.TryGetValue(table.Name, out var create))
                throw new InvalidOperationException($"表 {table.Name} の CREATE 文が見つかりません");
            var pk = table.PrimaryKey?.Columns.Select(c => c.Name).ToHashSet() ?? new HashSet<string>();
            var cols = table.Columns
                .Select(c => new ModelColumn(c.Name, c.StoreType, c.IsNullable, pk.Contains(c.Name), DefaultSql(c)))
                .ToList();
            result.Add(new ModelTable(table.Name, create, cols, indexSql.GetValueOrDefault(table.Name) ?? new List<ModelIndex>()));
        }
        return result;
    }

    /// <summary>NOT NULL の列を後から足す・NULL を埋めるときの値（SQL の式）。</summary>
    private static string DefaultSql(IColumn c)
    {
        if (!string.IsNullOrWhiteSpace(c.DefaultValueSql)) return c.DefaultValueSql!;
        var clr = c.PropertyMappings.FirstOrDefault()?.Property.ClrType;
        clr = clr == null ? null : Nullable.GetUnderlyingType(clr) ?? clr;
        if (clr == typeof(Guid)) return "'00000000-0000-0000-0000-000000000000'";
        if (clr == typeof(DateTime)) return "'0001-01-01 00:00:00'";
        if (clr == typeof(DateTimeOffset)) return "'0001-01-01 00:00:00+00:00'";
        if (clr == typeof(DateOnly)) return "'0001-01-01'";
        if (clr == typeof(TimeSpan) || clr == typeof(TimeOnly)) return "'00:00:00'";
        return Affinity(c.StoreType) switch
        {
            "INTEGER" => "0",
            "REAL" => "0.0",
            "BLOB" => "X''",
            _ => "''",
        };
    }

    /// <summary>SQLite の型の系統（宣言した型名から決まる）。</summary>
    private static string Affinity(string? type)
    {
        string t = (type ?? "").ToUpperInvariant();
        if (t.Contains("INT")) return "INTEGER";
        if (t.Contains("CHAR") || t.Contains("CLOB") || t.Contains("TEXT")) return "TEXT";
        if (t.Contains("BLOB") || t.Length == 0) return "BLOB";
        if (t.Contains("REAL") || t.Contains("FLOA") || t.Contains("DOUB")) return "REAL";
        return "NUMERIC";
    }

    // ------------------------------------------------------------------ 比較

    private static List<TablePlan> Compare(DbConnection conn, List<ModelTable> model, List<string> remarks)
    {
        var existing = Query(conn, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'", r => r.GetString(0))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plans = new List<TablePlan>();
        foreach (var table in model)
        {
            var plan = new TablePlan { Table = table };
            plans.Add(plan);
            if (!existing.Contains(table.Name))
            {
                plan.Create = true;
                plan.AddIndexes.AddRange(table.Indexes);
                continue;
            }

            var dbCols = Query(conn, $"PRAGMA table_info({Quote(table.Name)})",
                r => new DbColumn(r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), r.GetInt64(3) != 0, !r.IsDBNull(4), r.GetInt64(5) != 0))
                .ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
            var reasons = new List<string>();
            foreach (var mc in table.Columns)
            {
                if (!dbCols.TryGetValue(mc.Name, out var dc))
                {
                    if (mc.PrimaryKey) reasons.Add($"主キーの列 {mc.Name} が無い");
                    else plan.AddColumns.Add(mc);
                    continue;
                }
                plan.CopyColumns.Add(mc);
                if (Affinity(dc.Type) != Affinity(mc.Type)) reasons.Add($"列 {mc.Name} の型 {Show(dc.Type)} → {mc.Type}");
                // 主キーは宣言の書き方で NOT NULL の報告が変わるので、主キーかどうかだけ比べる
                else if (dc.PrimaryKey != mc.PrimaryKey) reasons.Add($"列 {mc.Name} の主キー指定が違う");
                else if (!mc.PrimaryKey && dc.NotNull == mc.Nullable) reasons.Add($"列 {mc.Name} の NULL 可否が違う（{(mc.Nullable ? "NULL 可" : "NOT NULL")} にする）");
            }
            var names = table.Columns.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unused = new List<string>();
            foreach (var extra in dbCols.Values.Where(c => !names.Contains(c.Name)))
            {
                // 値を入れない列が NOT NULL（初期値なし）だと、行を追加できなくなる
                if (extra.NotNull && !extra.HasDefault) reasons.Add($"モデルに無い NOT NULL の列 {extra.Name}");
                else if (extra.PrimaryKey) reasons.Add($"モデルに無い主キーの列 {extra.Name}");
                else unused.Add(extra.Name);
            }
            // 作り直す表では、モデルに無い列は無くなる（バックアップには残る）
            foreach (var name in unused)
            {
                if (reasons.Count > 0) reasons.Add($"モデルに無い列 {name} を削除");
                else remarks.Add($"表 {table.Name} の列 {name} は今の版では使いません（データはそのまま残します）");
            }

            if (reasons.Count > 0)
            {
                plan.Rebuild = true;
                plan.Notes.AddRange(reasons);
                plan.AddIndexes.AddRange(table.Indexes); // 表を作り直すと索引も消える
                continue;
            }
            var dbIndexes = Query(conn, $"PRAGMA index_list({Quote(table.Name)})", r => r.GetString(1)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            plan.AddIndexes.AddRange(table.Indexes.Where(i => !dbIndexes.Contains(i.Name)));
        }
        var known = model.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in existing.Where(n => !known.Contains(n)))
            remarks.Add($"表 {name} は今の版では使いません（データはそのまま残します）");
        return plans;
    }

    private static string Show(string type) => type.Length == 0 ? "（型なし）" : type;

    // ------------------------------------------------------------------ 実行

    private static void Execute(DbConnection conn, DbTransaction tx, TablePlan p, List<string> done)
    {
        var t = p.Table;
        if (p.Create)
        {
            Exec(conn, tx, t.CreateSql);
            done.Add($"表 {t.Name} を作成");
        }
        else if (p.Rebuild)
        {
            string temp = "__new_" + t.Name;
            Exec(conn, tx, $"DROP TABLE IF EXISTS {Quote(temp)}");
            Exec(conn, tx, CreateTable.Replace(t.CreateSql, $"CREATE TABLE {Quote(temp)}", 1));
            if (p.CopyColumns.Count > 0)
            {
                string into = string.Join(", ", p.CopyColumns.Select(c => Quote(c.Name)));
                // NOT NULL の列に NULL が入っていたら初期値にする
                string from = string.Join(", ", p.CopyColumns.Select(c =>
                    c.Nullable || c.PrimaryKey ? Quote(c.Name) : $"COALESCE({Quote(c.Name)}, {c.DefaultSql})"));
                Exec(conn, tx, $"INSERT INTO {Quote(temp)} ({into}) SELECT {from} FROM {Quote(t.Name)}");
            }
            Exec(conn, tx, $"DROP TABLE {Quote(t.Name)}");
            Exec(conn, tx, $"ALTER TABLE {Quote(temp)} RENAME TO {Quote(t.Name)}");
            // 理由は多くなりがちなので先頭の 3 件だけ書く
            string why = string.Join("、", p.Notes.Take(3)) + (p.Notes.Count > 3 ? $" ほか {p.Notes.Count - 3} 件" : "");
            done.Add($"表 {t.Name} を作り直し（{why}）。データは共通の列を写しました");
        }
        else
        {
            foreach (var c in p.AddColumns)
            {
                string def = c.Nullable ? "NULL" : $"NOT NULL DEFAULT ({c.DefaultSql})";
                Exec(conn, tx, $"ALTER TABLE {Quote(t.Name)} ADD COLUMN {Quote(c.Name)} {c.Type} {def}");
                done.Add($"表 {t.Name} に列 {c.Name}（{c.Type}）を追加");
            }
        }
        foreach (var i in p.AddIndexes)
        {
            Exec(conn, tx, $"DROP INDEX IF EXISTS {Quote(i.Name)}");
            Exec(conn, tx, i.Sql);
            if (!p.Create && !p.Rebuild) done.Add($"表 {t.Name} に索引 {i.Name} を作成");
        }
    }

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private static void Exec(DbConnection conn, DbTransaction? tx, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static List<T> Query<T>(DbConnection conn, string sql, Func<DbDataReader, T> read)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(read(r));
        return list;
    }
}
