"""Run with python3 tests/local-refresh.py IMAGE on a Docker host. Uses only synthetic books."""
import json
import os
import subprocess
import sys
import time
import urllib.request
from contextlib import contextmanager
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile


def docker(*args):
    return subprocess.check_output(["docker", *args], text=True, timeout=30).strip()


@contextmanager
def container(*args):
    cid = docker("run", "--rm", "-d", "--pull=never", *args)
    identity = "{{.Id}} {{.State.Pid}} {{.Name}} {{.Path}} {{json .Args}}"
    initial = docker("inspect", "-f", identity, cid)
    try:
        yield cid
        assert docker("inspect", "-f", identity, cid) == initial
    finally:
        if docker("inspect", "-f", identity, cid) == initial:
            docker("stop", cid)


def wait_for(check, attempts=90):
    for _ in range(attempts):
        try:
            if check():
                return
        except OSError:
            pass
        time.sleep(0.25)
    raise AssertionError("Timed out waiting for " + str(check))


def write_inpx(path, titles, deleted=(), extra=False):
    with ZipFile(path, "w") as z:
        for i, title in enumerate(titles, 1):
            row = "\x04".join(["Test,Author", "sf", title, "", "", str(i), "100",
                               str(i), "1" if i in deleted else "0", "fb2", "2026-01-01", "en"])
            if extra and i == 3:
                row += "\n" + "\x04".join(["Test,Author", "sf", "CatalogExtra", "", "", "4", "100",
                                           "4", "1" if 4 in deleted else "0", "fb2", "2026-01-01", "en"])
            z.writestr(f"{i}.inp", row)


def verify(root, url):
    def get(path):
        with urllib.request.urlopen(url + path, timeout=3) as response:
            return response.read()

    def status():
        return json.loads(get("/api/status"))

    def search():
        return json.loads(get("/api/search?catalog=true"))["books"]

    data = b'<FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0"><description><title-info>' \
           b'<author><first-name>Test</first-name><last-name>Writer</last-name></author>' \
           b'<genre>sf</genre><book-title>Standalone</book-title><lang>en</lang>' \
           b'</title-info></description><body/></FictionBook>'
    wait_for(lambda: status()["ready"])
    assert [b["title"] for b in search()] == ["Original"]
    with ZipFile(root / "2.zip", "w") as z:
        z.writestr("2.fb2", data)
        z.writestr("22.fb2", data.replace(b"Standalone", b"Bonus"))
        z.writestr("bad.fb2", data, compress_type=ZIP_DEFLATED)
        offset = z.getinfo("bad.fb2").header_offset + 30 + len("bad.fb2")
    with (root / "2.zip").open("r+b") as f:
        f.seek(offset)
        f.write(b"\xff")  # Invalid DEFLATE block in just the last entry.
    wait_for(lambda: status()["totalBooks"] == 3)
    assert sorted(b["title"] for b in search()) == ["Announced", "Bonus", "Original"]
    print("PASS archive announced at first startup, including unlisted FB2")
    write_inpx(root / "library.inpx", ["Original"])
    second = root / "7.zip"
    second.write_bytes(b"partial")
    time.sleep(3)
    assert status()["ready"] and len(search()) == 3
    with ZipFile(second, "w") as z:
        z.writestr("7.fb2", data)
    wait_for(lambda: status()["totalBooks"] == 4)
    book = next(b for b in search() if b["title"] == "Standalone")
    assert book["authors"] == "Test Writer" and book["genres"] == ["sf"]
    assert get("/download/" + book["uid"]) == data
    inpx = root / "library.inpx"
    inpx.write_bytes(b"partial")
    time.sleep(3)
    assert status()["ready"] and len(search()) == 4
    write_inpx(inpx, ["Original", "Official", "Third"], extra=True)
    wait_for(lambda: sorted(b["title"] for b in search()) == ["Bonus", "Official", "Original", "Standalone"])
    with ZipFile(root / "3.zip", "w") as z:
        z.writestr("3.fb2", data)
    wait_for(lambda: status()["totalBooks"] == 5)
    with ZipFile(root / "3.zip", "a") as z:
        z.writestr("4.fb2", data.replace(b"Standalone", b"Extra"))
        z.writestr("5.fb2", data.replace(b"Standalone", b"Unlisted"))
    wait_for(lambda: status()["totalBooks"] == 7)
    assert sorted(b["title"] for b in search()) == [
        "Bonus", "CatalogExtra", "Official", "Original", "Standalone", "Third", "Unlisted"]
    assert get("/download/" + book["uid"]) == data
    before = status()["indexedAt"]
    time.sleep(3)
    assert status()["indexedAt"] == before
    write_inpx(inpx, ["Original", "Official", "Updated"])
    wait_for(lambda: any(b["title"] == "Updated" for b in search()))
    assert any(b["title"] == "CatalogExtra" for b in search())
    with ZipFile(root / "6.zip", "w") as z:
        z.writestr("6.fb2", data)
    wait_for(lambda: status()["totalBooks"] == 8)
    print("PASS partial ZIP, ZIP-only, broken INPX, partial INPX before ZIP, stable UID, idle scan")


def verify_withdrawals(root, url):
    def books():
        with urllib.request.urlopen(url + "/api/search?catalog=true", timeout=3) as response:
            return sorted(b["title"] for b in json.load(response)["books"])

    wait_for(lambda: books() == ["Official", "Original", "Updated"])
    write_inpx(root / "library.inpx", ["Original", "Official", "Third", "Missing"])
    wait_for(lambda: books() == ["Official", "Original", "Third"])
    write_inpx(root / "library.inpx", ["Original", "Official"], deleted=[2])
    wait_for(lambda: books() == ["Original", "Third"])
    write_inpx(root / "library.inpx", ["Original", "Official"])
    wait_for(lambda: books() == ["Official", "Original", "Third"])
    print("PASS explicit withdrawal, omitted archive retained, reinstatement")
    titles = ["Original", "Official", "Updated"]
    archive = root / "3.zip"
    with ZipFile(archive, "w") as z:
        z.writestr("3.fb2", "fixture")
    write_inpx(root / "library.inpx", titles, extra=True)
    wait_for(lambda: books() == ["Official", "Original", "Updated"])
    with ZipFile(archive, "a") as z:
        z.writestr("4.fb2", "fixture")
    complete = ["CatalogExtra", "Official", "Original", "Updated"]
    wait_for(lambda: books() == complete)
    archive.rename(root / "3.part")
    write_inpx(root / "library.inpx", titles, deleted=[4], extra=True)
    wait_for(lambda: books() == ["Official", "Original", "Updated"])
    write_inpx(root / "library.inpx", titles, extra=True)
    (root / "3.part").rename(archive)
    wait_for(lambda: books() == complete)
    print("PASS partial ZIP contents, reinstatement after unavailable ZIP")


def verify_upgrade(root, url):
    def books():
        with urllib.request.urlopen(url + "/api/search?catalog=true", timeout=3) as response:
            return json.load(response)["total"]

    def launch(seconds, filtered=False):
        return container("--network", "container:" + engine, "-v", str(root) + ":/library:ro",
                         "-e", "Library__InpxPath=/library/library.inpx",
                         "-e", "Library__ArchiveDirectory=/library", "-e", "Library__LocalScanSeconds=" + seconds,
                         "-e", "Library__IncludeDeleted=" + str(not filtered),
                         "-e", "Library__RemoveMissingArchives=" + str(filtered),
                         "-e", "Meili__IndexUid=legacy" + str(filtered),
                         "-e", "Meili__Url=http://127.0.0.1:7700", sys.argv[1])

    write_inpx(root / "library.inpx", ["Original", "Two", "Three", "Announced"])
    with launch("0"):
        wait_for(lambda: books() == 4)
    with launch("1"):
        # Search is ready before the legacy ZIP baseline is saved.
        def migrated():
            state = docker("exec", engine, "curl", "-fsS",
                           "http://127.0.0.1:7700/indexes/legacyFalse_meta/documents/state")
            return "1.zip" in (json.loads(state).get("localZips") or {})
        wait_for(migrated)
        with ZipFile(root / "4.zip", "w") as z:
            z.writestr("4.fb2", "fixture")
            z.writestr("44.fb2", "<FictionBook><description><title-info><book-title>LegacyBonus</book-title>"
                                 "</title-info></description></FictionBook>")
        def found():
            with urllib.request.urlopen(url + "/api/search?catalog=true&q=LegacyBonus", timeout=3) as response:
                return json.load(response)["total"] == 1
        wait_for(found)
    print("PASS migration from INPX-only index")
    with launch("0", filtered=True):
        wait_for(lambda: books() == 4)
    with launch("1", filtered=True) as app:
        wait_for(lambda: books() == 4)
        time.sleep(2)
        for i in range(1, 4):
            (root / f"{i}.zip").touch()
        (root / "4.zip").rename(root / "4.part")
        wait_for(lambda: books() == 3)
        cli = subprocess.run(["docker", "exec", app, "dotnet", "MyHomeLib.Web.dll", "index", "--force"],
                             capture_output=True, text=True, timeout=30)
        assert cli.returncode == 1 and "RemoveMissingArchives" in cli.stdout + cli.stderr
        assert books() == 3
    with launch("1", filtered=True):
        wait_for(lambda: books() == 3)
        (root / "4.part").rename(root / "4.zip")
        wait_for(lambda: books() == 4)
    print("PASS removal and restoration after filtered INPX-only migration")


def verify_interrupted_start(folder, engine, url, image):
    root = Path(folder) / "cold"
    root.mkdir()
    titles = ["First", "Second"]
    write_inpx(root / "library.inpx", titles)
    with ZipFile(root / "1.zip", "w") as z:
        for i in range(80):
            z.writestr(f"{i}.fb2", "<FictionBook><description><title-info><book-title>Cold</book-title>"
                                   "</title-info></description></FictionBook>")
    with ZipFile(root / "2.zip", "w") as z:
        z.writestr("2.fb2", "fixture")

    def launch(filtered=False):
        return container("--network", "container:" + engine, "-v", str(root) + ":/library:ro",
                         "-e", "Library__InpxPath=/library/library.inpx", "-e", "Library__IndexBatchSize=1",
                         "-e", "Library__ArchiveDirectory=/library", "-e", "Library__LocalScanSeconds=1",
                         "-e", "Library__RemoveMissingArchives=true", "-e", "Library__IncludeDeleted=" + str(not filtered),
                         "-e", "Meili__IndexUid=cold", "-e", "Meili__Url=http://127.0.0.1:7700", image)

    def ready(total):
        with urllib.request.urlopen(url + "/api/status", timeout=3) as response:
            status = json.load(response)
            return status["ready"] and status["totalBooks"] == total

    with launch():
        def partial():
            stats = docker("exec", engine, "curl", "-sS", "http://127.0.0.1:7700/indexes/cold/stats")
            return 0 < json.loads(stats).get("numberOfDocuments", 0) < 80
        wait_for(partial)
    (root / "1.zip").rename(root / "1.part")
    with launch():
        wait_for(lambda: ready(1))
    write_inpx(root / "library.inpx", titles, deleted=[1, 2])
    with ZipFile(root / "1.zip", "w") as z:
        z.writestr("1.fb2", "fixture")
    with launch(filtered=True):
        wait_for(lambda: ready(0))
        write_inpx(root / "library.inpx", titles)
        wait_for(lambda: ready(2))
    print("PASS interrupted first import and mode change with explicit withdrawals")


def verify_removals(folder, engine, url, image):
    root = Path(folder) / "catalog"
    root.mkdir()
    write_inpx(root / "library.inpx", ["First", "Second", "Third"])
    data = b"<FictionBook><description><title-info><book-title>Extra</book-title>" \
           b"</title-info></description></FictionBook>"
    for name in ["1", "2", "3", "O'Neil", "o'neil"]:
        with ZipFile(root / (name + ".zip"), "w") as z:
            z.writestr(name + ".fb2", data)

    def get(path):
        with urllib.request.urlopen(url + path, timeout=3) as response:
            return response.read()

    def count():
        return json.loads(get("/api/status"))["totalBooks"]

    def books():
        return {b["archive"]: (b["title"], b["uid"])
                for b in json.loads(get("/api/search?catalog=true"))["books"]}

    with container("--network", "container:" + engine, "-v", folder + ":/library:ro",
                   "-e", "Library__InpxPath=/library/catalog/library.inpx",
                   "-e", "Library__ArchiveDirectory=/library/catalog", "-e", "Library__LocalScanSeconds=1",
                   "-e", "Library__RemoveMissingArchives=true", "-e", "Meili__IndexUid=removals",
                   "-e", "Library__IndexBatchSize=1",
                   "-e", "Meili__Url=http://127.0.0.1:7700", image):
        wait_for(lambda: count() == 5)
        original = books()
        assert len(original) == 5

        interrupted = root / "interrupted.zip"
        with ZipFile(interrupted, "w") as z:
            for i in range(60):
                z.writestr(f"{i}.fb2", data)
        wait_for(lambda: interrupted.name in books())
        interrupted.rename(root / "interrupted.part")
        wait_for(lambda: books() == original)
        assert count() == 5
        print("PASS cleanup of partially imported ZIP")

        # A failed enumeration, an empty mount, and a mount with only its INPX.
        offline = root.with_name("offline")
        root.rename(offline)
        time.sleep(4)
        assert books() == original
        root.mkdir()
        time.sleep(4)
        assert books() == original
        write_inpx(root / "library.inpx", ["First", "Second", "Third"])
        time.sleep(5)
        assert books() == original
        (root / "library.inpx").unlink()
        root.rmdir()
        offline.rename(root)
        time.sleep(3)

        first = root / "1.zip"
        first.rename(root / "1.part")
        time.sleep(1.2)
        (root / "1.part").rename(first)
        time.sleep(3)
        assert books() == original
        first.rename(root / "1.part")
        (root / "2.zip").rename(root / "2.part")
        time.sleep(5)
        assert books() == original
        (root / "library.inpx").rename(root / "offline.inpx")
        (root / "2.part").rename(root / "2.zip")
        time.sleep(5)
        assert books() == original
        (root / "offline.inpx").rename(root / "library.inpx")
        wait_for(lambda: count() == 4)
        assert books() == {k: v for k, v in original.items() if k != "1.zip"}
        (root / "1.part").rename(first)
        wait_for(lambda: count() == 5)
        assert books() == original
        assert get("/download/" + original["1.zip"][1]) == data

        extra = root / "O'Neil.zip"
        extra.rename(root / "extra.part")
        wait_for(lambda: count() == 4)
        assert books() == {k: v for k, v in original.items() if k != extra.name}
        (root / "extra.part").rename(extra)
        wait_for(lambda: count() == 5)
        assert books() == original

        # A corrupt witness must prevent removal, without stopping unrelated additions.
        first.rename(root / "1.part")
        for name in set(original) - {first.name}:
            path = root / name
            path.rename(root / (name + ".bak"))
            path.write_bytes(b"bad")
            old = (root / (name + ".bak")).stat()
            with path.open("ab") as f:
                f.truncate(old.st_size)
            os.utime(path, ns=(old.st_atime_ns, old.st_mtime_ns))
        time.sleep(5)
        assert count() == 5 and books() == original
        with ZipFile(root / "new.zip", "w") as z:
            z.writestr("new.fb2", data)
        wait_for(lambda: count() == 6)
        assert first.name in books()
        for name in set(original) - {first.name}:
            (root / (name + ".bak")).replace(root / name)
        (root / "1.part").rename(first)
        wait_for(lambda: len(books()) == 6)
    print("PASS share outage, empty mount, missing INPX, mass loss, temporary loss, exact removal and restoration")

    # Force a cold rebuild against a readable directory with unreadable ZIP contents.
    # The live Meilisearch data must survive until the replacement is complete.
    first.rename(root / "1.part")
    first.write_bytes(b"partial")
    with container("--network", "container:" + engine, "-v", folder + ":/library:ro",
                   "-e", "Library__InpxPath=/library/catalog/library.inpx",
                   "-e", "Library__ArchiveDirectory=/library/catalog", "-e", "Library__LocalScanSeconds=1",
                   "-e", "Library__RemoveMissingArchives=true", "-e", "Library__ForceReindex=true",
                   "-e", "Meili__IndexUid=removals", "-e", "Meili__Url=http://127.0.0.1:7700", image) as app:
        wait_for(lambda: "Keeping the existing index" in docker("logs", "--tail", "60", app))
        stats = docker("exec", engine, "curl", "-fsS", "http://127.0.0.1:7700/indexes/removals/stats")
        assert json.loads(stats)["numberOfDocuments"] == 6
        assert count() == 6 and all(books()[name] == book for name, book in original.items())
        before = json.loads(get("/api/status"))["indexedAt"]
        (root / "1.part").replace(first)
        # Startup retries after 15 seconds, then builds and swaps two indexes.
        wait_for(lambda: json.loads(get("/api/status"))["indexedAt"] != before, attempts=200)
        assert count() == 6
        assert all(books()[name] == book for name, book in original.items())
    print("PASS failed replacement retained index, healthy replacement succeeded")

    # Lose a known ZIP between scans while the forced rebuild is waiting for stable files.
    with container("--network", "container:" + engine, "-v", folder + ":/library:ro",
                   "-e", "Library__InpxPath=/library/catalog/library.inpx",
                   "-e", "Library__ArchiveDirectory=/library/catalog", "-e", "Library__LocalScanSeconds=3",
                   "-e", "Library__RemoveMissingArchives=true", "-e", "Library__ForceReindex=true",
                   "-e", "Meili__IndexUid=removals", "-e", "Meili__Url=http://127.0.0.1:7700", image) as app:
        wait_for(lambda: "collection fingerprint" in docker("logs", "--tail", "60", app))
        first.rename(root / "1.part")
        wait_for(lambda: "Keeping the existing index" in docker("logs", "--tail", "60", app))
        assert count() == 6 and books()[first.name] == original[first.name]
        (root / "1.part").replace(first)
    print("PASS existing search stays available across missing ZIP during forced rebuild")

    write_inpx(root / "library.inpx", ["First", "Second", "Third"], extra=True)
    first.rename(root / "1.part")
    with container("--network", "container:" + engine, "-v", folder + ":/library:ro",
                   "-e", "Library__InpxPath=/library/catalog/library.inpx",
                   "-e", "Library__ArchiveDirectory=/library/catalog", "-e", "Library__LocalScanSeconds=1",
                   "-e", "Library__RemoveMissingArchives=true", "-e", "Library__ForceReindex=true",
                   "-e", "Meili__IndexUid=removals", "-e", "Meili__Url=http://127.0.0.1:7700", image):
        wait_for(lambda: count() == 5)
        assert first.name not in books()
        (root / "1.part").replace(first)
        wait_for(lambda: count() == 6)
        assert books()[first.name] == original[first.name]
        with ZipFile(root / "3.zip", "a") as z:
            z.writestr("4.fb2", data)
        wait_for(lambda: count() == 7)
    print("PASS permanent ZIP loss, partial INPX contents during rebuild, then monitoring resumed")


if __name__ == "__main__":
    with TemporaryDirectory() as folder, container(
        "-p", "127.0.0.1::8080", "-e", "MEILI_NO_ANALYTICS=true",
        "getmeili/meilisearch:v1.24"
    ) as engine:
        root = Path(folder)
        root.chmod(0o755)
        write_inpx(root / "library.inpx", ["Original", "Announced"])
        (root / "2.zip").write_bytes(b"partial on first start")
        with ZipFile(root / "1.zip", "w") as z:
            z.writestr("1.fb2", "fixture")
        url = "http://" + docker("port", engine, "8080/tcp")
        for check, deleted in [(verify, "true"), (verify_withdrawals, "false")]:
            with container("--network", "container:" + engine, "-v", folder + ":/library:ro",
                           "-e", "Library__InpxPath=/library/library.inpx",
                           "-e", "Library__ArchiveDirectory=/library", "-e", "Library__LocalScanSeconds=1",
                           "-e", "Library__IncludeDeleted=" + deleted,
                           "-e", "Meili__Url=http://127.0.0.1:7700", sys.argv[1]) as app:
                try:
                    check(root, url)
                except Exception:
                    print(docker("logs", "--tail", "30", app))
                    raise
        verify_upgrade(root, url)
        verify_interrupted_start(folder, engine, url, sys.argv[1])
        verify_removals(folder, engine, url, sys.argv[1])
    print("PASS unchanged container IDs and PIDs")
