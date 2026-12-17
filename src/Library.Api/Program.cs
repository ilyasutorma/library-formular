using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Library.Core;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
var cs = builder.Configuration["DB_CONNECTION"] ?? "Data Source=library.db";
var jwtKey = builder.Configuration["JWT_KEY"];
if (string.IsNullOrEmpty(jwtKey) || jwtKey.Length < 32)
    throw new InvalidOperationException("Задайте JWT_KEY (не короче 32 символов) в переменных окружения или .env");

builder.Services.AddSingleton<IClock, SystemClock>();

builder.Services.AddScoped(_ => Database.Open(cs));
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<LoanService>();
builder.Services.AddScoped<ReservationService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<FormularService>();
builder.Services.AddHostedService<NotificationWorker>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = false,
        ValidateAudience = false,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
    };
});
builder.Services.AddAuthorization();

var app = builder.Build();

using (var init = Database.Open(cs))
    Database.Initialize(init, demo: builder.Configuration["SEED_DEMO"] == "true");

// Единая обработка ошибок: бизнес-правило -> 400, нет прав -> 403.
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (DomainException e) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { error = e.Message }); }
    catch (UnauthorizedAccessException e) { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsJsonAsync(new { error = e.Message }); }
});
app.UseAuthentication();
app.UseAuthorization();

static Actor ActorOf(ClaimsPrincipal u) => new(
    long.Parse(u.FindFirstValue("uid")!), u.FindFirstValue("login")!,
    Enum.Parse<Role>(u.FindFirstValue("role")!),
    long.TryParse(u.FindFirstValue("rid"), out var r) ? (long?)r : null);

string MakeJwt(Actor a)
{
    var claims = new List<Claim> { new("uid", a.UserId.ToString()), new("login", a.Login), new("role", a.Role.ToString()) };
    if (a.ReaderId is long rid) claims.Add(new Claim("rid", rid.ToString()));
    var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey!)), SecurityAlgorithms.HmacSha256);
    var token = new JwtSecurityToken(claims: claims, expires: DateTime.UtcNow.AddHours(8), signingCredentials: creds);
    return new JwtSecurityTokenHandler().WriteToken(token);
}

app.MapPost("/api/auth/login", (LoginRequest r, AuthService auth) =>
{
    var a = auth.Login(r.Login, r.Password);
    return a is null ? Results.Unauthorized() : Results.Ok(new { token = MakeJwt(a), role = a.Role.ToString() });
});

// Каталог и бронирование
app.MapGet("/api/books", (string? q, ClaimsPrincipal u, CatalogService s) => s.Search(ActorOf(u), q)).RequireAuthorization();
app.MapPost("/api/books", (NewBook b, ClaimsPrincipal u, CatalogService s) =>
    Results.Created("/api/books", new { id = s.AddBook(ActorOf(u), b.Isbn, b.Title, b.Author, b.Year, b.Copies) })).RequireAuthorization();
app.MapPost("/api/reservations", (ReserveRequest r, ClaimsPrincipal u, ReservationService s) =>
    Results.Ok(new { id = s.Reserve(ActorOf(u), r.BookId) })).RequireAuthorization();
app.MapDelete("/api/reservations/{id:long}", (long id, ClaimsPrincipal u, ReservationService s) =>
{ s.Cancel(ActorOf(u), id); return Results.NoContent(); }).RequireAuthorization();

// Формуляр читателя
app.MapGet("/api/me/formular", (ClaimsPrincipal u, FormularService s) => s.Get(ActorOf(u))).RequireAuthorization();
app.MapGet("/api/me/formular/qr", (ClaimsPrincipal u, FormularService s) => Results.File(s.QrPng(ActorOf(u)), "image/png")).RequireAuthorization();
app.MapGet("/api/me/loans", (ClaimsPrincipal u, LoanService s) => s.OwnLoans(ActorOf(u))).RequireAuthorization();
app.MapGet("/api/me/notifications", (ClaimsPrincipal u, NotificationService s) => s.ForReader(ActorOf(u))).RequireAuthorization();
app.MapPost("/api/loans/{id:long}/renew", (long id, ClaimsPrincipal u, LoanService s) =>
    Results.Ok(new { dueAt = s.Renew(ActorOf(u), id) })).RequireAuthorization();

// Работа библиотекаря
app.MapPost("/api/loans", (IssueRequest r, ClaimsPrincipal u, LoanService s) =>
    Results.Ok(new { loanId = s.Issue(ActorOf(u), r.Reader, r.Barcode) })).RequireAuthorization();
app.MapPost("/api/loans/return", (ReturnRequest r, ClaimsPrincipal u, LoanService s) =>
    Results.Ok(new { fineKop = s.Return(ActorOf(u), r.Barcode) })).RequireAuthorization();
app.MapGet("/api/debts", (ClaimsPrincipal u, ReportService s) => s.Debts(ActorOf(u))).RequireAuthorization();
app.MapGet("/api/reports/debts.csv", (ClaimsPrincipal u, ReportService s) =>
    Results.File(s.DebtsCsv(ActorOf(u)), "text/csv", "debts.csv")).RequireAuthorization();
app.MapGet("/api/reports/debts.xlsx", (ClaimsPrincipal u, ReportService s) =>
    Results.File(s.DebtsXlsx(ActorOf(u)), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "debts.xlsx")).RequireAuthorization();
app.MapGet("/api/reports/debts.pdf", (ClaimsPrincipal u, ReportService s) =>
    Results.File(s.DebtsPdf(ActorOf(u)), "application/pdf", "debts.pdf")).RequireAuthorization();

// Администратор
app.MapPost("/api/users", (NewUser n, ClaimsPrincipal u, AuthService s) =>
    Results.Created("/api/users", new { id = s.CreateUser(ActorOf(u), n.Login, n.Password, Enum.Parse<Role>(n.Role), n.FullName, n.CardNo) })).RequireAuthorization();

app.Run();

record LoginRequest(string Login, string Password);
record NewBook(string Isbn, string Title, string Author, int? Year, int Copies);
record ReserveRequest(long BookId);
record IssueRequest(string Reader, string Barcode);
record ReturnRequest(string Barcode);
record NewUser(string Login, string Password, string Role, string? FullName, string? CardNo);

/// <summary>Фоновая рассылка: раз в час снимает просроченные брони, формирует и "отправляет" уведомления.</summary>
public class NotificationWorker(IServiceScopeFactory scopes, ILogger<NotificationWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<ReservationService>().ExpireOld();
                var notes = scope.ServiceProvider.GetRequiredService<NotificationService>();
                notes.Generate();
                foreach (var n in notes.Pending())
                {
                    log.LogInformation("Уведомление читателю {Reader}: {Message}", n.ReaderId, n.Message);
                    notes.MarkSent(n.Id);
                }
            }
            catch (Exception e)
            {
                log.LogError(e, "Ошибка фоновой рассылки");
            }
            await Task.Delay(TimeSpan.FromHours(1), ct);
        }
    }
}
