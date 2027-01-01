"""Host-side library switcher for installations created by install.py."""
from contextlib import contextmanager
import hashlib
import json
import os
import re
import secrets
import shutil
import socketserver
import subprocess
import sys
import tempfile
import threading
import time
import urllib.request
from pathlib import Path

from install import CONFIG, compose, compose_json, is_share, library_mount


@contextmanager
def project_lock(config):
    import fcntl
    with (config.parent / "switch.lock").open("a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise ValueError("Уже выполняется переключение или обновление.") from None
        yield


def load(config):
    return json.loads(config.read_text(encoding="utf-8").replace("$$", "$"))


def save(config, project):
    with tempfile.NamedTemporaryFile(dir=config.parent, mode="w", delete=False) as out:
        out.write(compose_json(project))
    os.replace(out.name, config)


def app_name(project):
    return "app" if "app" in project["services"] else "myhomelib"


def current(project):
    if "x-library" in project:
        return project["x-library"]
    # Installations predating the settings page have no display metadata.
    mount = next(v for v in project["services"][app_name(project)]["volumes"]
                 if isinstance(v, dict) and v.get("target") == "/library")
    path, login = mount["source"], ""
    if mount["type"] == "volume":
        volume = project["volumes"][path]
        options = volume.get("driver_opts")
        if not options:
            data = subprocess.check_output(["docker", "volume", "inspect", volume["name"]])
            options = json.loads(data)[0]["Options"]
        path = options["device"]
        fields = dict(p.split("=", 1) for p in options["o"].split(",") if "=" in p)
        if "password" in fields:
            login = (fields["domain"] + "\\" if "domain" in fields else "") + fields["username"]
    return dict(path=path, login=login, revision="initial")


def scope(path):
    normalized = path.replace("\\", "/").rstrip("/") if is_share(path) else str(Path(path).resolve())
    return hashlib.sha256(normalized.encode()).hexdigest()


def attach(config):
    project = load(config)
    control = config.parent / "control"
    control.mkdir(mode=0o700, exist_ok=True)
    mounts = project["services"][app_name(project)]["volumes"]
    if not any(isinstance(v, dict) and v.get("target") == "/control" for v in mounts):
        mounts.append(dict(type="bind", source=str(control), target="/control", read_only=True))
        project["x-library"] = current(project)
        project["services"][app_name(project)]["environment"]["Library__MarkScope"] = scope(project["x-library"]["path"])
        save(config, project)
    return project


def enable(config):
    project = attach(config)
    if not Path("/run/systemd/system").is_dir():
        print("Для смены библиотеки из профиля запустите python3 manage.py на сервере.")
        return
    system = os.geteuid() == 0
    units = Path("/etc/systemd/system") if system else Path.home() / ".config/systemd/user"
    units.mkdir(parents=True, exist_ok=True)
    name = "myhomelib-" + project["name"] + ".service"
    if not re.fullmatch(r"myhomelib-[a-z0-9_-]+\.service", name):
        raise ValueError("Недопустимое имя проекта.")
    for script in ("manage.py", "install.py"):
        shutil.copyfile(Path(__file__).with_name(script), config.parent / script)
    script = str(config.parent / "manage.py")
    if any(c in script for c in '\r\n"\\%$'):
        raise ValueError("Недопустимый путь к установщику.")
    unit = units / name
    unit.write_text(f"""[Unit]
Description=MyHomeLib library manager
[Service]
ExecStart=/usr/bin/python3 -EsB "{script}"
Restart=on-failure
UMask=0077
NoNewPrivileges=yes
[Install]
WantedBy={'multi-user.target' if system else 'default.target'}
""")
    ctl = ["systemctl"] if system else ["systemctl", "--user"]
    if not system and not os.getenv("XDG_RUNTIME_DIR"):
        print("Запустите python3 manage.py в сеансе с доступом к Docker или настройте systemd --user.")
        return
    subprocess.run([*ctl, "daemon-reload"], check=True)
    subprocess.run([*ctl, "enable", name], check=True)
    subprocess.run([*ctl, "restart", name], check=True)


def discard_index(config, uid):
    if not re.fullmatch(r"books(_switch_[0-9a-f]{16})?", uid):
        return
    project = load(config)
    key = project["services"][app_name(project)]["environment"]["Meili__ApiKey"]
    for index in (uid, uid + "_meta"):
        compose(config, "exec", "-T", "meilisearch", "curl", "-sS", "-X", "DELETE", "-H", "@-",
                "http://localhost:7700/indexes/" + index, input=("Authorization: Bearer " + key + "\n").encode(),
                stdout=subprocess.DEVNULL, timeout=30)


def start(config, service):
    compose(config, "up", "-d", "--no-deps", "--force-recreate", service, timeout=180)
    address = compose(config, "port", service, "8080", capture_output=True, text=True).stdout.strip()
    if address.startswith("0.0.0.0:"):
        address = address.replace("0.0.0.0:", "127.0.0.1:")
    client = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    for _ in range(60):
        try:
            with client.open("http://" + address + "/api/status", timeout=3) as response:
                if json.load(response)["ready"]:
                    return
        except (OSError, ValueError):
            pass
        time.sleep(1)
    raise RuntimeError("Application did not become ready")


def switch(config, path, login, secret):
    old = load(config)
    service = app_name(old)
    app = old["services"][service]
    volumes = {}
    if not is_share(path):
        # Never pass an arbitrary host directory to a container before checking its contents.
        folder = Path(path)
        if not folder.is_absolute() or not any(p.suffix.lower() == ".inpx" and not p.is_symlink()
                                               and p.is_file() for p in folder.iterdir()):
            raise ValueError("library")
    mount = library_mount(path, volumes, login, secret)
    if volumes:
        # Validate new credentials independently of a live CIFS session to the same server.
        volumes["books"]["driver_opts"]["o"] += ",nosharesock"
    revision = secrets.token_hex(8)
    uid = "books_switch_" + revision
    setup = "homelib-change-" + revision
    network = old.get("networks", {}).get("default", {}).get("name") or old["name"] + "_default"
    env = dict(app["environment"], Meili__IndexUid=uid, Library__LocalScanSeconds="3",
               Logging__LogLevel__Default="None")
    probe = dict(name=setup, volumes=volumes, networks={"default": dict(external=True, name=network)},
                 services={"check": dict(image=app["image"], environment=env, volumes=[mount],
                                         mem_limit=app.get("mem_limit", "768m"))})
    published = committed = False
    try:
        # Neither the user database nor the control socket is mounted during indexing.
        result = compose(probe, "run", "--rm", "--no-deps", "-T", "check", "prepare",
                         stdout=subprocess.PIPE, timeout=14400)
        index = result.stdout.decode().strip()
        if not re.fullmatch(r"/library/[^/\r\n]+\.inpx", index, re.I):
            raise ValueError("library")
        new = load(config)
        if new != old:
            raise ValueError("changed")
        target = new["services"][service]
        previous = next(v for v in target["volumes"] if isinstance(v, dict) and v.get("target") == "/library")
        target["volumes"][target["volumes"].index(previous)] = mount
        if previous["type"] == "volume":
            new["volumes"].pop(previous["source"])
        if mount["type"] == "volume":
            new["volumes"]["books"] = dict(external=True, name=setup + "_books")
        target["environment"].update(Library__InpxPath=index, Meili__IndexUid=uid, Library__MarkScope=scope(path))
        new["x-library"] = dict(path=path, login=login, revision=revision)
        save(config, new)
        published = True
        try:
            start(config, service)
        except Exception:
            save(config, old)
            start(config, service)
            published = False
            raise
        committed = True
    finally:
        try:
            # Keep both versions if writing or starting the rollback failed.
            if not published:
                if volumes:
                    volumes["books"] = {}
                compose(probe, "down", "--volumes", "--remove-orphans", timeout=60)
                discard_index(config, uid)
            elif committed:
                discard_index(config, app["environment"].get("Meili__IndexUid", "books"))
                if previous["type"] == "volume" and previous["source"] == "books":
                    volume = old["volumes"]["books"].get("name", old["name"] + "_books")
                    if volume == old["name"] + "_books" or re.fullmatch(r"homelib-change-[0-9a-f]{16}_books", volume):
                        subprocess.run(["docker", "volume", "rm", volume], check=True, timeout=30)
        except Exception:
            print("Check unused search indexes and library mounts.", file=sys.stderr)


def serve(config):
    # One writer per project. Status remains available while the new catalog is built.
    state = dict(busy=False, error="")
    lock = threading.Lock()

    def apply(path, login, secret):
        error = ""
        try:
            with project_lock(config):
                switch(config, path, login, secret)
        except Exception:
            error = "failed"
        finally:
            with lock:
                state.update(busy=False, error=error)

    class Request(socketserver.StreamRequestHandler):
        timeout = 5

        def handle(self):
            try:
                request = json.loads(self.rfile.readline(65536))
                with lock:
                    info = current(load(config))
                    if request and state["busy"]:
                        self.wfile.write(b'{"error":"busy"}\n')
                        return
                    if request:
                        if request["revision"] != info["revision"]:
                            self.wfile.write(b'{"error":"stale"}\n')
                            return
                        args = (request["path"].strip(), request["login"].strip(), request["secret"])
                        if not all(isinstance(v, str) for v in args):
                            return
                        state.update(busy=True, error="")
                        threading.Thread(target=apply, args=args).start()
                    response = dict(info, **state)
                self.wfile.write((json.dumps(response) + "\n").encode())
            except (OSError, KeyError, ValueError, TypeError, AttributeError):
                return

    address = config.parent / "control/library.sock"
    address.unlink(missing_ok=True)
    with socketserver.UnixStreamServer(str(address), Request) as server:
        server.serve_forever()


if __name__ == "__main__":
    os.umask(0o077)
    local = Path(__file__).with_name("compose.json")
    serve(local if local.exists() else CONFIG)
