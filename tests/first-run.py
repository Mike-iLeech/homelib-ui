"""Run python3 tests/first-run.py IMAGE on a Linux Docker host."""
import http.cookiejar
import importlib
import json
import subprocess
import sys
import tempfile
import urllib.error
import urllib.request
from pathlib import Path
from zipfile import ZipFile

helpers = importlib.import_module("local-refresh")
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import install

password = "only-for-this-test"
install.IMAGE = sys.argv[1]


def setup(path):
    install.configure(str(path), "Владелец", password, password, "127.0.0.1:")


def session():
    return urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))


def api(client, path, owner="", body=None, code=200):
    request = urllib.request.Request(url + "/api/shelf/" + path,
                                     json.dumps(body).encode() if body is not None else None,
                                     {"Content-Type": "application/json", "X-Shelf": owner})
    try:
        with client.open(request, timeout=5) as response:
            assert response.status == code, (path, response.status, code)
            if code != 204:
                return json.load(response)
    except urllib.error.HTTPError as error:
        assert error.code == code, (path, error.code, code)


def login(client, name, register=False, secret=password, code=204):
    api(client, "login", "login", dict(name=name, password=secret, register=register, admin=True), code)


def app_url():
    return "http://" + install.compose(config, "port", "app", "8080", capture_output=True, text=True).stdout.strip()


def verify_users():
    global url
    admin, reader, guest = session(), session(), session()
    api(guest, "users", code=401)
    login(admin, "владелец")
    profile = api(admin, "profile")
    assert profile["registeredUsers"] == 1
    owner = profile["id"]
    login(reader, "Reader", True)
    personal = api(reader, "profile")
    assert personal.get("registeredUsers") is None
    uid = personal["id"]
    assert api(admin, "profile")["registeredUsers"] == 2
    api(reader, "follow", uid, dict(name="Writer", remove=False), 204)
    api(reader, "users", uid, code=403)
    api(reader, "users", uid, dict(action="close", password=password), 403)
    api(admin, "users", uid, code=409)
    assert api(admin, "users", owner) == [
        dict(id=owner, name="Владелец", blocked=False), dict(id=uid, name="Reader", blocked=False)]

    def change(action, code=204, **fields):
        api(admin, "users", owner, dict(dict(action=action, password=password, id=uid), **fields), code)

    change("block", 401, password="wrong-password")
    change("block", 400, id=owner)
    change("close")
    assert not api(guest, "profile")["registrationOpen"]
    login(guest, "Another", True, code=403)
    change("create", name="Another", newPassword=password)
    change("create", 409, name="READER", newPassword=password)
    change("block")
    api(reader, "follow", uid, dict(name="Writer", remove=True), 401)
    login(guest, "Reader", code=401)
    assert api(admin, "users", owner)[2]["blocked"]

    cid = install.compose(config, "ps", "-q", "app", capture_output=True, text=True).stdout.strip()
    fmt = "{{.Id}} {{.State.Pid}} {{.Name}} {{.Path}} {{json .Args}}"
    info = helpers.docker("inspect", "-f", fmt, cid)
    assert json.loads(original)["name"] in info and helpers.docker("inspect", "-f", fmt, cid) == info
    install.compose(config, "restart", "app")
    url = app_url()
    helpers.wait_for(ready, attempts=480)
    assert not api(guest, "profile")["registrationOpen"]
    assert api(admin, "users", owner)[2]["blocked"]
    login(guest, "Another")
    assert api(guest, "profile").get("registeredUsers") is None
    change("password", 400, newPassword="short")
    change("password", newPassword="still-blocked")
    login(session(), "Reader", secret="still-blocked", code=401)
    change("unblock")
    assert "id" not in api(reader, "profile")
    login(reader, "Reader", secret="still-blocked")
    change("password", newPassword="replacement")
    assert "id" not in api(reader, "profile")
    login(reader, "Reader", secret="still-blocked", code=401)
    login(reader, "Reader", secret="replacement")
    assert api(reader, "profile")["follows"] == ["Writer"]
    change("open")
    login(session(), "NewReader", True)
    api(admin, "password", owner, dict(password=password, newPassword="new-owner-secret"), 204)
    assert api(admin, "users", owner)[0]["id"] == owner
    print("PASS administrator permissions, registration, session revocation, restart and reader data")


with tempfile.TemporaryDirectory() as folder:
    root = install.ROOT = Path(folder)
    config = install.CONFIG = root / ".homelib" / "compose.json"
    books = root / "Мои книги $NAS"
    books.mkdir()
    for name in ["abc²", "а б", "𐐀abc"]:
        try:
            install.configure(str(books), name, password, password)
            raise AssertionError("Invalid administrator login accepted")
        except ValueError as error:
            assert "Имя" in str(error)
    volumes = {}
    share = install.library_mount(r"\\127.0.0.1\share\Книги", volumes)
    assert share["read_only"] and volumes["books"]["driver_opts"]["device"] == "//127.0.0.1/share/Книги"
    for path in ["/", "relative", r"\\nas\..\data", r"\\user@nas\share", root / "missing", books]:
        try:
            setup(path)
            raise AssertionError(path)
        except (ValueError, subprocess.CalledProcessError):
            assert not config.exists()
    helpers.write_inpx(books / "test$index.inpx", ["Original"])
    with ZipFile(books / "1.zip", "w") as archive:
        archive.writestr("1.fb2", "fixture")
    setup(books)
    install.check_shelf(config)
    original = config.read_text()
    assert password not in original and json.loads(original)["services"]["app"]["volumes"][0]["read_only"]
    try:
        try:
            setup(books)
            raise AssertionError("Replaced owner")
        except ValueError:
            assert config.read_text() == original
        try:
            install.compose(config, "run", "--rm", "--no-deps", "-T", "app", "setup",
                            input=json.dumps(["Another", password]), text=True)
            raise AssertionError("Accepted second owner")
        except subprocess.CalledProcessError:
            pass
        install.compose(config, "up", "-d")
        url = app_url()

        def ready():
            with urllib.request.urlopen(url + "/api/status", timeout=4) as response:
                return json.load(response)["ready"]

        helpers.wait_for(ready, attempts=480)
        verify_users()
    finally:
        ids = install.compose(config, "ps", "-q", capture_output=True, text=True).stdout.split()
        identity = "{{.Id}} {{.State.Pid}} {{.Name}} {{.Path}} {{json .Args}}"
        for cid in ids:
            info = helpers.docker("inspect", "-f", identity, cid)
            assert json.loads(original)["name"] in info and helpers.docker("inspect", "-f", identity, cid) == info
        install.compose(config, "down", "--volumes")
    try:
        install.check_shelf(config)
        raise AssertionError("Missing shelf accepted")
    except ValueError as error:
        assert json.loads(original)["name"] + "_shelf" in str(error)
        print("PASS missing account volume blocks update")
