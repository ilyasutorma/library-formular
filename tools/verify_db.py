"""Проверка схемы SQLite: триггеры, ограничения, планы запросов (EXPLAIN QUERY PLAN).
Запуск: python tools/verify_db.py   (результат печатается и сохраняется в docs/verify_output.txt)
"""
import sqlite3
import pathlib
import sys

root = pathlib.Path(__file__).resolve().parent.parent
out = []


def log(s=""):
    print(s)
    out.append(s)


db = sqlite3.connect(":memory:")
db.execute("PRAGMA foreign_keys = ON")
db.create_function("lower_ru", 1, lambda s: s.lower() if s else s)
db.executescript((root / "db/schema.sql").read_text(encoding="utf-8"))
db.executescript((root / "db/seed.sql").read_text(encoding="utf-8"))
db.execute("INSERT INTO users(login,password_hash,role_id) VALUES('reader1','x',3),('reader2','x',3),('lib','x',2)")
db.execute("INSERT INTO readers(user_id,card_no,full_name,qr_token) VALUES(1,'R0001','Иванов Иван Иванович','t1'),(2,'R0002','Петрова Анна Сергеевна','t2')")
db.commit()

log(f"SQLite {sqlite3.sqlite_version}")
log("Таблицы: " + ", ".join(r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name")))
log("Триггеры: " + ", ".join(r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type='trigger' ORDER BY name")))
log("Индексы: " + ", ".join(r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type='index' AND name LIKE '%x_%' ORDER BY name")))
log()

passed = failed = 0


def check(name, cond):
    global passed, failed
    if cond:
        passed += 1
    else:
        failed += 1
    log(f"[{'OK ' if cond else 'FAIL'}] {name}")


def status(bc):
    return db.execute("SELECT status FROM copies WHERE barcode=?", (bc,)).fetchone()[0]


def fails(sql, args=()):
    try:
        db.execute(sql, args)
        return False
    except sqlite3.IntegrityError as e:
        return str(e)


def issue(reader, bc, issued="2026-12-16", due="2026-12-30"):
    return fails("INSERT INTO loans(copy_id,reader_id,issued_at,due_at) VALUES((SELECT id FROM copies WHERE barcode=?),?,?,?)",
                 (bc, reader, issued, due))


log("== Сценарии триггеров и ограничений ==")
check("Выдача свободного экземпляра проходит", issue(1, "B00101") is False)
check("Триггер: экземпляр стал 'issued'", status("B00101") == "issued")
check("Триггер: повторная выдача того же экземпляра отклонена", "недоступен" in str(issue(2, "B00101")))
for bc in ("B00201", "B00301", "B00401", "B00501"):
    issue(1, bc)
check("Триггер: шестая книга читателю отклонена (лимит 5)", "лимит" in str(issue(1, "B00601")))
check("Возврат: UPDATE returned_at", fails("UPDATE loans SET returned_at='2026-12-20' WHERE copy_id=(SELECT id FROM copies WHERE barcode='B00101')") is False)
check("Триггер: после возврата экземпляр 'available'", status("B00101") == "available")
check("Журнал: есть LOAN_ISSUED и LOAN_RETURNED",
      db.execute("SELECT COUNT(DISTINCT action) FROM audit_log WHERE action IN ('LOAN_ISSUED','LOAN_RETURNED')").fetchone()[0] == 2)

check("Бронь свободного экземпляра проходит",
      fails("INSERT INTO reservations(copy_id,reader_id,created_at,expires_at) VALUES((SELECT id FROM copies WHERE barcode='B00101'),2,'2026-12-16','2026-12-19')") is False)
check("Триггер: экземпляр стал 'reserved'", status("B00101") == "reserved")
check("Триггер: выдача чужого забронированного экземпляра отклонена", "недоступен" in str(issue(1, "B00101")))
check("Выдача экземпляра владельцу брони проходит", issue(2, "B00101") is False)
check("Триггер: бронь стала 'fulfilled'", db.execute("SELECT status FROM reservations").fetchone()[0] == "fulfilled")

db.execute("INSERT INTO reservations(copy_id,reader_id,created_at,expires_at) VALUES((SELECT id FROM copies WHERE barcode='B00702'),2,'2026-12-16','2026-12-19')")
db.execute("UPDATE reservations SET status='expired' WHERE status='active'")
check("Триггер: истечение брони освобождает экземпляр", status("B00702") == "available")

check("FK: выдача несуществующему читателю отклонена", "FOREIGN KEY" in str(fails("INSERT INTO loans(copy_id,reader_id,issued_at,due_at) VALUES((SELECT id FROM copies WHERE barcode='B00802'),999,'2026-12-16','2026-12-30')")))
check("CHECK: срок раньше даты выдачи отклонён", "CHECK" in str(fails("UPDATE loans SET due_at='2020-01-01' WHERE id=1")))
check("UNIQUE: дубликат ISBN отклонён", "UNIQUE" in str(fails("INSERT INTO books(isbn,title,author_id) VALUES('978-5-17-000001-1','X',1)")))
check("Регистронезависимый поиск по кириллице", db.execute("SELECT COUNT(*) FROM books WHERE lower_ru(title) LIKE '%война%'").fetchone()[0] == 1)
check("Расчёт просрочки в SQL: 2026-12-30 -> 2027-01-02 = 3 дня",
      db.execute("SELECT CAST(julianday('2027-01-02')-julianday('2026-12-30') AS INTEGER)").fetchone()[0] == 3)
log(f"\nИтог: пройдено {passed}, провалено {failed}")

log("\n== EXPLAIN QUERY PLAN ==")
db.execute("ANALYZE")
queries = {
    "1. Просроченные открытые выдачи (отчёт о задолженностях)":
        "SELECT id FROM loans WHERE returned_at IS NULL AND due_at < '2027-01-02'",
    "2. Книги на руках у читателя (формуляр)":
        "SELECT id FROM loans WHERE reader_id = 1 AND returned_at IS NULL",
    "3. Свободный экземпляр книги (бронирование)":
        "SELECT id FROM copies WHERE book_id = 1 AND status = 'available' ORDER BY id LIMIT 1",
    "4. Поиск экземпляра по штрихкоду (выдача, возврат)":
        "SELECT id FROM copies WHERE barcode = 'B00101'",
    "5а. Поиск читателя по билету или QR через OR (до оптимизации)":
        "SELECT id FROM readers WHERE card_no = 'R0001' OR qr_token = 't1'",
    "5б. Тот же поиск через UNION (после оптимизации)":
        "SELECT id FROM readers WHERE card_no = 'R0001' UNION SELECT id FROM readers WHERE qr_token = 't1'",
    "6. Книги автора (каталог)":
        "SELECT b.title FROM books b WHERE b.author_id = 3",
    "7. Поиск по подстроке названия (LIKE '%...%')":
        "SELECT id FROM books WHERE lower_ru(title) LIKE '%война%'",
    "8. Активные брони читателя":
        "SELECT id FROM reservations WHERE reader_id = 2 AND status = 'active'",
}
for title, q in queries.items():
    log(f"\n{title}\n  SQL: {q}")
    for row in db.execute("EXPLAIN QUERY PLAN " + q):
        log("  -> " + row[3])

(root / "docs").mkdir(exist_ok=True)
(root / "docs/verify_output.txt").write_text("\n".join(out), encoding="utf-8")
sys.exit(1 if failed else 0)
