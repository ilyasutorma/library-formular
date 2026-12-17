using Microsoft.Data.Sqlite;

namespace Library.Core;

public class NotificationService(SqliteConnection c, IClock clock)
{
    /// <summary>Формирует напоминания и уведомления о просрочке. Повторы за один день исключены (dedupe_key).</summary>
    public int Generate()
    {
        var today = clock.Today;
        var soon = today.AddDays(c.SettingInt("notify_days_before"));
        var perDay = c.SettingInt("fine_per_day_kop");
        var created = 0;

        var dueSoon = c.Query(
            @"SELECT l.id, l.reader_id, b.title, l.due_at
              FROM loans l JOIN copies x ON x.id = l.copy_id JOIN books b ON b.id = x.book_id
              WHERE l.returned_at IS NULL AND l.due_at >= @t AND l.due_at <= @s",
            r => (Id: r.GetInt64(0), Reader: r.GetInt64(1), Title: r.GetString(2), Due: r.GetString(3)),
            ("@t", today.Iso()), ("@s", soon.Iso()));
        foreach (var l in dueSoon)
            created += Add(l.Reader, "due_soon", $"Верните «{l.Title}» до {l.Due}", $"due:{l.Id}:{today.Iso()}");

        var overdue = c.Query(
            @"SELECT l.id, l.reader_id, b.title, l.due_at
              FROM loans l JOIN copies x ON x.id = l.copy_id JOIN books b ON b.id = x.book_id
              WHERE l.returned_at IS NULL AND l.due_at < @t",
            r => (Id: r.GetInt64(0), Reader: r.GetInt64(1), Title: r.GetString(2), Due: r.GetString(3)),
            ("@t", today.Iso()));
        foreach (var l in overdue)
        {
            var days = Fines.DaysOverdue(Sql.ParseIso(l.Due), today);
            created += Add(l.Reader, "overdue",
                $"Просрочено «{l.Title}» на {days} дн. Пеня: {Money.Fmt(days * perDay)}", $"over:{l.Id}:{today.Iso()}");
        }

        var expiring = c.Query(
            @"SELECT r.id, r.reader_id, b.title, r.expires_at
              FROM reservations r JOIN copies x ON x.id = r.copy_id JOIN books b ON b.id = x.book_id
              WHERE r.status = 'active' AND r.expires_at <= @s",
            r => (Id: r.GetInt64(0), Reader: r.GetInt64(1), Title: r.GetString(2), Due: r.GetString(3)),
            ("@s", today.AddDays(1).Iso()));
        foreach (var r in expiring)
            created += Add(r.Reader, "reservation_expiring", $"Бронь «{r.Title}» действует до {r.Due}", $"res:{r.Id}:{today.Iso()}");

        return created;
    }

    int Add(long readerId, string kind, string message, string key) =>
        c.Exec(@"INSERT OR IGNORE INTO notifications (reader_id, kind, message, created_at, dedupe_key)
                 VALUES (@r, @k, @m, @t, @d)",
            ("@r", readerId), ("@k", kind), ("@m", message), ("@t", clock.Today.Iso()), ("@d", key));

    public List<NotificationInfo> Pending() => Read("WHERE sent = 0", null);

    public void MarkSent(long id) => c.Exec("UPDATE notifications SET sent = 1 WHERE id = @i", ("@i", id));

    public List<NotificationInfo> Recent(Actor a)
    {
        Rbac.Require(a, Permission.ViewDebts);
        return Read("", null);
    }

    public List<NotificationInfo> ForReader(Actor a)
    {
        Rbac.Require(a, Permission.ViewOwnFormular);
        return Read("WHERE reader_id = @r", a.ReaderId);
    }

    List<NotificationInfo> Read(string where, long? readerId) =>
        c.Query($"SELECT id, reader_id, kind, message, created_at, sent FROM notifications {where} ORDER BY id DESC LIMIT 100",
            r => new NotificationInfo(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5) == 1),
            readerId is null ? Array.Empty<(string, object?)>() : new (string, object?)[] { ("@r", readerId) });
}
