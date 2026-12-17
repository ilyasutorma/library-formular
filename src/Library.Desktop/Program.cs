using Library.Core;

namespace Library.Desktop;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        var cs = Environment.GetEnvironmentVariable("LIBRARY_DB") ?? "Data Source=library.db";
        var demo = Environment.GetEnvironmentVariable("LIBRARY_DEMO") != "0";
        var conn = Database.Open(cs);
        Database.Initialize(conn, demo);

        var auth = new AuthService(conn);
        Actor? actor = null;
        while (actor is null)
        {
            using var form = new LoginForm();
            if (form.ShowDialog() != DialogResult.OK) return;
            actor = auth.Login(form.LoginText, form.PasswordText);
            if (actor is null) MessageBox.Show("Неверный логин или пароль");
            else if (actor.Role == Role.Reader)
            {
                MessageBox.Show("Читателям доступно мобильное приложение");
                actor = null;
            }
        }
        Application.Run(new MainForm(conn, new SystemClock(), actor));
    }
}

class LoginForm : Form
{
    readonly TextBox login = new() { Left = 100, Top = 15, Width = 180 };
    readonly TextBox password = new() { Left = 100, Top = 50, Width = 180, UseSystemPasswordChar = true };
    public string LoginText => login.Text.Trim();
    public string PasswordText => password.Text;

    public LoginForm()
    {
        Text = "Вход";
        ClientSize = new Size(300, 130);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        var ok = new Button { Text = "Войти", Left = 100, Top = 85, DialogResult = DialogResult.OK };
        Controls.AddRange(new Control[]
        {
            new Label { Text = "Логин", Left = 15, Top = 18, Width = 80 },
            new Label { Text = "Пароль", Left = 15, Top = 53, Width = 80 },
            login, password, ok,
        });
        AcceptButton = ok;
    }
}
