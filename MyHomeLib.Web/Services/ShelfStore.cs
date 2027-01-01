using Microsoft.Data.Sqlite;

namespace MyHomeLib.Web.Services;

public sealed class ShelfStore
{
    private readonly string _connection;
    public volatile bool Ready;
    public int Checked;
    public int Skipped;
    public volatile int Total;

    public ShelfStore(string path)
    {
        _connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(path, "shelf.db") }.ToString();
        using var db = Open();
        using var create = db.Sql("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS users(id TEXT PRIMARY KEY, login TEXT UNIQUE, name TEXT, password TEXT);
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
            CREATE TABLE IF NOT EXISTS details(uid TEXT PRIMARY KEY, annotation TEXT, publisher TEXT,
                translator TEXT, year TEXT, isbn TEXT, failed INTEGER);
            """);
        create.ExecuteNonQuery();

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
        tx.Commit();
    }

    public SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        using var setup = db.Sql("PRAGMA synchronous=NORMAL");
        setup.ExecuteNonQuery();
        return db;
    }

    public void Record(string? owner, IEnumerable<Search.BookDocument> books)
    {
        if (owner == null) return;
        using var db = Open();
        using var tx = db.BeginTransaction();
        foreach (var book in books)
        {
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
