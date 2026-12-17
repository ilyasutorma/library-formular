using Library.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Library.Tests;

public sealed class FakeClock : IClock
{
    public DateOnly Today { get; set; } = new(2026, 12, 16);
}

/// <summary>Каждый тест получает свежую БД SQLite In-Memory с демо-данными.</summary>
public abstract class TestBase : IDisposable
{
    protected readonly SqliteConnection C;
    protected readonly FakeClock Clock = new();
    protected readonly Actor Admin, Librarian, Reader1, Reader2;

    protected TestBase()
    {
        C = Database.Open("Data Source=:memory:");
        Database.Initialize(C, demo: true);
        var auth = new AuthService(C);
        Admin = auth.Login("admin", "admin123")!;
        Librarian = auth.Login("librarian", "lib123")!;
        Reader1 = auth.Login("reader1", "reader123")!;
        Reader2 = auth.Login("reader2", "reader123")!;
    }

    protected LoanService Loans => new(C, Clock);
    protected ReservationService Reservations => new(C, Clock);
    protected string CopyStatus(string barcode) => C.Scalar<string>("SELECT status FROM copies WHERE barcode = @b", ("@b", barcode))!;
    public void Dispose() => C.Dispose();
}

public class FineTests
{
    [Fact]
    public void NoFine_WhenReturnedOnTime()
    {
        var due = new DateOnly(2026, 12, 30);
        Assert.Equal(0, Fines.Calculate(due, due, 500));
    }

    [Fact]
    public void Fine_IsDaysTimesRate()
    {
        Assert.Equal(1500, Fines.Calculate(new DateOnly(2026, 12, 30), new DateOnly(2027, 1, 2), 500));
    }
}

public class SecurityTests : TestBase
{
    [Fact]
    public void Password_HashVerifies_AndWrongPasswordFails()
    {
        var h = PasswordHasher.Hash("secret1");
        Assert.True(PasswordHasher.Verify("secret1", h));
        Assert.False(PasswordHasher.Verify("other", h));
    }

    [Fact]
    public void Login_WrongPassword_ReturnsNull() =>
        Assert.Null(new AuthService(C).Login("reader1", "bad"));

    [Fact]
    public void Reader_CannotIssueBooks() =>
        Assert.Throws<UnauthorizedAccessException>(() => Loans.Issue(Reader1, "R0002", "B00101"));

    [Fact]
    public void Librarian_CannotCreateUsers() =>
        Assert.Throws<UnauthorizedAccessException>(() =>
            new AuthService(C).CreateUser(Librarian, "x", "123456", Role.Librarian, null, null));
}

public class LoanTests : TestBase
{
    [Fact]
    public void Issue_MarksCopyIssued()
    {
        Loans.Issue(Librarian, "R0001", "B00101");
        Assert.Equal("issued", CopyStatus("B00101"));
    }

    [Fact]
    public void Issue_SameCopyTwice_Fails()
    {
        Loans.Issue(Librarian, "R0001", "B00101");
        Assert.Throws<DomainException>(() => Loans.Issue(Librarian, "R0002", "B00101"));
    }

    [Fact]
    public void Issue_SixthBook_ExceedsLimit()
    {
        foreach (var b in new[] { "B00101", "B00201", "B00301", "B00401", "B00501" })
            Loans.Issue(Librarian, "R0001", b);
        Assert.Throws<DomainException>(() => Loans.Issue(Librarian, "R0001", "B00601"));
    }

    [Fact]
    public void Issue_ByQrPayload_Works()
    {
        var token = C.Scalar<string>("SELECT qr_token FROM readers WHERE card_no = 'R0001'")!;
        Assert.True(Loans.Issue(Librarian, "LIB-READER:" + token, "B00101") > 0);
    }

    [Fact]
    public void Issue_BlockedWhenReaderHasOverdue()
    {
        Loans.Issue(Librarian, "R0001", "B00101");
        Clock.Today = new DateOnly(2027, 1, 5);
        Assert.Throws<DomainException>(() => Loans.Issue(Librarian, "R0001", "B00201"));
    }

    [Fact]
    public void Return_OnTime_NoFine_CopyAvailable()
    {
        Loans.Issue(Librarian, "R0001", "B00101");
        Assert.Equal(0, Loans.Return(Librarian, "B00101"));
        Assert.Equal("available", CopyStatus("B00101"));
    }

    [Fact]
    public void Return_Overdue_ChargesFine()
    {
        Loans.Issue(Librarian, "R0001", "B00101");   // срок до 2026-12-30
        Clock.Today = new DateOnly(2027, 1, 2);      // просрочка 3 дня
        Assert.Equal(1500, Loans.Return(Librarian, "B00101"));
        Assert.Equal(1, C.Scalar<long>("SELECT COUNT(*) FROM fines WHERE amount_kop = 1500 AND paid = 0"));
    }

    [Fact]
    public void Return_WithoutLoan_Fails() =>
        Assert.Throws<DomainException>(() => Loans.Return(Librarian, "B00101"));

    [Fact]
    public void PayFines_MarksPaid()
    {
        Loans.Issue(Librarian, "R0001", "B00101");
        Clock.Today = new DateOnly(2027, 1, 2);
        Loans.Return(Librarian, "B00101");
        Loans.PayFines(Librarian, "R0001");
        Assert.Equal(0, C.Scalar<long>("SELECT COUNT(*) FROM fines WHERE paid = 0"));
    }
}

public class RenewTests : TestBase
{
    long LoanOfReader1()
    {
        Loans.Issue(Librarian, "R0001", "B00101");
        return C.Scalar<long>("SELECT id FROM loans LIMIT 1");
    }

    [Fact]
    public void Renew_ExtendsDueDate()
    {
        var id = LoanOfReader1();
        Assert.Equal("2027-01-13", Loans.Renew(Reader1, id));
    }

    [Fact]
    public void Renew_ThirdTime_Fails()
    {
        var id = LoanOfReader1();
        Loans.Renew(Reader1, id);
        Loans.Renew(Reader1, id);
        Assert.Throws<DomainException>(() => Loans.Renew(Reader1, id));
    }

    [Fact]
    public void Renew_Overdue_Fails()
    {
        var id = LoanOfReader1();
        Clock.Today = new DateOnly(2027, 1, 5);
        Assert.Throws<DomainException>(() => Loans.Renew(Reader1, id));
    }

    [Fact]
    public void Renew_ForeignLoan_Fails()
    {
        var id = LoanOfReader1();
        Assert.Throws<DomainException>(() => Loans.Renew(Reader2, id));
    }
}

public class ReservationTests : TestBase
{
    [Fact]
    public void Reserve_HoldsCopy_AndBlocksOthers()
    {
        Reservations.Reserve(Reader1, 1);
        Assert.Equal("reserved", CopyStatus("B00101"));
        Assert.Throws<DomainException>(() => Loans.Issue(Librarian, "R0002", "B00101"));
    }

    [Fact]
    public void Reserve_ThenIssueToSameReader_FulfilsReservation()
    {
        Reservations.Reserve(Reader1, 1);
        Loans.Issue(Librarian, "R0001", "B00101");
        Assert.Equal("fulfilled", C.Scalar<string>("SELECT status FROM reservations LIMIT 1"));
    }

    [Fact]
    public void Reserve_Twice_Fails()
    {
        Reservations.Reserve(Reader1, 1);
        Assert.Throws<DomainException>(() => Reservations.Reserve(Reader1, 1));
    }

    [Fact]
    public void Reservation_Expires_FreesCopy()
    {
        Reservations.Reserve(Reader1, 1);
        Clock.Today = new DateOnly(2026, 12, 20);
        Reservations.ExpireOld();
        Assert.Equal("available", CopyStatus("B00101"));
    }

    [Fact]
    public void Cancel_FreesCopy()
    {
        var id = Reservations.Reserve(Reader1, 1);
        Reservations.Cancel(Reader1, id);
        Assert.Equal("available", CopyStatus("B00101"));
    }
}

public class CatalogAndReportTests : TestBase
{
    [Fact]
    public void Search_IsCaseInsensitive_ForCyrillic()
    {
        var found = new CatalogService(C).Search(Reader1, "война");
        Assert.Contains(found, b => b.Title == "Война и мир");
    }

    [Fact]
    public void AddBook_CreatesCopies()
    {
        var id = new CatalogService(C).AddBook(Librarian, "978-5-00-000000-0", "Тест", "Автор Тестовый", 2024, 3);
        Assert.Equal(3, C.Scalar<long>("SELECT COUNT(*) FROM copies WHERE book_id = @b", ("@b", id)));
    }

    [Fact]
    public void Notifications_AreNotDuplicated()
    {
        Loans.Issue(Librarian, "R0001", "B00101");
        Clock.Today = new DateOnly(2026, 12, 29);
        var notes = new NotificationService(C, Clock);
        Assert.True(notes.Generate() >= 1);
        Assert.Equal(0, notes.Generate());
    }

    [Fact]
    public void DebtsCsv_ContainsOverdueReader()
    {
        Loans.Issue(Librarian, "R0001", "B00101");
        Clock.Today = new DateOnly(2027, 1, 2);
        var csv = System.Text.Encoding.UTF8.GetString(new ReportService(C, Clock).DebtsCsv(Librarian));
        Assert.Contains("Иванов Иван Иванович", csv);
        Assert.Contains("15,00", csv);
    }

    [Fact]
    public void Formular_ShowsDebt_AndQrIsPng()
    {
        Loans.Issue(Librarian, "R0001", "B00101");
        Clock.Today = new DateOnly(2027, 1, 2);
        var svc = new FormularService(C, Clock);
        Assert.Equal(1500, svc.Get(Reader1).DebtKop);
        var png = svc.QrPng(Reader1);
        Assert.Equal(0x89, png[0]);   // сигнатура PNG
    }
}
