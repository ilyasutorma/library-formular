using System.Text;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Library.Core;

public class ReportService(SqliteConnection c, IClock clock)
{
    /// <summary>Задолженности: открытые просроченные выдачи (пеня считается на сегодня) и неоплаченные пени.</summary>
    public List<DebtRow> Debts(Actor a)
    {
        Rbac.Require(a, Permission.ViewDebts);
        var perDay = c.SettingInt("fine_per_day_kop");
        var rows = c.Query(
            @"SELECT l.id, rd.card_no, rd.full_name, b.title, l.due_at,
                     CAST(julianday(@t) - julianday(l.due_at) AS INTEGER) AS days, 0 AS fixed_kop
              FROM loans l JOIN readers rd ON rd.id = l.reader_id
                   JOIN copies x ON x.id = l.copy_id JOIN books b ON b.id = x.book_id
              WHERE l.returned_at IS NULL AND l.due_at < @t
              UNION ALL
              SELECT l.id, rd.card_no, rd.full_name, b.title, l.due_at, f.days_overdue, f.amount_kop
              FROM fines f JOIN loans l ON l.id = f.loan_id JOIN readers rd ON rd.id = l.reader_id
                   JOIN copies x ON x.id = l.copy_id JOIN books b ON b.id = x.book_id
              WHERE f.paid = 0
              ORDER BY 6 DESC",
            r =>
            {
                var days = r.GetInt32(5);
                var fixedKop = r.GetInt64(6);
                return new DebtRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                                   days, fixedKop > 0 ? fixedKop : days * perDay);
            },
            ("@t", clock.Today.Iso()));
        return rows;
    }

    public byte[] DebtsCsv(Actor a)
    {
        Rbac.Require(a, Permission.ExportReports);
        var sb = new StringBuilder("Билет;Читатель;Издание;Срок;Дней просрочки;Пеня (руб.)\n");
        foreach (var r in Debts(a))
            sb.Append($"{r.CardNo};{Esc(r.ReaderName)};{Esc(r.Title)};{r.DueAt};{r.DaysOverdue};{r.FineKop / 100},{r.FineKop % 100:00}\n");
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    static string Esc(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    public byte[] DebtsXlsx(Actor a)
    {
        Rbac.Require(a, Permission.ExportReports);
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Задолженности");
        var head = new[] { "Билет", "Читатель", "Издание", "Срок", "Дней просрочки", "Пеня (руб.)" };
        for (var i = 0; i < head.Length; i++) ws.Cell(1, i + 1).Value = head[i];
        ws.Row(1).Style.Font.Bold = true;
        var row = 2;
        foreach (var r in Debts(a))
        {
            ws.Cell(row, 1).Value = r.CardNo;
            ws.Cell(row, 2).Value = r.ReaderName;
            ws.Cell(row, 3).Value = r.Title;
            ws.Cell(row, 4).Value = r.DueAt;
            ws.Cell(row, 5).Value = r.DaysOverdue;
            ws.Cell(row, 6).Value = r.FineKop / 100m;
            row++;
        }
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public byte[] DebtsPdf(Actor a)
    {
        Rbac.Require(a, Permission.ExportReports);
        var rows = Debts(a);
        QuestPDF.Settings.License = LicenseType.Community;
        var font = Environment.GetEnvironmentVariable("PDF_FONT") ?? "Arial";
        var today = clock.Today.Iso();
        return Document.Create(doc => doc.Page(p =>
        {
            p.Size(PageSizes.A4.Landscape());
            p.Margin(30);
            p.DefaultTextStyle(x => x.FontFamily(font).FontSize(10));
            p.Header().Text($"Отчёт о задолженностях на {today}").FontSize(14).Bold();
            p.Content().PaddingVertical(10).Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(60); cd.RelativeColumn(3); cd.RelativeColumn(4);
                    cd.ConstantColumn(70); cd.ConstantColumn(50); cd.ConstantColumn(80);
                });
                t.Header(h =>
                {
                    foreach (var s in new[] { "Билет", "Читатель", "Издание", "Срок", "Дней", "Пеня" })
                        h.Cell().Border(1).Padding(3).Text(s).Bold();
                });
                foreach (var r in rows)
                {
                    t.Cell().Border(1).Padding(3).Text(r.CardNo);
                    t.Cell().Border(1).Padding(3).Text(r.ReaderName);
                    t.Cell().Border(1).Padding(3).Text(r.Title);
                    t.Cell().Border(1).Padding(3).Text(r.DueAt);
                    t.Cell().Border(1).Padding(3).Text(r.DaysOverdue.ToString());
                    t.Cell().Border(1).Padding(3).Text(Money.Fmt(r.FineKop));
                }
            });
            p.Footer().AlignCenter().Text(x => { x.Span("Стр. "); x.CurrentPageNumber(); });
        })).GeneratePdf();
    }
}
