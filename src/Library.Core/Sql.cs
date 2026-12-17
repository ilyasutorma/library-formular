using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Library.Core;

/// <summary>Небольшие помощники для работы с SQLite (только параметризованные запросы).</summary>
public static class Sql
{
    static SqliteCommand Make(SqliteConnection c, string sql, (string Name, object? Value)[] p)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    public static int Exec(this SqliteConnection c, string sql, params (string Name, object? Value)[] p)
    {
        using var cmd = Make(c, sql, p);
        return cmd.ExecuteNonQuery();
    }

    public static T? Scalar<T>(this SqliteConnection c, string sql, params (string Name, object? Value)[] p)
    {
        using var cmd = Make(c, sql, p);
        var r = cmd.ExecuteScalar();
        if (r is null || r is DBNull) return default;
        var t = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(r, t, CultureInfo.InvariantCulture);
    }

    public static List<T> Query<T>(this SqliteConnection c, string sql, Func<SqliteDataReader, T> map,
                                   params (string Name, object? Value)[] p)
    {
        using var cmd = Make(c, sql, p);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    /// <summary>Транзакция: BEGIN / COMMIT, при ошибке ROLLBACK.</summary>
    public static T InTx<T>(this SqliteConnection c, Func<T> action)
    {
        c.Exec("BEGIN");
        try
        {
            var result = action();
            c.Exec("COMMIT");
            return result;
        }
        catch
        {
            c.Exec("ROLLBACK");
            throw;
        }
    }

    public static void InTx(this SqliteConnection c, Action action) =>
        c.InTx<int>(() => { action(); return 0; });

    public static string Iso(this DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly ParseIso(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static int SettingInt(this SqliteConnection c, string key) =>
        int.Parse(c.Scalar<string>("SELECT value FROM settings WHERE key = @k", ("@k", key))!, CultureInfo.InvariantCulture);
}
