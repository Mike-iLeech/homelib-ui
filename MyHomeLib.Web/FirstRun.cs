using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using MyHomeLib.Library;
using MyHomeLib.Web.Services;

namespace MyHomeLib.Web;

// Only the installer's one-shot container runs this command, before publishing any HTTP port.
internal static class FirstRun
{
    internal static int Configure()
    {
        static int Fail(string message)
        {
            Console.Error.WriteLine(message);
            return 1;
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var credentials = JsonSerializer.Deserialize<string[]>(Console.In.ReadToEnd());
        if (credentials is not [string name, string password] || !ShelfStore.ValidCredentials(name, password))
            return Fail("Проверьте имя и пароль администратора.");

        var files = new DirectoryInfo("/library").EnumerateFiles()
            .Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint) && !f.Name.Any(char.IsControl)
                && f.Name.IndexOfAny(['\\', ':']) < 0).ToArray();
        var indexes = files.Where(f => f.Extension.Equals(".inpx", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (indexes.Length != 1)
            return Fail("В папке с архивами должен быть один файл .inpx.");
        try
        {
            using var stream = indexes[0].OpenRead();
            if (!InpxReader.ReadLibrary(stream, new(), includeDeleted: true).Any())
                return Fail("В INPX нет книг.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Fail("Не удалось прочитать INPX.");
        }
        if (!files.Any(f => f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) && HasBooks(f)))
            return Fail("Не найден доступный ZIP с книгами FB2.");

        using var store = new ShelfStore("/data");
        using var db = store.Open();
        using var tx = db.BeginTransaction();
        var id = Guid.NewGuid().ToString("N");
        using var create = db.Sql("""
            INSERT INTO users(id,login,name,password) SELECT @p0,@p1,@p2,@p3 WHERE NOT EXISTS(SELECT 1 FROM users)
            """, id, name.ToUpperInvariant(), name, new PasswordHasher<string>().HashPassword(id, password));
        create.Transaction = tx;
        if (create.ExecuteNonQuery() != 1) return Fail("В базе уже есть пользователи.");
        using var admin = db.Sql("INSERT INTO administrator VALUES(1,@p0)", id);
        admin.Transaction = tx;
        admin.ExecuteNonQuery();
        tx.Commit();
        Console.WriteLine(indexes[0].FullName);
        return 0;
    }

    private static bool HasBooks(FileInfo archive)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archive.FullName);
            return zip.Entries.Any(e => e.FullName == e.Name && e.Name.IndexOfAny(['\\', ':']) < 0
                && e.Name.EndsWith(".fb2", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
