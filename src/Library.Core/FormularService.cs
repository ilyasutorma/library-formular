using Microsoft.Data.Sqlite;
using QRCoder;

namespace Library.Core;

/// <summary>Электронный читательский формуляр и его QR-код.</summary>
public class FormularService(SqliteConnection c, IClock clock)
{
    public Formular Get(Actor a)
    {
        Rbac.Require(a, Permission.ViewOwnFormular);
        var rows = c.Query("SELECT id, card_no, full_name, qr_token FROM readers WHERE id = @r",
            r => (Id: r.GetInt64(0), Card: r.GetString(1), Name: r.GetString(2), Token: r.GetString(3)),
            ("@r", a.ReaderId));
        if (rows.Count == 0) throw new DomainException("Профиль читателя не найден");
        var x = rows[0];
        return new Formular(x.Id, x.Card, x.Name, "LIB-READER:" + x.Token,
            new LoanService(c, clock).OwnLoans(a), new ReservationService(c, clock).Own(a), DebtKop(x.Id));
    }

    public long DebtKop(long readerId)
    {
        var perDay = c.SettingInt("fine_per_day_kop");
        var days = c.Scalar<long>(
            @"SELECT COALESCE(SUM(CAST(julianday(@t) - julianday(due_at) AS INTEGER)), 0)
              FROM loans WHERE reader_id = @r AND returned_at IS NULL AND due_at < @t",
            ("@t", clock.Today.Iso()), ("@r", readerId));
        var unpaid = c.Scalar<long>(
            @"SELECT COALESCE(SUM(f.amount_kop), 0) FROM fines f JOIN loans l ON l.id = f.loan_id
              WHERE l.reader_id = @r AND f.paid = 0", ("@r", readerId));
        return days * perDay + unpaid;
    }

    /// <summary>PNG с QR-кодом формуляра.</summary>
    public byte[] QrPng(Actor a) => QrPng(Get(a).QrPayload);

    public static byte[] QrPng(string payload)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        return new PngByteQRCode(data).GetGraphic(8);
    }
}
