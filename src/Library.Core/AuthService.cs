using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Library.Core;

public static class PasswordHasher
{
    const int Iterations = 100_000;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var h = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(h)}";
    }

    public static bool Verify(string password, string stored)
    {
        var p = stored.Split('.');
        if (p.Length != 3) return false;
        var salt = Convert.FromBase64String(p[1]);
        var expected = Convert.FromBase64String(p[2]);
        var h = Rfc2898DeriveBytes.Pbkdf2(password, salt, int.Parse(p[0]), HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(h, expected);
    }
}

public class AuthService(SqliteConnection c)
{
    public Actor? Login(string login, string password)
    {
        var rows = c.Query(
            @"SELECT u.id, u.login, u.password_hash, r.name, rd.id
              FROM users u
              JOIN roles r ON r.id = u.role_id
              LEFT JOIN readers rd ON rd.user_id = u.id
              WHERE u.login = @l AND u.is_active = 1",
            x => (Id: x.GetInt64(0), Login: x.GetString(1), Hash: x.GetString(2), Role: x.GetString(3),
                  Reader: x.IsDBNull(4) ? (long?)null : x.GetInt64(4)),
            ("@l", login));

        if (rows.Count == 0 || !PasswordHasher.Verify(password, rows[0].Hash))
        {
            c.Exec("INSERT INTO audit_log (action, details) VALUES ('LOGIN_FAIL', @d)", ("@d", login));
            return null;
        }
        var u = rows[0];
        c.Exec("INSERT INTO audit_log (user_id, action) VALUES (@u, 'LOGIN_OK')", ("@u", u.Id));
        return new Actor(u.Id, u.Login, Enum.Parse<Role>(u.Role), u.Reader);
    }

    public long CreateUser(Actor a, string login, string password, Role role, string? fullName, string? cardNo)
    {
        Rbac.Require(a, Permission.ManageUsers);
        return CreateUserUnchecked(login, password, role, fullName, cardNo);
    }

    internal long CreateUserUnchecked(string login, string password, Role role, string? fullName, string? cardNo)
    {
        if (password.Length < 6) throw new DomainException("Пароль должен быть не короче 6 символов");
        if (role == Role.Reader && (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(cardNo)))
            throw new DomainException("Для читателя нужны ФИО и номер билета");
        try
        {
            return c.InTx(() =>
            {
                c.Exec("INSERT INTO users (login, password_hash, role_id) VALUES (@l, @h, (SELECT id FROM roles WHERE name = @r))",
                    ("@l", login), ("@h", PasswordHasher.Hash(password)), ("@r", role.ToString()));
                var uid = c.Scalar<long>("SELECT last_insert_rowid()");
                if (role == Role.Reader)
                    c.Exec("INSERT INTO readers (user_id, card_no, full_name, qr_token) VALUES (@u, @n, @f, @t)",
                        ("@u", uid), ("@n", cardNo), ("@f", fullName), ("@t", Guid.NewGuid().ToString("N")));
                return uid;
            });
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 19)
        {
            throw new DomainException("Логин или номер билета уже заняты");
        }
    }
}
