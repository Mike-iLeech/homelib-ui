"""Run python3 tests/change-library.py IMAGE on a Linux Docker host."""
import http.cookiejar
import importlib
import json
import socket
import sqlite3
import sys
import tempfile
import threading
import urllib.error
import urllib.request
from pathlib import Path
from zipfile import ZipFile

helpers = importlib.import_module("local-refresh")
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import install
import manage

password = "only-for-this-test"
install.IMAGE = sys.argv[1]


def api(path, body=None, code=200):
    req = urllib.request.Request(url + "/api/shelf/" + path,
                                 json.dumps(body).encode() if body is not None else None,
                                 {"X-Shelf": owner, "Content-Type": "application/json"})
    try:
        with client.open(req, timeout=5) as response:
            assert response.status == code
            if code != 204:
                return json.load(response)
    except urllib.error.HTTPError as error:
        if error.code != code:
            raise


def library(path, title):
    path.mkdir()
    helpers.write_inpx(path / (title + ".inpx"), [title])
    with ZipFile(path / "1.zip", "w") as archive:
        archive.writestr("1.fb2", f"<FictionBook><description><title-info><annotation>{title}</annotation>"
                                  "</title-info></description></FictionBook>")


def title():
    with urllib.request.urlopen(url + "/api/search?catalog=true", timeout=5) as response:
        return json.load(response)["books"][0]["title"]


with tempfile.TemporaryDirectory() as folder:
    root = install.ROOT = Path(folder)
    config = install.CONFIG = root / ".homelib" / "compose.json"
    first, second = root / "Books $A", root / "Книги $B"
    library(first, "Original")
    library(second, "Replaced")
    for folder in (first, second):
        with ZipFile(folder / "covers.zip", "w") as archive:
            archive.writestr("cover.jpg", b"cover")
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        address = "127.0.0.1:" + str(sock.getsockname()[1])
    url = "http://" + address
    install.configure(str(first), "Admin", password, password, address)
    project = manage.attach(config)
    project["services"]["app"]["environment"]["Library__LocalScanSeconds"] = "1"
    manage.save(config, project)
    threading.Thread(target=manage.serve, args=(config,), daemon=True).start()
    try:
        # Expose only the synthetic shelf so the test can pause reconciliation at an archive boundary.
        shelf = root / "shelf"
        shelf.mkdir()
        install.compose(config, "run", "--rm", "-T", "--no-deps", "-v", str(shelf) + ":/fixture",
                        "--entrypoint", "cp", "app", "-r", "/data/.", "/fixture/")
        mounts = project["services"]["app"]["volumes"]
        mounts[mounts.index("shelf:/data")] = str(shelf) + ":/data"
        helpers.docker("volume", "rm", project["name"] + "_shelf")
        del project["volumes"]["shelf"]
        manage.save(config, project)
        install.compose(config, "up", "-d", "meilisearch")
        manage.start(config, "app")
        assert title() == "Original"
        for name in ("Reader", "Admin"):
            client = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
            owner = "login"
            api("login", dict(name=name, password=password, register=name == "Reader"), 204)
            owner = api("profile")["id"]
            if name == "Reader":
                api("library", code=403)
                api("library", dict(path=str(second), login="", secret="", password=password, revision=""), 403)
        helpers.wait_for(lambda: api("profile")["index"]["ready"])
        uid = api("search?order=title")["books"][0]["uid"]
        mark = dict(uid=uid, status="read", favorite=True, stars=5, shelves=["Original"])
        api("mark", mark, 204)
        # Remember a mark even if its archive is offline when the library is changed.
        helpers.write_inpx(first / "Original.inpx", ["Original", "Withdrawn"])
        missing = first / "2.zip"
        with ZipFile(missing, "w") as archive:
            archive.writestr("2.fb2", "Withdrawn")
        helpers.wait_for(lambda: api("search?order=title")["total"] == 2, attempts=180)
        offline = api("search?order=title")["books"][1]["uid"]
        api("mark", dict(mark, uid=offline, stars=3), 204)
        missing.rename(root / "absent.zip")
        helpers.wait_for(lambda: api("search?order=title")["total"] == 1, attempts=180)
        original = api("library")
        assert original["path"] == str(first)
        change = dict(path=str(second), login="", secret="", password=password, revision=original["revision"])
        api("library", dict(change, password="wrong-password"), 401)
        assert api("library", dict(change, path=str(root / "missing")))["busy"]
        helpers.wait_for(lambda: not api("library")["busy"])
        assert api("library")["error"] and title() == "Original" and project == manage.load(config)
        api("preset", dict(name="Test", query="lang=ru", remove=False), 204)
        assert api("library", change)["busy"] and title() == "Original"
        assert api("library", dict(change, path=str(first)))["error"] == "busy"
        helpers.wait_for(lambda: not api("library")["busy"], attempts=300)
        state = api("library")
        assert not state["error"] and state["path"] == str(second), state
        assert api("library", change)["error"] == "stale"
        assert api("profile")["presets"][0]["name"] == "Test"
        assert title() == "Replaced"
        helpers.wait_for(lambda: api("profile")["index"]["ready"])
        book = api("search?order=title")["books"][0]
        assert book["title"] == "Replaced" and book["uid"] == uid
        assert api("profile")["marks"] == []
        for path, data in [("/download/" + uid, None), ("/api/shelf/bundle", json.dumps({"uids": [uid]}).encode())]:
            stale = urllib.request.Request(url + path, data, {
                "X-Shelf": owner, "X-Catalog": "books", "Content-Type": "application/json"})
            try:
                with client.open(stale, timeout=5):
                    raise AssertionError("Downloaded a different book from a stale tab")
            except urllib.error.HTTPError as error:
                assert error.code == 409
        assert api("profile")["marks"] == []
        api("mark", dict(mark, catalog="books"), 409)
        api("mark", mark, 409)
        api("mark", dict(mark, catalog=api("profile")["index"]["catalog"], status="want", stars=2, shelves=["Other"]), 204)
        with client.open(url + "/download/" + book["uid"]) as response:
            assert b"<annotation>Replaced</annotation>" in response.read()
        assert api("info/" + uid)["annotation"] == "Replaced"
        (root / "absent.zip").rename(missing)
        with sqlite3.connect(shelf / "shelf.db") as db:
            db.execute("CREATE TRIGGER pause BEFORE DELETE ON books BEGIN SELECT RAISE(ABORT,'pause'); END")
        for i, (folder, stars, collection) in enumerate([(first, 5, "Original"), (first, 5, "Original"), (second, 2, "Other")]):
            request = dict(change, path=str(folder), revision=api("library")["revision"])
            assert api("library", request)["busy"]
            helpers.wait_for(lambda: not api("library")["busy"], attempts=300)
            assert not api("library")["error"]
            if i == 0:
                index = api("profile")["index"]
                assert index["switching"] and api("info/" + uid)["annotation"] == "Original"
                api("mark", dict(mark, catalog=index["catalog"]), 503)
                headers = {"X-Shelf": owner, "X-Catalog": index["catalog"]}
                with client.open(urllib.request.Request(url + "/download/" + uid, headers=headers)) as response:
                    assert b"<annotation>Original</annotation>" in response.read()
                assert api("profile")["marks"] == []
                # Reconnect again before the old books table has been replaced.
                continue
            if i == 1:
                with db:
                    db.execute("DROP TRIGGER pause")
                db.close()
            helpers.wait_for(lambda: api("profile")["index"]["ready"])
            marks = {m["uid"]: m for m in api("profile")["marks"]}
            if folder == first:
                assert marks[offline]["stars"] == 3
            saved = marks[uid]
            if folder == first:
                assert saved["downloaded"] > 0 and saved["favorite"]
            assert saved["stars"] == stars and saved["shelves"] == [collection]
        print("PASS independent marks for reused archive entries and same-source reconnect")
        print("PASS admin access, failed probe, source switch, stale form, profile, search and download")
    finally:
        ids = install.compose(config, "ps", "-q", capture_output=True, text=True).stdout.split()
        fmt = "{{.Id}} {{.State.Pid}} {{.Name}} {{.Path}} {{json .Args}}"
        for cid in ids:
            info = helpers.docker("inspect", "-f", fmt, cid)
            assert project["name"] in info and helpers.docker("inspect", "-f", fmt, cid) == info
        install.compose(config, "down", "--volumes")
