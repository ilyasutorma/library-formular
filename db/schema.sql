-- Электронный читательский формуляр и книговыдача
-- СУБД: SQLite 3, схема в третьей нормальной форме (3НФ).
-- Даты хранятся в ISO-формате ГГГГ-ММ-ДД, деньги - в копейках (INTEGER).
PRAGMA foreign_keys = ON;

-- ---------- Справочники и пользователи ----------
CREATE TABLE IF NOT EXISTS roles (
    id   INTEGER PRIMARY KEY,
    name TEXT NOT NULL UNIQUE CHECK (name IN ('Admin', 'Librarian', 'Reader'))
);
INSERT OR IGNORE INTO roles (id, name) VALUES (1, 'Admin'), (2, 'Librarian'), (3, 'Reader');

CREATE TABLE IF NOT EXISTS users (
    id            INTEGER PRIMARY KEY,
    login         TEXT NOT NULL UNIQUE,
    password_hash TEXT NOT NULL,                -- PBKDF2-SHA256: итерации.соль.хеш
    role_id       INTEGER NOT NULL REFERENCES roles (id),
    is_active     INTEGER NOT NULL DEFAULT 1 CHECK (is_active IN (0, 1))
);

CREATE TABLE IF NOT EXISTS readers (
    id            INTEGER PRIMARY KEY,
    user_id       INTEGER UNIQUE REFERENCES users (id),
    card_no       TEXT NOT NULL UNIQUE,         -- номер читательского билета
    full_name     TEXT NOT NULL,
    phone         TEXT,
    email         TEXT,
    qr_token      TEXT NOT NULL UNIQUE,         -- содержимое QR-формуляра
    registered_at TEXT NOT NULL DEFAULT (date('now'))
);

-- ---------- Фонд ----------
CREATE TABLE IF NOT EXISTS authors (
    id        INTEGER PRIMARY KEY,
    full_name TEXT NOT NULL UNIQUE
);

CREATE TABLE IF NOT EXISTS books (
    id        INTEGER PRIMARY KEY,
    isbn      TEXT NOT NULL UNIQUE,
    title     TEXT NOT NULL,
    author_id INTEGER NOT NULL REFERENCES authors (id),
    year      INTEGER CHECK (year IS NULL OR year BETWEEN 1400 AND 2100)
);

CREATE TABLE IF NOT EXISTS copies (
    id           INTEGER PRIMARY KEY,
    book_id      INTEGER NOT NULL REFERENCES books (id),
    inventory_no TEXT NOT NULL UNIQUE,
    barcode      TEXT NOT NULL UNIQUE,
    status       TEXT NOT NULL DEFAULT 'available'
                 CHECK (status IN ('available', 'reserved', 'issued', 'lost'))
);

-- ---------- Выдачи, брони, пени, уведомления ----------
CREATE TABLE IF NOT EXISTS loans (
    id          INTEGER PRIMARY KEY,
    copy_id     INTEGER NOT NULL REFERENCES copies (id),
    reader_id   INTEGER NOT NULL REFERENCES readers (id),
    issued_at   TEXT NOT NULL,
    due_at      TEXT NOT NULL,
    returned_at TEXT,
    renewals    INTEGER NOT NULL DEFAULT 0 CHECK (renewals >= 0),
    issued_by   INTEGER REFERENCES users (id),
    CHECK (due_at >= issued_at)
);

CREATE TABLE IF NOT EXISTS reservations (
    id         INTEGER PRIMARY KEY,
    copy_id    INTEGER NOT NULL REFERENCES copies (id),
    reader_id  INTEGER NOT NULL REFERENCES readers (id),
    created_at TEXT NOT NULL,
    expires_at TEXT NOT NULL,
    status     TEXT NOT NULL DEFAULT 'active'
               CHECK (status IN ('active', 'fulfilled', 'cancelled', 'expired')),
    CHECK (expires_at >= created_at)
);

CREATE TABLE IF NOT EXISTS fines (
    id            INTEGER PRIMARY KEY,
    loan_id       INTEGER NOT NULL UNIQUE REFERENCES loans (id),
    days_overdue  INTEGER NOT NULL CHECK (days_overdue > 0),
    amount_kop    INTEGER NOT NULL CHECK (amount_kop > 0),
    calculated_at TEXT NOT NULL,
    paid          INTEGER NOT NULL DEFAULT 0 CHECK (paid IN (0, 1))
);

CREATE TABLE IF NOT EXISTS notifications (
    id         INTEGER PRIMARY KEY,
    reader_id  INTEGER NOT NULL REFERENCES readers (id),
    kind       TEXT NOT NULL CHECK (kind IN ('due_soon', 'overdue', 'reservation_expiring')),
    message    TEXT NOT NULL,
    created_at TEXT NOT NULL,
    sent       INTEGER NOT NULL DEFAULT 0 CHECK (sent IN (0, 1)),
    dedupe_key TEXT NOT NULL UNIQUE             -- защита от дублей уведомлений
);

CREATE TABLE IF NOT EXISTS settings (
    key   TEXT PRIMARY KEY,
    value TEXT NOT NULL
);
INSERT OR IGNORE INTO settings (key, value) VALUES
    ('loan_days', '14'),          -- срок выдачи
    ('renew_days', '14'),         -- на сколько дней продлевается
    ('max_renewals', '2'),        -- максимум продлений
    ('max_loans', '5'),           -- максимум книг на руках
    ('fine_per_day_kop', '500'),  -- пеня за день просрочки, 5 руб.
    ('reservation_days', '3'),    -- срок хранения брони
    ('notify_days_before', '2');  -- за сколько дней напоминать о возврате

CREATE TABLE IF NOT EXISTS audit_log (
    id      INTEGER PRIMARY KEY,
    at      TEXT NOT NULL DEFAULT (datetime('now')),
    user_id INTEGER,
    action  TEXT NOT NULL,
    details TEXT
);

-- ---------- Индексы ----------
CREATE INDEX IF NOT EXISTS ix_books_title        ON books (title);
CREATE INDEX IF NOT EXISTS ix_books_author       ON books (author_id);
CREATE INDEX IF NOT EXISTS ix_copies_book_status ON copies (book_id, status);
CREATE UNIQUE INDEX IF NOT EXISTS ux_loans_copy_open ON loans (copy_id) WHERE returned_at IS NULL;
CREATE INDEX IF NOT EXISTS ix_loans_reader_open  ON loans (reader_id) WHERE returned_at IS NULL;
CREATE INDEX IF NOT EXISTS ix_loans_due_open     ON loans (due_at) WHERE returned_at IS NULL;
CREATE INDEX IF NOT EXISTS ix_res_reader         ON reservations (reader_id, status);
CREATE UNIQUE INDEX IF NOT EXISTS ux_res_copy_active ON reservations (copy_id) WHERE status = 'active';
CREATE INDEX IF NOT EXISTS ix_notif_reader       ON notifications (reader_id, sent);

-- ---------- Триггеры ----------
-- Проверка перед выдачей: экземпляр свободен (или забронирован этим же читателем), лимит книг.
CREATE TRIGGER IF NOT EXISTS trg_loans_bi BEFORE INSERT ON loans
BEGIN
    SELECT RAISE(ABORT, 'Экземпляр недоступен для выдачи')
    WHERE NOT EXISTS (SELECT 1 FROM copies WHERE id = NEW.copy_id AND status = 'available')
      AND NOT EXISTS (SELECT 1 FROM reservations
                      WHERE copy_id = NEW.copy_id AND reader_id = NEW.reader_id AND status = 'active');
    SELECT RAISE(ABORT, 'Превышен лимит выдач читателя')
    WHERE (SELECT COUNT(*) FROM loans WHERE reader_id = NEW.reader_id AND returned_at IS NULL)
          >= (SELECT CAST(value AS INTEGER) FROM settings WHERE key = 'max_loans');
END;

-- После выдачи: экземпляр "выдан", бронь исполнена, запись в журнал.
CREATE TRIGGER IF NOT EXISTS trg_loans_ai AFTER INSERT ON loans
BEGIN
    UPDATE copies SET status = 'issued' WHERE id = NEW.copy_id;
    UPDATE reservations SET status = 'fulfilled'
     WHERE copy_id = NEW.copy_id AND reader_id = NEW.reader_id AND status = 'active';
    INSERT INTO audit_log (user_id, action, details)
    VALUES (NEW.issued_by, 'LOAN_ISSUED',
            'loan=' || NEW.id || ' copy=' || NEW.copy_id || ' reader=' || NEW.reader_id);
END;

-- После возврата: экземпляр снова свободен, запись в журнал.
CREATE TRIGGER IF NOT EXISTS trg_loans_au_return AFTER UPDATE OF returned_at ON loans
WHEN OLD.returned_at IS NULL AND NEW.returned_at IS NOT NULL
BEGIN
    UPDATE copies SET status = 'available' WHERE id = NEW.copy_id AND status = 'issued';
    INSERT INTO audit_log (user_id, action, details)
    VALUES (NEW.issued_by, 'LOAN_RETURNED', 'loan=' || NEW.id || ' copy=' || NEW.copy_id);
END;

-- Бронировать можно только свободный экземпляр; при брони он помечается "reserved".
CREATE TRIGGER IF NOT EXISTS trg_res_bi BEFORE INSERT ON reservations
WHEN NEW.status = 'active'
BEGIN
    SELECT RAISE(ABORT, 'Экземпляр недоступен для бронирования')
    WHERE NOT EXISTS (SELECT 1 FROM copies WHERE id = NEW.copy_id AND status = 'available');
END;

CREATE TRIGGER IF NOT EXISTS trg_res_ai AFTER INSERT ON reservations
WHEN NEW.status = 'active'
BEGIN
    UPDATE copies SET status = 'reserved' WHERE id = NEW.copy_id;
    INSERT INTO audit_log (user_id, action, details)
    VALUES (NULL, 'RESERVED', 'reservation=' || NEW.id || ' reader=' || NEW.reader_id);
END;

-- Отмена или истечение брони освобождает экземпляр.
CREATE TRIGGER IF NOT EXISTS trg_res_au AFTER UPDATE OF status ON reservations
WHEN OLD.status = 'active' AND NEW.status IN ('cancelled', 'expired')
BEGIN
    UPDATE copies SET status = 'available' WHERE id = NEW.copy_id AND status = 'reserved';
END;
