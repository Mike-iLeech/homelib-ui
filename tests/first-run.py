"""Run python3 tests/first-run.py IMAGE on a Linux Docker host."""
import http.cookiejar
import importlib
import json
import subprocess
import sys
import tempfile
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


def profile(name, register):
    client = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
    data = json.dumps(dict(name=name, password=password, register=register, admin=True)).encode()
    request = urllib.request.Request(url + "/api/shelf/login", data,
                                     {"Content-Type": "application/json", "X-Shelf": "login"})
    with client.open(request, timeout=5) as response:
        assert response.status == 204
    with client.open(url + "/api/shelf/profile", timeout=5) as response:
        return json.load(response)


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
        url = "http://" + install.compose(config, "port", "app", "8080", capture_output=True, text=True).stdout.strip()

        def ready():
            with urllib.request.urlopen(url + "/api/status", timeout=4) as response:
                return json.load(response)["ready"]

        helpers.wait_for(ready, attempts=480)
        assert profile("владелец", False)["registeredUsers"] == 1
        assert profile("Reader", True).get("registeredUsers") is None
        assert profile("Владелец", False)["registeredUsers"] == 2
        print("PASS library, owner login, ordinary registration, private user count, repeated setup")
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
