using Library.Core;
using Microsoft.Data.Sqlite;

namespace Library.Desktop;

/// <summary>Рабочее место библиотекаря: каталог, выдача/возврат, задолженности, уведомления.</summary>
public class MainForm : Form
{
    readonly Actor actor;
    readonly CatalogService catalog;
    readonly LoanService loans;
    readonly ReportService reports;
    readonly NotificationService notes;

    public MainForm(SqliteConnection c, IClock clock, Actor actor)
    {
        this.actor = actor;
        catalog = new CatalogService(c);
        loans = new LoanService(c, clock);
        reports = new ReportService(c, clock);
        notes = new NotificationService(c, clock);

        Text = $"Читательский формуляр - {actor.Login} ({actor.Role})";
        Width = 1000;
        Height = 600;
        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(CatalogTab());
        if (Rbac.Can(actor, Permission.IssueReturn)) tabs.TabPages.Add(LoanTab());
        if (Rbac.Can(actor, Permission.ViewDebts)) tabs.TabPages.Add(DebtTab());
        if (Rbac.Can(actor, Permission.ViewDebts)) tabs.TabPages.Add(NotifyTab());
        Controls.Add(tabs);
    }

    // Выполняет действие и показывает бизнес-ошибки пользователю.
    void Safe(Action action)
    {
        try { action(); }
        catch (DomainException e) { MessageBox.Show(e.Message, "Ошибка"); }
        catch (UnauthorizedAccessException e) { MessageBox.Show(e.Message, "Нет прав"); }
    }

    static TextBox Box(int left, int top, int width = 150) => new() { Left = left, Top = top, Width = width };
    static Button Btn(string text, int left, int top, int width = 130) => new() { Text = text, Left = left, Top = top, Width = width };
    static DataGridView Grid(int top) => new()
    {
        Left = 10, Top = top, Width = 960, Height = 400, ReadOnly = true, AllowUserToAddRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
    };

    TabPage CatalogTab()
    {
        var tab = new TabPage("Каталог");
        var q = Box(10, 10, 250);
        var find = Btn("Найти", 270, 9, 80);
        var grid = Grid(100);
        void Refresh() => Safe(() => grid.DataSource = catalog.Search(actor, q.Text));
        find.Click += (_, _) => Refresh();
        tab.Controls.AddRange(new Control[] { q, find, grid });

        if (Rbac.Can(actor, Permission.ManageBooks))
        {
            var isbn = Box(10, 50, 130); var title = Box(150, 50, 200); var author = Box(360, 50, 200);
            var year = Box(570, 50, 60); var copies = Box(640, 50, 40); copies.Text = "2";
            var add = Btn("Добавить книгу", 690, 49);
            add.Click += (_, _) => Safe(() =>
            {
                catalog.AddBook(actor, isbn.Text, title.Text, author.Text,
                    int.TryParse(year.Text, out var y) ? y : null, int.TryParse(copies.Text, out var n) ? n : 1);
                Refresh();
            });
            tab.Controls.AddRange(new Control[]
            {
                isbn, title, author, year, copies, add,
                new Label { Text = "ISBN / Название / Автор / Год / Экз.", Left = 10, Top = 75, Width = 400 },
            });
        }
        Refresh();
        return tab;
    }

    TabPage LoanTab()
    {
        var tab = new TabPage("Выдача и возврат");
        var reader = Box(150, 15, 250);
        var barcode = Box(150, 50, 250);
        var result = new Label { Left = 10, Top = 160, Width = 900, Height = 60 };
        var issue = Btn("Выдать", 150, 90); var ret = Btn("Принять возврат", 290, 90, 140);
        var pay = Btn("Оплатить пени читателя", 440, 90, 180);
        issue.Click += (_, _) => Safe(() => result.Text = $"Выдача оформлена, № {loans.Issue(actor, reader.Text, barcode.Text)}");
        ret.Click += (_, _) => Safe(() =>
        {
            var fine = loans.Return(actor, barcode.Text);
            result.Text = fine > 0 ? $"Возврат принят. Начислена пеня: {Money.Fmt(fine)}" : "Возврат принят без пени";
        });
        pay.Click += (_, _) => Safe(() => { loans.PayFines(actor, reader.Text); result.Text = "Пени читателя отмечены оплаченными"; });
        tab.Controls.AddRange(new Control[]
        {
            new Label { Text = "Билет или QR читателя", Left = 10, Top = 18, Width = 140 },
            new Label { Text = "Штрихкод экземпляра", Left = 10, Top = 53, Width = 140 },
            reader, barcode, issue, ret, pay, result,
        });
        return tab;
    }

    TabPage DebtTab()
    {
        var tab = new TabPage("Задолженности");
        var grid = Grid(50);
        var refresh = Btn("Обновить", 10, 10, 100);
        void Load() => Safe(() => grid.DataSource = reports.Debts(actor));
        refresh.Click += (_, _) => Load();
        void Export(string name, string filter, Func<byte[]> make) => Safe(() =>
        {
            using var dlg = new SaveFileDialog { FileName = name, Filter = filter };
            if (dlg.ShowDialog() == DialogResult.OK) File.WriteAllBytes(dlg.FileName, make());
        });
        var csv = Btn("CSV", 130, 10, 70); var xlsx = Btn("XLSX", 210, 10, 70); var pdf = Btn("PDF", 290, 10, 70);
        csv.Click += (_, _) => Export("debts.csv", "CSV|*.csv", () => reports.DebtsCsv(actor));
        xlsx.Click += (_, _) => Export("debts.xlsx", "Excel|*.xlsx", () => reports.DebtsXlsx(actor));
        pdf.Click += (_, _) => Export("debts.pdf", "PDF|*.pdf", () => reports.DebtsPdf(actor));
        tab.Controls.AddRange(new Control[] { refresh, csv, xlsx, pdf, grid });
        Load();
        return tab;
    }

    TabPage NotifyTab()
    {
        var tab = new TabPage("Уведомления");
        var grid = Grid(50);
        var gen = Btn("Сформировать", 10, 10, 130);
        void Load() => Safe(() => grid.DataSource = notes.Recent(actor));
        gen.Click += (_, _) => Safe(() =>
        {
            var n = notes.Generate();
            foreach (var p in notes.Pending()) notes.MarkSent(p.Id);
            MessageBox.Show($"Создано уведомлений: {n}");
            Load();
        });
        tab.Controls.AddRange(new Control[] { gen, grid });
        Load();
        return tab;
    }
}
