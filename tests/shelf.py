"""Isolated API test. Run python3 tests/shelf.py IMAGE on a Docker host."""
import http.cookiejar
import importlib
import io
import json
import sqlite3
import sys
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

helpers = importlib.import_module("local-refresh")
container, wait_for = helpers.container, helpers.wait_for


class Client:
    def __init__(self):
        self.http = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        self.owner = 'guest'

    def api(self, path, body=None, code=200, token=True):
        headers = {"Content-Type": "application/json", "User-Agent": "LibraryTest"}
        if token:
            headers["X-Shelf"] = "login" if path == "login" else self.owner
        request = urllib.request.Request(url + (path if path.startswith('/') else '/api/shelf/' + path),
                                         json.dumps(body).encode() if body is not None else None, headers)
        try:
            with self.http.open(request, timeout=10) as response:
                assert response.status == code, (path, response.status)
                data = response.read()
                return json.loads(data) if 'json' in response.headers['Content-Type'].__str__() else data
        except urllib.error.HTTPError as ex:
            assert ex.code == code, (path, code, ex.code, ex.read()[:300])

    def login(self, name, register=True):
        self.api("login", {"name": name, "password": "test-only-long-password", "register": register}, 204)
        self.owner = self.api("profile")["id"]


def archive(number, titles):
    with ZipFile(root / f"{number}.zip", "w") as z:
        for i, title in enumerate(titles, number * 10):
            genres = "<genre>SF</genre><genre>sf_social</genre>" if i == 21 else "<genre>sf</genre>"
            if i == 30:
                genres = ""
            z.writestr(f"{i}.fb2", f"""<?xml version="1.0" encoding="windows-1251"?><FictionBook xmlns="urn:fb2" xmlns:x="http://www.w3.org/1999/xlink"><description><title-info>
<author><first-name>Test</first-name><last-name>Writer</last-name></author>{genres}
<book-title>{title}</book-title><lang>ru</lang><sequence name="Cycle" number="{i}"/>
<annotation><p>Зелёный космос</p></annotation><translator><last-name>Петров</last-name></translator>
<coverpage><image x:href="#a"/></coverpage></title-info><publish-info><publisher>Мир</publisher>
<year>1969</year><isbn>123</isbn></publish-info></description>
<body><section><title><p>Глава 1</p></title><annotation><p>Краткое содержание</p></annotation><p>Тест <emphasis>текста</emphasis> &amp; <a x:href="#note">1</a></p>
<image x:href="#a"/><p><a x:href="javascript:bad">Безопасная ссылка</a></p></section></body>
<body name="notes"><section id="note"><p>Сноска</p></section></body>
<binary id="a">/9j/AAAA</binary></FictionBook>""".encode("cp1251"))


def check_epub(data):
    with ZipFile(io.BytesIO(data)) as z:
        assert z.testzip() is None
        first = z.infolist()[0]
        assert first.filename == "mimetype" and not first.compress_type and not first.extra
        assert z.read(first) == b"application/epub+zip"
        root = ET.fromstring(z.read("META-INF/container.xml")).find(".//{*}rootfile")
        package = ET.fromstring(z.read(root.attrib["full-path"]))
        manifest = {item.attrib["id"]: item.attrib for item in package.find("{*}manifest")}
        assert package.find(".//{*}creator").text == "Test Writer"
        assert package.find(".//{*}language").text == "ru"
        assert all(item["href"] in z.namelist() for item in manifest.values())
        cover = next(x["href"] for x in manifest.values() if x.get("properties") == "cover-image")
        assert z.read(cover).startswith(b'\xff\xd8')
        nav = ET.fromstring(z.read(next(x["href"] for x in manifest.values() if x.get("properties") == "nav")))
        chapter = nav.find(".//{*}a")
        assert chapter.text == "Глава 1"
        path, target = chapter.attrib["href"].split("#")
        assert path == manifest[package.find(".//{*}itemref").attrib["idref"]]["href"]
        html = ET.fromstring(z.read(path))
        assert html.find(f".//*[@id='{target}']") is not None
        assert html.find(".//{*}em").text == "текста"
        assert html.find(".//{*}span/{*}p") is None
        assert "Краткое содержание" in "".join(html.itertext())
        assert len(html.findall(".//{*}img")) == 2 and b"javascript:" not in z.read(path)
        ref = html.find(".//{*}a").attrib["href"]
        assert ref.startswith("#") and "Сноска" in "".join(html.find(f".//*[@id='{ref[1:]}']").itertext())


def check():
    a, b = Client(), Client()
    wait_for(lambda: a.api("profile")["index"]["checked"] == 4, attempts=140)
    result = a.api("search?order=-title&lang=ru")
    assert result["total"] == 3 and result["books"][0]["title"] == "Zero", result
    grouped = a.api("search?unique=1&lang=ru")
    assert grouped["total"] == 2 and grouped["genreCounts"] == {"sf": 2, "sf_social": 1}
    for genre, count in grouped["genreCounts"].items():
        assert a.api("search?unique=1&lang=ru&genre=" + genre)["total"] == count
    uid = result["books"][-1]["uid"]
    assert a.api("search?work=" + uid)["total"] == 2
    assert a.api("search?notGenre=sf")["total"] == 0
    assert a.api("search?notSeries=Cycle")["total"] == 1
    assert a.api("search?series=Cycle&order=added")["total"] == 3
    assert a.api("search?notLang=RU")["total"] == 1
    assert a.api("search?notAuthor=TEST%20writer")["total"] == 1
    assert a.api("search?lang=RU&genre=sf&genre=SF_SOCIAL&notGenre=sf_social&order=-added")["total"] == 2
    for order in ["title", "-authors", "series", "-series", "-lang", "added", "genres", "-genres"]:
        scope = "search?order=" + order + "&lang=ru"
        all_books = a.api(scope)
        assert all_books["total"] == 3 and sum(all_books["genreCounts"].values()) == 4
        for page, book in enumerate(all_books["books"], 1):
            part = a.api(scope + f"&page={page}&size=1")
            assert part["total"] == 3 and part["books"][0]["uid"] == book["uid"]
    author = "author=test%20writer&lang=RU"
    original = a.api("/api/search?catalog=true&" + author)["books"]
    ordered = a.api("search?order=title&" + author)["books"]
    assert len(original) == 3 and {b["uid"] for b in ordered} == {b["uid"] for b in original}
    assert a.api("search?q=zero&order=added")["total"] == 1
    query = urllib.parse.urlencode(dict(annotation="зеленый", translator="пЕТРов", publisher="мир"))
    assert a.api("search?" + query)["total"] == 3
    assert a.api("search?" + query + "&q=zero&order=genres&genre=sf")["total"] == 1
    assert a.api("search?order=genres&size=1&page=2")["page"] == 2
    assert a.api("info/" + uid)["isbn"] == "123"
    assert a.api("cover/" + uid).startswith(b'\xff\xd8')
    assert a.api("search?days=30")["total"] == 0
    print("PASS sort, editions, exclusions, header fields, covers and initial baseline")
    a.api("login", dict(name="user", password="1234567890", register=True), 400, False)
    a.login("user")
    b.login("other")
    mark = dict(uid=uid, favorite=True, stars=5, status="read", shelves=["Test"])
    a.api("mark", mark, 409, False)
    a.api("mark", mark, 204)
    a.api("follow", dict(name="Test Writer", remove=False), 204)
    a.api("preset", dict(name="Saved", query="lang=ru", remove=False), 204)
    writer = dict(name="Test Writer", remove=False)
    a.api("favorite-author", writer, 409, False)
    a.api("favorite-author", dict(name=" "), 400)
    a.api("favorite-author", writer, 204)
    a.api("favorite-author", writer, 204)
    assert a.api("profile")["favoriteAuthors"] == ["Test Writer"]
    assert b.api("profile")["favoriteAuthors"] == []
    assert a.api("profile")["counts"] == dict(read=1, reading=0, want=0, dropped=0, favorites=1)
    assert not any(b.api("profile")["counts"].values())
    special = "На лето + море & #1"
    a.api("mark", dict(mark, shelves=["Test", special, special]), 204)
    assert a.api("profile")["collectionCounts"] == {"Test": 1, special: 1}
    assert a.api("search?" + urllib.parse.urlencode({"shelf": "list:" + special}))["total"] == 1
    assert b.api("profile")["collectionCounts"] == {}
    def presets(client):
        return {p["name"]: p["query"] for p in client.api("profile")["presets"]}

    prefix = "q=list%3ATest&genre=sf&genre=sf_social&notLang=en&page=2&order=-added&"
    saved = {"Combined": prefix + "shelf=list%3ATest", "Direct": "shelf=list:Test&lang=ru",
             "Similar": "shelf=list%3ATest2", "Text": "q=shelf%3Dlist%3ATest&shelf=read"}
    for name, query in saved.items():
        a.api("preset", dict(name=name, query=query), 204)
    saved["Saved"] = "lang=ru"
    rename = dict(name="Test", newName="  Романы #1 & +  ")
    a.api("collection", rename, 409, False)
    b.api("collection", rename, 404)
    a.api("collection", dict(name="Test"), 400)
    a.api("collection", dict(rename, remove=True), 400)
    for invalid in (" ", "Test", "x" * 201, "a\nb"):
        a.api("collection", dict(rename, newName=invalid), 400)
    a.api("collection", dict(rename, newName=special), 409)
    assert presets(a) == saved
    assert a.api("profile")["collectionCounts"] == {"Test": 1, special: 1}
    for status in ("reading", "want", "dropped", "read"):
        a.api("mark", dict(mark, status=status), 204)
        counts = a.api("profile")["counts"]
        assert counts[status] == counts["favorites"] == 1 and sum(counts.values()) == 2
    a.api("favorite-author", dict(name="Other Author"), 204)
    assert a.api("profile")["favoriteAuthors"] == ["Other Author", "Test Writer"]
    assert a.api("profile")["favoriteAuthor"] == "Other Author"
    b.api("favorite-author", writer, 204)
    a.api("favorite-author", dict(name="Test Writer", remove=True), 204)
    assert a.api("profile")["favoriteAuthors"] == ["Other Author"]
    assert b.api("profile")["favoriteAuthors"] == ["Test Writer"]
    a.api("favorite-author", dict(name="Other Author", remove=True), 204)
    assert a.api("profile")["favoriteAuthors"] == [] and a.api("profile")["follows"] == ["Test Writer"]
    a.api("favorite-author", writer, 204)
    a.api("favorite-author", dict(name="Other Author"), 204)
    print("PASS profile counts, multiple favorite authors, duplicate, removal, account isolation")
    assert a.api("search?shelf=feed")["total"] == 0
    for shelf in ["list:Test", "favorites", "rated", "read"]:
        assert a.api("search?shelf=" + shelf)["total"] == 1
        assert b.api("search?shelf=" + shelf)["total"] == 0
    assert not any(b.api("profile")[k] for k in ["marks", "follows", "presets"])
    a.api("logout", {}, 204)
    a.api("mark", mark, 401)
    a.api("collection", dict(name="Test", remove=True), 401)
    a.api("favorite-author", writer, 401)
    assert "counts" not in a.api("profile")
    assert "collectionCounts" not in a.api("profile")
    a.login("USER", False)
    assert a.api("profile")["marks"][0]["stars"] == 5
    print("PASS login, logout, CSRF header, personal filters and account isolation")
    invalid = a.api("search?order=title&q=Original")["books"][0]["uid"]
    a.api("/download/" + invalid + ".epub", code=422)
    a.api("bundle", dict(uids=[uid, invalid], format="epub"), 422)
    a.api("bundle", dict(uids=[uid], format="other"), 400)
    assert a.api("search?shelf=history")["total"] == 0
    check_epub(a.api("/download/" + uid + ".epub"))
    wait_for(lambda: a.api("search?shelf=history")["total"] == 1)
    assert a.api("/download/" + uid).startswith(b"<?xml")
    with ZipFile(io.BytesIO(a.api("/download/" + uid + ".zip"))) as z:
        assert z.read(z.namelist()[0]) == a.api("/download/" + uid)
    with ZipFile(io.BytesIO(a.api("bundle", dict(uids=[uid], format="epub")))) as z:
        assert z.namelist()[0].endswith(".epub")
        check_epub(z.read(z.namelist()[0]))
    print("PASS EPUB contents, Cyrillic text, cover, references, ZIP and failure without history")
    for payload, n in [(dict(uids=[uid]), 1), (dict(uids=[], series="Cycle"), 3)]:
        with ZipFile(io.BytesIO(a.api("bundle", payload))) as z:
            assert len(z.namelist()) == n and z.namelist()[0].startswith("001 - ") and z.testzip() is None
    wait_for(lambda: a.api("search?shelf=history")["total"] == 3)
    assert a.api("search?q=fresh&order=title")["total"] == 0
    archive(3, ["Fresh"])
    wait_for(lambda: a.api("search?shelf=feed")["total"] == 1)
    assert a.api("search?days=7")["total"] == 1
    assert a.api("search?q=fresh&order=-added")["total"] == 1
    for route in ["search?order=genres&", "/api/search?catalog=true&"]:
        missing = a.api(route + "genre=__NO_GENRE__")
        assert missing["total"] == len(missing["books"]) == 1 and missing["books"][0]["title"] == "Fresh"
    assert a.api("search?author=Test%20Writer&order=title")["total"] == 4
    assert b.api("search?shelf=feed")["total"] == 0
    fresh_uid = a.api("search?shelf=feed")["books"][0]["uid"]
    a.api("mark", dict(mark, uid=fresh_uid, shelves=["Test", "Fresh only"]), 204)
    assert a.api("profile")["collectionCounts"] == {"Test": 2, "Fresh only": 1}
    b.api("mark", mark, 204)
    b.api("preset", dict(name="Combined", query=saved["Combined"]), 204)
    before = a.api("profile")["marks"]
    a.api("collection", rename, 204)
    renamed = rename["newName"].strip()
    encoded = urllib.parse.urlencode({"shelf": "list:" + renamed})
    expected = dict(saved, Combined=prefix + encoded, Direct=encoded + "&lang=ru")
    assert presets(a) == expected
    assert presets(b) == {"Combined": saved["Combined"]}
    assert a.api("search?" + presets(a)["Direct"])["total"] == 2
    assert a.api("profile")["collectionCounts"] == {renamed: 2, "Fresh only": 1}
    assert a.api("search?" + urllib.parse.urlencode({"shelf": "list:" + renamed}))["total"] == 2
    assert a.api("search?shelf=list:Test")["total"] == 0
    stale = dict(mark, previousShelves=["Test"])
    a.api("mark", stale, 204)
    a.api("mark", dict(stale, shelves=["Test", "Another"]), 412)
    assert a.api("profile")["collectionCounts"] == {renamed: 2, "Fresh only": 1}
    a.api("preset", dict(name="Repeated", query=encoded + "&lang=ru&" + encoded), 204)
    other = "shelf=list%3AFresh+only"
    a.api("preset", dict(name="Mixed", query=other + "&" + encoded + "&lang=ru"), 204)
    a.api("collection", dict(name=renamed, newName=special), 204)
    assert presets(a)["Combined"] == prefix + urllib.parse.urlencode({"shelf": "list:" + special})
    only = urllib.parse.urlencode({"shelf": "list:" + special})
    a.api("preset", dict(name="Only", query=only), 204)
    a.api("preset", dict(name="Middle", query="?lang=ru&" + only + "&notGenre=sf&order=added"), 204)
    assert presets(a)["Repeated"] == only + "&lang=ru&" + only
    assert presets(a)["Mixed"] == other + "&" + only + "&lang=ru"
    b.api("preset", dict(name="Only", query=only), 204)
    a.api("collection", dict(name=special, remove=True), 204)
    assert presets(a) == dict(saved, Combined=prefix[:-1], Direct="lang=ru", Only="",
                              Middle="?lang=ru&notGenre=sf&order=added", Repeated="lang=ru", Mixed=other + "&lang=ru")
    assert presets(b) == {"Combined": saved["Combined"], "Only": only}
    assert a.api("search?" + presets(a)["Direct"])["total"] == 4
    assert a.api("search?" + presets(a)["Only"])["total"] == 5
    print("PASS saved search rename and removal, filters, special characters, collision and ownership")
    a.api("mark", stale, 204)
    assert a.api("profile")["collectionCounts"] == {"Fresh only": 1}
    assert b.api("profile")["collectionCounts"] == {"Test": 1}
    for item in before:
        item["shelves"] = [s for s in item["shelves"] if s != "Test"]
    assert a.api("profile")["marks"] == before
    for book in (uid, fresh_uid):
        a.api("mark", dict(mark, uid=book, shelves=["Test"] + (["Fresh only"] if book == fresh_uid else [])), 204)
    assert a.api("profile")["counts"]["read"] == 2
    (root / "3.zip").unlink()
    wait_for(lambda: a.api("search?shelf=feed")["total"] == 0, attempts=165)
    assert a.api("search?q=fresh&order=title")["total"] == 0
    assert a.api("search?author=Test%20Writer&order=title")["total"] == 3
    assert a.api("profile")["counts"]["read"] == a.api("profile")["counts"]["favorites"] == 1
    assert a.api("profile")["collectionCounts"] == {"Test": 1, "Fresh only": 0}
    a.api("collection", dict(name="Fresh only", newName="Offline"), 204)
    assert a.api("profile")["collectionCounts"] == {"Test": 1, "Offline": 0}
    a.api("collection", dict(name="Offline", remove=True), 204)
    assert presets(a)["Mixed"] == "lang=ru"
    assert a.api("profile")["collectionCounts"] == {"Test": 1}
    print("PASS ZIP, history, author feed, collection rename, deletion, isolation and missing archives")
    return a


with TemporaryDirectory() as folder, container("-p", "127.0.0.1::8080", "-e", "MEILI_NO_ANALYTICS=true",
                                               "getmeili/meilisearch:v1.24") as engine:
    root = Path(folder)
    root.chmod(0o755)
    helpers.write_inpx(root / "library.inpx", ["Original"])
    with ZipFile(root / "1.zip", "w") as z:
        z.writestr("1.fb2", "fixture")
    archive(2, ["Book", "Book", "Zero"])
    url = "http://" + helpers.docker("port", engine, "8080/tcp")
    args = ["--network", "container:" + engine, "-v", folder + ":/library",
            "-e", "Library__InpxPath=/library/library.inpx", "-e", "Library__ArchiveDirectory=/library",
            "-e", "Library__ShelfPath=/library/data", "-e", "Library__LocalScanSeconds=5",
            "-e", "Library__RemoveMissingArchives=true", "-e", "Meili__Url=http://127.0.0.1:7700", sys.argv[1]]
    # Exercise an upgrade of a library that already has favorite authors.
    (root / "data").mkdir()
    with sqlite3.connect(root / "data/shelf.db") as db:
        db.execute("CREATE TABLE favorite_authors(owner TEXT PRIMARY KEY, author TEXT NOT NULL)")
        db.executemany("INSERT INTO favorite_authors VALUES(?,?)", [("legacy1", "Writer"), ("legacy2", "Writer")])
    db.close()
    with container(*args) as app:
        try:
            client = check()
        except Exception:
            print(helpers.docker("logs", "--tail", "45", app))
            raise
    with sqlite3.connect(root / "data/shelf.db") as db:
        assert db.execute("SELECT owner,author FROM favorite_authors WHERE owner LIKE 'legacy%' ORDER BY owner").fetchall() == [
            ("legacy1", "Writer"), ("legacy2", "Writer")]
    db.close()
    with container(*args):
        wait_for(lambda: client.api("profile")["index"]["ready"])
        assert client.api("search?shelf=favorites")["total"] == 1
        assert client.api("profile")["favoriteAuthors"] == ["Other Author", "Test Writer"]
        restored = {p["name"]: p["query"] for p in client.api("profile")["presets"]}
        assert restored["Only"] == "" and restored["Direct"] == "lang=ru"
        assert client.api("profile")["index"]["checked"] == 4
        assert client.api("search?q=zero&order=added")["total"] == 1
        assert client.api("search?days=7")["total"] == 0
        second = Client()
        second.login("user", False)
        change = dict(password="test-only-long-password", newPassword="новый-пароль-читателя")
        Client().api("password", change, 401)
        client.api("password", change, 409, False)
        client.api("password", dict(change, password="wrong-password"), 401)
        client.api("password", dict(change, newPassword="short"), 400)
        client.api("password", dict(change, newPassword=change["password"]), 400)
        assert second.api("profile")["id"] == client.owner
        client.api("password", change, 204)
        assert client.api("profile")["id"] == client.owner
        assert client.api("search?shelf=favorites")["total"] == 1
        assert "id" not in second.api("profile")
        second.api("password", change, 401)
        second.api("login", dict(name="user", password=change["password"], register=False), 401)
        second.api("login", dict(name="user", password=change["newPassword"], register=False), 204)
        assert second.api("profile")["id"] == client.owner
        print("PASS password change, current session renewal, other session revocation and new login")
    print("PASS persistence after container replacement")

    filtered = [s.replace("ScanSeconds=5", "ScanSeconds=1") for s in args[:-1]]
    filtered += ["-e", "Library__IncludeDeleted=false", "-e", "Meili__IndexUid=filtered", sys.argv[1]]
    with container(*filtered):
        guest = Client()
        wait_for(lambda: guest.api("profile")["index"]["ready"], attempts=160)
        assert guest.api("search?order=title")["total"] == 1
        helpers.write_inpx(root / "library.inpx", ["Original"], deleted=[1])
        wait_for(lambda: guest.api("search?order=title")["total"] == 0)
        helpers.write_inpx(root / "library.inpx", ["Restored"])
        wait_for(lambda: guest.api("search?order=title")["total"] == 1)
        assert guest.api("search?order=title")["books"][0]["title"] == "Restored"
        def write_pair(second):
            def row(num, deleted):
                return chr(4).join(["Test,Author", "sf", "Title", "", "", str(num),
                                    "100", str(num), deleted, "fb2", "2026-01-01", "en"])
            with ZipFile(root / "library.inpx", "w") as z:
                z.writestr("1.inp", row(1, "0") + (chr(10) + row(2, second) if second else ""))
        with ZipFile(root / "1.zip", "a") as z:
            z.writestr("2.fb2", "fixture")
        write_pair("0")
        wait_for(lambda: guest.api("search?order=title")["total"] == 2)
        before = guest.api("/api/status")["indexedAt"]
        write_pair("")
        wait_for(lambda: guest.api("/api/status")["indexedAt"] != before)
        assert guest.api("search?order=title")["total"] == 2
        write_pair("1")
        wait_for(lambda: guest.api("search?order=title")["total"] == 1)
    with container(*filtered):
        wait_for(lambda: guest.api("profile")["index"]["ready"])
        assert guest.api("search?order=title")["total"] == 1
        # A missing entry leaves the signature pending across both changes.
        for surname in ("First", "Second"):
            def pending_row(number):
                return chr(4).join([surname + ",Author", "sf", "Title", "", "", str(number),
                                    "100", str(number), "0", "fb2", "2026-01-01", "en"])
            with ZipFile(root / "library.inpx", "w") as z:
                z.writestr("1.inp", pending_row(1) + chr(10) + pending_row(99))
            wait_for(lambda: guest.api("search?order=title&author=Author%20" + surname)["total"] == 1)
    print("PASS filtered withdrawal, restoration, partial INPX updates and restart with the same shelf")
