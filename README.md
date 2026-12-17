# Электронный читательский формуляр и книговыдача

Учебный проект производственной практики ПП.01.01 (специальность 09.02.07, вариант № 8).
Место практики: Центральная городская библиотека имени А.С. Пушкина.

Система состоит из трёх клиентов и одной базы данных:

| Часть | Технологии | Каталог |
|---|---|---|
| Ядро (бизнес-логика, RBAC, пени, отчёты) | C# 12, .NET 8, Microsoft.Data.Sqlite | `src/Library.Core` |
| REST API (JWT) для мобильного клиента | ASP.NET Core Minimal API | `src/Library.Api` |
| Рабочее место библиотекаря | Windows Forms | `src/Library.Desktop` |
| Мобильное приложение читателя | Kotlin, Android | `mobile/android` |
| База данных | SQLite, 3НФ, триггеры, индексы | `db/` |
| Тесты | xUnit, SQLite In-Memory | `tests/Library.Tests` |

## Возможности

- Каталог с поиском по названию и автору (регистронезависимо для кириллицы).
- Бронирование книги читателем из мобильного приложения (срок брони 3 дня).
- QR-формуляр читателя: библиотекарь вводит или сканирует содержимое QR при выдаче.
- Выдача и возврат по штрихкоду экземпляра, лимит 5 книг на руках.
- Продление срока (до 2 раз по 14 дней, только для непросроченных выдач).
- Пеня за просрочку: 5 руб. за день, начисляется при возврате; выдача должнику запрещена.
- Автоматические уведомления (за 2 дня до срока, о просрочке, об окончании брони) без дублей.
- Отчёт о задолженностях: CSV, XLSX, PDF.
- Роли: `Admin`, `Librarian`, `Reader` (RBAC), журнал действий `audit_log`.

## Запуск

### Тесты

```bash
dotnet test tests/Library.Tests
```

### REST API

```bash
cp .env.example .env          # задайте JWT_KEY
dotnet run --project src/Library.Api
```

Переменные окружения: `JWT_KEY` (не короче 32 символов), `DB_CONNECTION` (по умолчанию `Data Source=library.db`),
`SEED_DEMO=true` (создать демо-данные).

### Docker

```bash
cp .env.example .env
docker compose up --build     # API на http://localhost:8080, БД в томе dbdata
```

### Десктоп (Windows)

```bash
dotnet run --project src/Library.Desktop
```

### Мобильное приложение

Откройте `mobile/android` в Android Studio и запустите на эмуляторе (адрес API `http://10.0.2.2:8080`).

## Демо-учётные записи (только для разработки, смените пароли)

| Логин | Пароль | Роль |
|---|---|---|
| admin | admin123 | Admin |
| librarian | lib123 | Librarian |
| reader1 | reader123 | Reader (билет R0001) |
| reader2 | reader123 | Reader (билет R0002) |

## Проверка БД без .NET

```bash
python tools/verify_db.py     # триггеры, ограничения, EXPLAIN QUERY PLAN -> docs/verify_output.txt
```

## Структура

```
db/                схема и демо-данные SQLite
src/               C#-проекты (Core, Api, Desktop)
tests/             модульные тесты xUnit
mobile/android/    Android-клиент на Kotlin
docs/diagrams/     диаграммы draw.io (.drawio) и PNG
postman/           коллекция запросов Postman
tools/             скрипт проверки БД
```

## Диаграммы

Файлы `.drawio` в `docs/diagrams/` открываются в [draw.io](https://app.diagrams.net): ER-диаграмма (нотация Crow's Foot),
диаграмма вариантов использования, диаграмма последовательности «Выдача книги».
