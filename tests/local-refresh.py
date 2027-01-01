"""Run with python3 tests/local-refresh.py IMAGE on a Docker host. Uses only synthetic books."""
import json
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


def wait_for(check):
    for _ in range(90):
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

    def launch(seconds):
        return container("--network", "container:" + engine, "-v", str(root) + ":/library:ro",
                         "-e", "Library__InpxPath=/library/library.inpx",
                         "-e", "Library__ArchiveDirectory=/library", "-e", "Library__LocalScanSeconds=" + seconds,
                         "-e", "Meili__IndexUid=legacy", "-e", "Meili__Url=http://127.0.0.1:7700", sys.argv[1])

    write_inpx(root / "library.inpx", ["Original", "Two", "Three", "Announced"])
    with launch("0"):
        wait_for(lambda: books() == 4)
    with launch("1"):
        wait_for(lambda: books() >= 4)
        with ZipFile(root / "4.zip", "w") as z:
            z.writestr("4.fb2", "fixture")
            z.writestr("44.fb2", "<FictionBook><description><title-info><book-title>LegacyBonus</book-title>"
                                 "</title-info></description></FictionBook>")
        def found():
            with urllib.request.urlopen(url + "/api/search?catalog=true&q=LegacyBonus", timeout=3) as response:
                return json.load(response)["total"] == 1
        wait_for(found)
    print("PASS migration from INPX-only index")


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
    print("PASS unchanged container IDs and PIDs")
