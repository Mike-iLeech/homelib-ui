using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace MyHomeLib.Web.Services;

public sealed class ShelfStore : IDisposable
{
    private readonly string _connection;
    // Only public catalog IDs are cached. Account-specific filtering still runs on every request.
    internal MemoryCache Hits { get; } = new(new MemoryCacheOptions { SizeLimit = 120_000 });
    public void Dispose() => Hits.Dispose();

    public volatile bool Ready;
    public int Checked;
    public int Skipped;
    public volatile int Total;

    public volatile bool Switching;
    public string Catalog { get; }
    private readonly string _scope;
    public ShelfStore(string path, string catalog = "books", string? scope = null)
    {
        Catalog = catalog;
        _scope = scope ?? catalog;
        _connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(path, "shelf.db") }.ToString();
        using var db = Open();
        using var create = db.Sql("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS users(id TEXT PRIMARY KEY, login TEXT UNIQUE, name TEXT, password TEXT);
            CREATE TABLE IF NOT EXISTS administrator(slot INTEGER PRIMARY KEY CHECK(slot=1), owner TEXT NOT NULL REFERENCES users(id));
            CREATE TABLE IF NOT EXISTS account_access(owner TEXT PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
                blocked INTEGER NOT NULL, stamp TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS registration(slot INTEGER PRIMARY KEY CHECK(slot=1), enabled INTEGER NOT NULL);
            INSERT OR IGNORE INTO registration VALUES(1,1);
            CREATE TABLE IF NOT EXISTS active_catalog(slot INTEGER PRIMARY KEY, name TEXT, switching INTEGER, scope TEXT);
            INSERT OR IGNORE INTO active_catalog VALUES(1,'books',0,'books');
            CREATE TABLE IF NOT EXISTS marks(owner TEXT, uid TEXT, favorite INTEGER DEFAULT 0,
                status TEXT DEFAULT '', stars INTEGER DEFAULT 0, shelves TEXT DEFAULT '[]', downloaded INTEGER DEFAULT 0,
                PRIMARY KEY(owner,uid));
            CREATE TABLE IF NOT EXISTS follows(owner TEXT, author TEXT, since INTEGER, PRIMARY KEY(owner,author));
            CREATE TABLE IF NOT EXISTS presets(owner TEXT, name TEXT, query TEXT, PRIMARY KEY(owner,name));
            CREATE TABLE IF NOT EXISTS sources(archive TEXT PRIMARY KEY, stamp TEXT);
            CREATE TABLE IF NOT EXISTS books(uid TEXT PRIMARY KEY, archive TEXT, file TEXT, title TEXT,
                authors TEXT, people TEXT, series TEXT, num INTEGER, genres TEXT, lang TEXT, added TEXT,
                arrived INTEGER, work TEXT);
            CREATE INDEX IF NOT EXISTS byArchive ON books(archive);
            CREATE INDEX IF NOT EXISTS byDate ON books(arrived);
            CREATE INDEX IF NOT EXISTS byWork ON books(work);
            CREATE INDEX IF NOT EXISTS byTitle ON books(title);
            CREATE INDEX IF NOT EXISTS byAuthors ON books(authors);
            CREATE INDEX IF NOT EXISTS byAdded ON books(added);
            CREATE INDEX IF NOT EXISTS byLang ON books(lang);
            CREATE INDEX IF NOT EXISTS bySeries ON books(series,num IS NULL,num);
            CREATE INDEX IF NOT EXISTS bySeriesDesc ON books(series DESC,num IS NULL,num DESC);
            CREATE INDEX IF NOT EXISTS byGenres ON books(genres,lang);
            CREATE TABLE IF NOT EXISTS details(uid TEXT PRIMARY KEY, annotation TEXT, publisher TEXT,
                translator TEXT, year TEXT, isbn TEXT, failed INTEGER);
            CREATE INDEX IF NOT EXISTS byFailed ON details(failed);
            """);
        create.ExecuteNonQuery();

        // Index individual authors, including coauthors. Backfill once and update atomically with each ZIP.
        using (var setup = db.BeginTransaction())
        using (var people = db.Sql("SELECT 1 FROM sqlite_schema WHERE name='book_authors'"))
        {
            people.Transaction = setup;
            if (people.ExecuteScalar() == null)
            {
                people.CommandText = """
                    CREATE TABLE book_authors(name TEXT,uid TEXT,PRIMARY KEY(name,uid)) WITHOUT ROWID;
                    INSERT OR IGNORE INTO book_authors SELECT authorKey(j.value),b.uid FROM books b,json_each(b.people) j ORDER BY 1,2;
                    CREATE TRIGGER add_people AFTER INSERT ON books BEGIN
                        INSERT OR IGNORE INTO book_authors SELECT authorKey(value),new.uid FROM json_each(new.people);
                    END;
                    CREATE TRIGGER drop_people AFTER DELETE ON books BEGIN
                        DELETE FROM book_authors WHERE name IN (SELECT authorKey(value) FROM json_each(old.people)) AND uid=old.uid;
                    END;
                    """;
                people.ExecuteNonQuery();
            }
            setup.Commit();
        }

        // The original table allowed only one author per owner.
        using var tx = db.BeginTransaction();
        using var schema = db.Sql("SELECT pk FROM pragma_table_info('favorite_authors') WHERE name='author'");
        schema.Transaction = tx;
        bool singleAuthor = schema.ExecuteScalar() is 0L;
        using var authors = db.Sql("""
            CREATE TABLE IF NOT EXISTS favorite_authors(
                owner TEXT NOT NULL, author TEXT NOT NULL, PRIMARY KEY(owner,author));
            """);
        authors.Transaction = tx;
        if (singleAuthor)
        {
            authors.CommandText = "ALTER TABLE favorite_authors RENAME TO single_favorite_authors;"
                + authors.CommandText + """
                INSERT INTO favorite_authors(owner,author) SELECT owner,author FROM single_favorite_authors;
                DROP TABLE single_favorite_authors;
                """;
        }
        authors.ExecuteNonQuery();

        // Archive/file UIDs can refer to unrelated works on another share. Park marks under
        // their old bibliographic identity until the new shelf has been reconciled.
        using var last = db.Sql("SELECT name,switching FROM active_catalog WHERE slot=1");
        last.Transaction = tx;
        var previous = last.Rows(r => (Name: r.GetString(0), Pending: r.GetBoolean(1))).Single();
        Switching = previous.Pending;
        if (previous.Name != catalog)
        {
            ParkMarks(db, tx, null);
            Switching = true;
        }
        using var update = db.Sql("UPDATE active_catalog SET name=@p0,switching=@p1,scope=@p2", catalog, Switching, _scope);
        update.Transaction = tx;
        update.ExecuteNonQuery();
        tx.Commit();
    }

    public static bool ValidCredentials(string name, string password) =>
        System.Text.RegularExpressions.Regex.IsMatch(name, @"\A[\p{L}\p{Nd}_.-]{3,32}\z")
        && password.Length is >= 10 and <= 128;

    public SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        db.CreateFunction("authorKey", (string name) => name.ToUpperInvariant(), isDeterministic: true);
        using var setup = db.Sql("PRAGMA synchronous=NORMAL");
        setup.ExecuteNonQuery();
        return db;
    }

    internal static void ParkMarks(SqliteConnection db, SqliteTransaction tx, string? archive)
    {
        // Preserve the work before dropping an archive. Legacy marks already missing
        // their metadata can only be recovered under the original source path.
        using var park = db.Sql("""
            INSERT INTO marks(owner,uid,favorite,status,stars,shelves,downloaded)
            SELECT m.owner,m.uid || ':' || CASE WHEN b.uid IS NULL THEN 'missing-' || (SELECT scope FROM active_catalog)
                ELSE json_array(b.title,b.authors,b.lang) END,m.favorite,m.status,m.stars,m.shelves,m.downloaded
            FROM marks m LEFT JOIN books b ON b.uid=m.uid
            WHERE length(m.uid)=16 AND (@p0 IS NULL OR b.archive=@p0)
            ON CONFLICT(owner,uid) DO UPDATE SET downloaded=max(downloaded,excluded.downloaded);
            DELETE FROM marks WHERE length(uid)=16 AND (@p0 IS NULL OR uid IN (SELECT uid FROM books WHERE archive=@p0));
            """, archive);
        park.Transaction = tx;
        park.ExecuteNonQuery();
    }

    internal void ActivateMark(SqliteConnection db, SqliteTransaction tx, string owner, Search.BookDocument book)
    {
        // A restored archive can have a previously parked mark.
        using var restore = db.Sql("""
            UPDATE OR IGNORE marks SET uid=@p1 WHERE owner=@p0 AND uid IN (
                @p1 || ':' || json_array(@p2,@p3,@p4), @p1 || ':missing-' || @p5)
            """, owner, book.Uid, Fold(book.Title.Trim()), Fold(book.Authors.Trim()), book.Lang, _scope);
        restore.Transaction = tx;
        restore.ExecuteNonQuery();
    }

    public void RestoreMarks(SqliteConnection db)
    {
        using var tx = db.BeginTransaction();
        using var restore = db.Sql("""
            UPDATE OR IGNORE marks SET uid=substr(uid,1,16)
            WHERE length(uid)>16 AND EXISTS (
                SELECT 1 FROM books b WHERE b.uid=substr(marks.uid,1,16)
                AND substr(marks.uid,18) IN (json_array(b.title,b.authors,b.lang), 'missing-' || @p0));
            UPDATE active_catalog SET switching=0 WHERE slot=1;
            """, _scope);
        restore.Transaction = tx;
        restore.ExecuteNonQuery();
        tx.Commit();
        Switching = false;
    }

    public void Record(string? owner, IEnumerable<Search.BookDocument> books)
    {
        if (owner == null) return;
        using var db = Open();
        using var tx = db.BeginTransaction();
        // Until reconciliation, books may still identify the old work at this UID.
        using var pending = db.Sql("SELECT switching FROM active_catalog WHERE slot=1");
        pending.Transaction = tx;
        bool switching = Switching && pending.ExecuteScalar() is 1L;
        foreach (var book in books)
        {
            if (switching)
            {
                using var parked = db.Sql("""
                    INSERT INTO marks(owner,uid,downloaded)
                    VALUES(@p0,coalesce((SELECT uid FROM marks WHERE owner=@p0 AND uid=@p1 || ':missing-' || @p2),
                        @p1 || ':' || json_array(@p3,@p4,@p5)),@p6)
                    ON CONFLICT(owner,uid) DO UPDATE SET downloaded=excluded.downloaded
                    """, owner, book.Uid, _scope, Fold(book.Title.Trim()), Fold(book.Authors.Trim()), book.Lang, Now);
                parked.Transaction = tx;
                parked.ExecuteNonQuery();
                continue;
            }
            ActivateMark(db, tx, owner, book);
            using var cmd = db.Sql("""
                INSERT INTO marks(owner,uid,downloaded) VALUES(@p0,@p1,@p2)
                ON CONFLICT(owner,uid) DO UPDATE SET downloaded=excluded.downloaded
                """, owner, book.Uid, Now);
            cmd.Transaction = tx;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static string Fold(string? s) => Search.RussianText.Fold(s).ToLowerInvariant();
}

internal static class ShelfSql
{
    // Positional parameters are always values. Identifiers come from fixed server lists.
    public static SqliteCommand Sql(this SqliteConnection db, string sql, params object?[] values)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        for (int i = 0; i < values.Length; i++)
            cmd.Parameters.AddWithValue($"@p{i}", values[i] ?? DBNull.Value);
        return cmd;
    }

    public static List<T> Rows<T>(this SqliteCommand cmd, Func<SqliteDataReader, T> map)
    {
        using var reader = cmd.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }
}
