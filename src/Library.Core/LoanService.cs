using Microsoft.Data.Sqlite;

namespace Library.Core;

public class LoanService(SqliteConnection c, IClock clock)
{
    const string QrPrefix = "LIB-READER:";

    /// <summary>Выдача экземпляра читателю. readerKey - номер билета или содержимое QR.</summary>
    public long Issue(Actor a, string readerKey, string barcode)
    {
        Rbac.Require(a, Permission.IssueReturn);
        var key = readerKey.Trim();
        if (key.StartsWith(QrPrefix)) key = key[QrPrefix.Length..];

        var reader = c.Scalar<long?>("SELECT id FROM readers WHERE card_no = @k UNION SELECT id FROM readers WHERE qr_token = @k", ("@k", key));
        if (reader is null) throw new DomainException("Читатель не найден");
        var copy = c.Scalar<long?>("SELECT id FROM copies WHERE barcode = @b", ("@b", barcode.Trim()));
        if (copy is null) throw new DomainException("Экземпляр с таким штрихкодом не найден");

        var today = clock.Today;
        var overdue = c.Scalar<long>(
            "SELECT COUNT(*) FROM loans WHERE reader_id = @r AND returned_at IS NULL AND due_at < @t",
            ("@r", reader.Value), ("@t", today.Iso()));
        if (overdue > 0) throw new DomainException("У читателя есть просроченные издания: выдача запрещена");

        var due = today.AddDays(c.SettingInt("loan_days"));
        try
        {
            return c.InTx(() =>
            {
                c.Exec("INSERT INTO loans (copy_id, reader_id, issued_at, due_at, issued_by) VALUES (@c, @r, @i, @d, @u)",
                    ("@c", copy.Value), ("@r", reader.Value), ("@i", today.Iso()), ("@d", due.Iso()), ("@u", a.UserId));
                return c.Scalar<long>("SELECT last_insert_rowid()");
            });
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 19)
        {
            throw new DomainException(e.Message);
        }
    }

    /// <summary>Возврат по штрихкоду. Возвращает начисленную пеню в копейках.</summary>
    public long Return(Actor a, string barcode)
    {
        Rbac.Require(a, Permission.IssueReturn);
        var rows = c.Query(
            @"SELECT l.id, l.due_at FROM loans l JOIN copies x ON x.id = l.copy_id
              WHERE x.barcode = @b AND l.returned_at IS NULL",
            r => (Id: r.GetInt64(0), Due: r.GetString(1)), ("@b", barcode.Trim()));
        if (rows.Count == 0) throw new DomainException("По этому экземпляру нет открытой выдачи");

        var today = clock.Today;
        var due = Sql.ParseIso(rows[0].Due);
        var days = Fines.DaysOverdue(due, today);
        var fine = Fines.Calculate(due, today, c.SettingInt("fine_per_day_kop"));

        c.InTx(() =>
        {
            c.Exec("UPDATE loans SET returned_at = @t WHERE id = @id", ("@t", today.Iso()), ("@id", rows[0].Id));
            if (fine > 0)
                c.Exec(@"INSERT INTO fines (loan_id, days_overdue, amount_kop, calculated_at) VALUES (@l, @d, @a, @t)
                         ON CONFLICT (loan_id) DO UPDATE SET days_overdue = excluded.days_overdue,
                           amount_kop = excluded.amount_kop, calculated_at = excluded.calculated_at",
                    ("@l", rows[0].Id), ("@d", days), ("@a", fine), ("@t", today.Iso()));
        });
        return fine;
    }

    /// <summary>Продление читателем собственной выдачи. Возвращает новый срок.</summary>
    public string Renew(Actor a, long loanId)
    {
        Rbac.Require(a, Permission.RenewOwn);
        var rows = c.Query("SELECT reader_id, due_at, renewals, returned_at FROM loans WHERE id = @i",
            r => (Reader: r.GetInt64(0), Due: r.GetString(1), Ren: r.GetInt32(2), Ret: r.IsDBNull(3) ? null : r.GetString(3)),
            ("@i", loanId));
        if (rows.Count == 0 || rows[0].Reader != a.ReaderId) throw new DomainException("Выдача не найдена");
        var l = rows[0];
        if (l.Ret is not null) throw new DomainException("Издание уже возвращено");
        if (Sql.ParseIso(l.Due) < clock.Today) throw new DomainException("Просроченную выдачу продлить нельзя");
        if (l.Ren >= c.SettingInt("max_renewals")) throw new DomainException("Исчерпан лимит продлений");

        var newDue = Sql.ParseIso(l.Due).AddDays(c.SettingInt("renew_days")).Iso();
        c.Exec("UPDATE loans SET due_at = @d, renewals = renewals + 1 WHERE id = @i", ("@d", newDue), ("@i", loanId));
        c.Exec("INSERT INTO audit_log (user_id, action, details) VALUES (@u, 'LOAN_RENEWED', @d)",
            ("@u", a.UserId), ("@d", $"loan={loanId} due={newDue}"));
        return newDue;
    }

    public List<LoanInfo> OwnLoans(Actor a)
    {
        Rbac.Require(a, Permission.ViewOwnFormular);
        return c.Query(
            @"SELECT l.id, b.title, x.barcode, l.issued_at, l.due_at, l.returned_at, l.renewals
              FROM loans l JOIN copies x ON x.id = l.copy_id JOIN books b ON b.id = x.book_id
              WHERE l.reader_id = @r
              ORDER BY (l.returned_at IS NULL) DESC, l.issued_at DESC LIMIT 50",
            r => new LoanInfo(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                              r.IsDBNull(5) ? null : r.GetString(5), r.GetInt32(6)),
            ("@r", a.ReaderId));
    }

    /// <summary>Оплата всех пеней читателя (библиотекарь).</summary>
    public void PayFines(Actor a, string cardNo)
    {
        Rbac.Require(a, Permission.IssueReturn);
        c.Exec(@"UPDATE fines SET paid = 1 WHERE loan_id IN
                 (SELECT l.id FROM loans l JOIN readers r ON r.id = l.reader_id WHERE r.card_no = @n)",
            ("@n", cardNo.Trim()));
        c.Exec("INSERT INTO audit_log (user_id, action, details) VALUES (@u, 'FINES_PAID', @d)",
            ("@u", a.UserId), ("@d", cardNo));
    }
}
