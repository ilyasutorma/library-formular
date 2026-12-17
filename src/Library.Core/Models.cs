namespace Library.Core;

public enum Role { Admin, Librarian, Reader }

public enum Permission
{
    SearchCatalog, Reserve, RenewOwn, ViewOwnFormular,
    IssueReturn, ManageBooks, ViewDebts, ExportReports, ManageUsers
}

/// <summary>Текущий пользователь (из JWT или формы входа).</summary>
public record Actor(long UserId, string Login, Role Role, long? ReaderId);

public record BookInfo(long Id, string Isbn, string Title, string Author, int? Year, int Available, int Total);
public record LoanInfo(long Id, string Title, string Barcode, string IssuedAt, string DueAt, string? ReturnedAt, int Renewals);
public record ReservationInfo(long Id, string Title, string CreatedAt, string ExpiresAt, string Status);
public record DebtRow(long LoanId, string CardNo, string ReaderName, string Title, string DueAt, int DaysOverdue, long FineKop);
public record NotificationInfo(long Id, long ReaderId, string Kind, string Message, string CreatedAt, bool Sent);
public record Formular(long ReaderId, string CardNo, string FullName, string QrPayload,
                       List<LoanInfo> Loans, List<ReservationInfo> Reservations, long DebtKop);

/// <summary>Нарушение бизнес-правила (в API превращается в HTTP 400).</summary>
public class DomainException(string message) : Exception(message);

public interface IClock { DateOnly Today { get; } }
public class SystemClock : IClock { public DateOnly Today => DateOnly.FromDateTime(DateTime.Now); }

public static class Money
{
    public static string Fmt(long kop) => $"{kop / 100}.{kop % 100:00} руб.";
}

/// <summary>Расчёт пени: дни просрочки × ставка за день.</summary>
public static class Fines
{
    public static int DaysOverdue(DateOnly due, DateOnly on) => Math.Max(0, on.DayNumber - due.DayNumber);
    public static long Calculate(DateOnly due, DateOnly on, long perDayKop) => DaysOverdue(due, on) * perDayKop;
}

/// <summary>Ролевая модель доступа (RBAC).</summary>
public static class Rbac
{
    static readonly Dictionary<Role, Permission[]> Map = new()
    {
        [Role.Reader] = new[] { Permission.SearchCatalog, Permission.Reserve, Permission.RenewOwn, Permission.ViewOwnFormular },
        [Role.Librarian] = new[] { Permission.SearchCatalog, Permission.IssueReturn, Permission.ManageBooks,
                                   Permission.ViewDebts, Permission.ExportReports },
        [Role.Admin] = Enum.GetValues<Permission>(),
    };

    public static bool Can(Actor a, Permission p) => Map[a.Role].Contains(p);

    public static void Require(Actor a, Permission p)
    {
        if (!Can(a, p)) throw new UnauthorizedAccessException($"Роль {a.Role} не имеет права {p}");
    }
}
