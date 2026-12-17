using Microsoft.Data.Sqlite;

namespace Library.Core;

public static class Database
{
    /// <summary>Открывает соединение, включает внешние ключи и регистрирует lower_ru для поиска по кириллице.</summary>
    public static SqliteConnection Open(string connectionString)
    {
        var c = new SqliteConnection(connectionString);
        c.Open();
        c.Exec("PRAGMA foreign_keys = ON;");
        c.CreateFunction("lower_ru", (string? s) => s?.ToLowerInvariant());
        return c;
    }

    static string Resource(string name)
    {
        using var s = typeof(Database).Assembly.GetManifestResourceStream(name)
                      ?? throw new InvalidOperationException("Нет ресурса " + name);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Создаёт схему (идемпотентно). При demo=true добавляет тестовые данные и учётные записи.</summary>
    public static void Initialize(SqliteConnection c, bool demo)
    {
        c.Exec(Resource("schema.sql"));
        if (!demo || c.Scalar<long>("SELECT COUNT(*) FROM users") > 0) return;

        c.Exec(Resource("seed.sql"));
        var auth = new AuthService(c);
        auth.CreateUserUnchecked("admin", "admin123", Role.Admin, null, null);
        auth.CreateUserUnchecked("librarian", "lib123", Role.Librarian, null, null);
        auth.CreateUserUnchecked("reader1", "reader123", Role.Reader, "Иванов Иван Иванович", "R0001");
        auth.CreateUserUnchecked("reader2", "reader123", Role.Reader, "Петрова Анна Сергеевна", "R0002");
    }
}
