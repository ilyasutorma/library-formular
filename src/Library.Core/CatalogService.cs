using Microsoft.Data.Sqlite;

namespace Library.Core;

public class CatalogService(SqliteConnection c)
{
    public List<BookInfo> Search(Actor a, string? q)
    {
        Rbac.Require(a, Permission.SearchCatalog);
        var like = "%" + (q ?? "").Trim().ToLowerInvariant() + "%";
        return c.Query(
            @"SELECT b.id, b.isbn, b.title, au.full_name, b.year,
                     (SELECT COUNT(*) FROM copies x WHERE x.book_id = b.id AND x.status = 'available'),
                     (SELECT COUNT(*) FROM copies x WHERE x.book_id = b.id)
              FROM books b JOIN authors au ON au.id = b.author_id
              WHERE lower_ru(b.title) LIKE @q OR lower_ru(au.full_name) LIKE @q
              ORDER BY b.title LIMIT 100",
            r => new BookInfo(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
                              r.IsDBNull(4) ? null : r.GetInt32(4), r.GetInt32(5), r.GetInt32(6)),
            ("@q", like));
    }

    public long AddBook(Actor a, string isbn, string title, string author, int? year, int copies)
    {
        Rbac.Require(a, Permission.ManageBooks);
        if (string.IsNullOrWhiteSpace(isbn) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(author))
            throw new DomainException("ISBN, название и автор обязательны");
        if (copies < 1 || copies > 50) throw new DomainException("Число экземпляров: от 1 до 50");
        try
        {
            return c.InTx(() =>
            {
                c.Exec("INSERT OR IGNORE INTO authors (full_name) VALUES (@n)", ("@n", author.Trim()));
                var authorId = c.Scalar<long>("SELECT id FROM authors WHERE full_name = @n", ("@n", author.Trim()));
                c.Exec("INSERT INTO books (isbn, title, author_id, year) VALUES (@i, @t, @a, @y)",
                    ("@i", isbn.Trim()), ("@t", title.Trim()), ("@a", authorId), ("@y", year));
                var bookId = c.Scalar<long>("SELECT last_insert_rowid()");
                for (var n = 1; n <= copies; n++)
                    c.Exec("INSERT INTO copies (book_id, inventory_no, barcode) VALUES (@b, @inv, @bc)",
                        ("@b", bookId), ("@inv", $"INV-{bookId}-{n}"), ("@bc", $"B{bookId:D3}{n:D2}"));
                c.Exec("INSERT INTO audit_log (user_id, action, details) VALUES (@u, 'BOOK_ADDED', @d)",
                    ("@u", a.UserId), ("@d", $"book={bookId} copies={copies}"));
                return bookId;
            });
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 19)
        {
            throw new DomainException("Книга с таким ISBN уже есть в каталоге");
        }
    }
}
