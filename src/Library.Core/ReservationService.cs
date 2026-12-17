using Microsoft.Data.Sqlite;

namespace Library.Core;

public class ReservationService(SqliteConnection c, IClock clock)
{
    public long Reserve(Actor a, long bookId)
    {
        Rbac.Require(a, Permission.Reserve);
        if (a.ReaderId is null) throw new DomainException("Профиль читателя не найден");
        ExpireOld();

        var dup = c.Scalar<long>(
            @"SELECT COUNT(*) FROM reservations r JOIN copies x ON x.id = r.copy_id
              WHERE r.reader_id = @r AND x.book_id = @b AND r.status = 'active'",
            ("@r", a.ReaderId), ("@b", bookId));
        if (dup > 0) throw new DomainException("Вы уже забронировали эту книгу");

        var copy = c.Scalar<long?>(
            "SELECT id FROM copies WHERE book_id = @b AND status = 'available' ORDER BY id LIMIT 1", ("@b", bookId));
        if (copy is null) throw new DomainException("Свободных экземпляров нет");

        var today = clock.Today;
        var until = today.AddDays(c.SettingInt("reservation_days"));
        try
        {
            return c.InTx(() =>
            {
                c.Exec("INSERT INTO reservations (copy_id, reader_id, created_at, expires_at) VALUES (@c, @r, @a, @e)",
                    ("@c", copy.Value), ("@r", a.ReaderId), ("@a", today.Iso()), ("@e", until.Iso()));
                return c.Scalar<long>("SELECT last_insert_rowid()");
            });
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 19)
        {
            throw new DomainException(e.Message);
        }
    }

    public void Cancel(Actor a, long reservationId)
    {
        Rbac.Require(a, Permission.Reserve);
        var n = c.Exec("UPDATE reservations SET status = 'cancelled' WHERE id = @i AND reader_id = @r AND status = 'active'",
            ("@i", reservationId), ("@r", a.ReaderId));
        if (n == 0) throw new DomainException("Активная бронь не найдена");
    }

    /// <summary>Помечает просроченные брони; триггер освобождает экземпляры.</summary>
    public int ExpireOld() =>
        c.Exec("UPDATE reservations SET status = 'expired' WHERE status = 'active' AND expires_at < @t",
            ("@t", clock.Today.Iso()));

    public List<ReservationInfo> Own(Actor a)
    {
        Rbac.Require(a, Permission.ViewOwnFormular);
        return c.Query(
            @"SELECT r.id, b.title, r.created_at, r.expires_at, r.status
              FROM reservations r JOIN copies x ON x.id = r.copy_id JOIN books b ON b.id = x.book_id
              WHERE r.reader_id = @r ORDER BY r.id DESC LIMIT 50",
            x => new ReservationInfo(x.GetInt64(0), x.GetString(1), x.GetString(2), x.GetString(3), x.GetString(4)),
            ("@r", a.ReaderId));
    }
}
