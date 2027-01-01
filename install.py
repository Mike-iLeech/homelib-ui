"""Install the local-library edition on a Linux Docker host."""
import argparse
import getpass
import json
import os
import re
import secrets
import socket
import subprocess
import sys
import tempfile
import time
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parent
CONFIG = ROOT / ".homelib" / "compose.json"
IMAGE = "myhomelib-local:fork"


def library_mount(path, volumes):
    path = path.strip()
    if not path or any(ord(c) < 32 for c in path):
        raise ValueError("Укажите папку с библиотекой.")
    mount = dict(target="/library", read_only=True)
    if path.startswith(("//", "\\\\")):
        parts = path.replace("\\", "/").rstrip("/")[2:].split("/")
        host = parts[0]
        if (len(parts) < 2 or not re.fullmatch(r"[a-zA-Z0-9._-]+", host)
                or any(p in ("", ".", "..") or "," in p for p in parts)):
            raise ValueError(r"Укажите сетевой путь вида \\сервер\ресурс\папка без логина и пароля.")
        try:
            ip = socket.gethostbyname(host)
        except OSError:
            raise ValueError("Сервер SMB не найден. Проверьте имя или укажите IPv4.") from None
        volumes["books"] = dict(driver="local", driver_opts=dict(
            type="cifs", device="//" + "/".join(parts),
            o=f"ro,nosuid,nodev,noexec,ip={ip},vers=3.1.1,username=guest"))
        return dict(mount, type="volume", source="books", volume=dict(nocopy=True))
    folder = Path(path)
    if not folder.is_absolute() or not folder.is_dir() or folder.resolve() == Path("/"):
        raise ValueError("Укажите полный путь к существующей папке на сервере.")
    return dict(mount, type="bind", source=str(folder.resolve()), bind=dict(create_host_path=False))


def compose(config, *args, **kwargs):
    return subprocess.run(["docker", "compose", "--env-file", "/dev/null", "-p",
                           json.loads(config.read_text())["name"], "-f", str(config), *args],
                          check=True, **kwargs)


def configure(path, name, password, repeat, port="5080"):
    if CONFIG.parent.exists():
        raise ValueError("Настройки уже существуют. Повторите запуск без параметров.")
    if not all(isinstance(s, str) for s in (path, name, password, repeat)):
        raise ValueError("Проверьте поля формы.")
    name = name.strip()
    # Match the login validator's UTF-16 letter and decimal-digit classes.
    if not 3 <= len(name) <= 32 or any(ord(c) > 0xffff or not (
            c.isalpha() or c.isdecimal() or c in "_.-") for c in name):
        raise ValueError("Имя должно содержать от 3 до 32 букв, цифр или знаков _ . -")
    if password != repeat or not 10 <= len(password.encode("utf-16-le")) // 2 <= 128:
        raise ValueError("Пароли должны совпадать и содержать от 10 до 128 символов.")

    key = secrets.token_hex(32)
    volumes = {"shelf": {}, "search": {}}
    mount = library_mount(path, volumes)
    env = dict(Library__ArchiveDirectory="/library", Library__ShelfPath="/data",
               Library__LocalScanSeconds="60", Library__RemoveMissingArchives="true",
               Meili__Url="http://meilisearch:7700", Meili__ApiKey=key)
    services = dict(
        app=dict(image=IMAGE, restart="unless-stopped", ports=[port + ":8080"],
                 depends_on=["meilisearch"], environment=env, volumes=[mount, "shelf:/data"]),
        meilisearch=dict(image="getmeili/meilisearch:v1.24", restart="unless-stopped",
                         volumes=["search:/meili_data"], environment=dict(
                             MEILI_ENV="production", MEILI_MASTER_KEY=key, MEILI_NO_ANALYTICS="true",
                             MEILI_MAX_INDEXING_MEMORY="384Mb", MEILI_MAX_INDEXING_THREADS="1")))
    project = dict(name="homelib-" + secrets.token_hex(8), services=services, volumes=volumes)

    # Publish the configuration only after the actual image can read the mount and create the owner.
    with tempfile.TemporaryDirectory(prefix=".homelib-", dir=ROOT) as folder:
        config = Path(folder) / CONFIG.name

        def save():
            config.write_text(json.dumps(project, indent=2).replace("$", "$$"), encoding="utf-8")

        save()
        try:
            result = compose(config, "run", "--rm", "--no-deps", "-T", "app", "setup",
                             input=json.dumps([name, password]), text=True, stdout=subprocess.PIPE)
            index = result.stdout.strip()
            if not index.startswith("/library/") or not index.lower().endswith(".inpx"):
                raise ValueError("Не удалось определить путь к INPX.")
            env["Library__InpxPath"] = index
            save()
            compose(config, "config", "-q")
            Path(folder).rename(CONFIG.parent)
        except BaseException:
            # Only this attempt owns this randomly named project. Never remove an installed volume.
            if config.exists():
                compose(config, "down", "--volumes")
            raise


def wizard(path):
    token = secrets.token_urlsafe(32)
    address = "127.0.0.1:5081"
    page = (ROOT / "setup.html").read_text(encoding="utf-8")
    page = page.replace("<!--library-->", "hidden disabled" if path else "")
    done = False

    class Setup(BaseHTTPRequestHandler):
        timeout = 5

        def reply(self, status, message):
            self.send_response(status)
            self.send_header("Content-Type", "text/html; charset=utf-8" if status == 200 else "text/plain; charset=utf-8")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Security-Policy", "default-src 'none'; script-src 'unsafe-inline'; "
                             "style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; form-action 'none'")
            self.end_headers()
            self.wfile.write(message.encode())

        def do_GET(self):
            if self.path != "/" or self.headers.get("Host") != address:
                return self.reply(404, "")
            self.reply(200, page)

        def do_POST(self):
            nonlocal done
            if (self.path != "/" or self.headers.get("Host") != address
                    or self.headers.get("Origin") != "http://" + address
                    or self.headers.get("X-Setup") != token):
                return self.reply(403, "Откройте одноразовую ссылку из терминала.")
            try:
                size = int(self.headers.get("Content-Length", "0"))
                if not 0 < size <= 16384:
                    return self.reply(400, "Проверьте длину полей.")
                data = json.loads(self.rfile.read(size))
                configure(path or data["path"], data["name"], data["password"], data["repeat"])
            except (KeyError, TypeError, json.JSONDecodeError, UnicodeError):
                return self.reply(400, "Проверьте поля формы.")
            except ValueError as ex:
                return self.reply(400, str(ex))
            except (OSError, subprocess.CalledProcessError):
                return self.reply(400, "Проверьте доступ к папке, один INPX и ZIP с FB2. Подробности в терминале.")
            done = True
            self.reply(201, "Администратор создан. Дождитесь запуска в терминале и откройте MyHomeLib на порту 5080.")

    with HTTPServer(("127.0.0.1", 5081), Setup) as server:
        server.timeout = 1
        print("Для удалённого сервера используйте SSH с -L 5081:127.0.0.1:5081")
        print(f"Мастер первого запуска (15 минут) http://{address}/#{token}", flush=True)
        deadline = time.monotonic() + 900
        while not done:
            if time.monotonic() >= deadline:
                sys.exit("Время настройки истекло. Запустите установщик снова.")
            server.handle_request()


def check_shelf(config):
    # Compose would silently recreate a missing accounts volume when restoring just the configuration.
    volume = json.loads(config.read_text())["name"] + "_shelf"
    if subprocess.run(["docker", "volume", "inspect", volume], stdout=subprocess.DEVNULL).returncode:
        raise ValueError(f"Проверьте подключение к Docker и восстановите том учётных записей {volume}.")


def main():
    parser = argparse.ArgumentParser(description="Установка MyHomeLib")
    parser.add_argument("--library", help=r"/srv/books или \\NAS\Books")
    parser.add_argument("--terminal", action="store_true", help="запросить настройки в терминале")
    args = parser.parse_args()
    if args.terminal and not CONFIG.exists() and not sys.stdin.isatty():
        sys.exit("Для скрытого ввода пароля нужен интерактивный терминал.")
    if CONFIG.exists() and args.library:
        sys.exit("Библиотека уже настроена. Для обновления запустите без параметров.")
    os.umask(0o077)
    if CONFIG.parent.exists() and not CONFIG.is_file():
        sys.exit("В .homelib нет compose.json. Восстановите файл конфигурации.")
    subprocess.run(["docker", "compose", "version"], check=True)
    if CONFIG.exists():
        check_shelf(CONFIG)
    subprocess.run(["docker", "build", "-t", IMAGE, str(ROOT)], check=True)
    if not CONFIG.exists():
        if args.terminal:
            configure(args.library or input("Папка библиотеки: "), input("Имя администратора: "),
                      getpass.getpass("Пароль (10–128 символов): "), getpass.getpass("Повторите пароль: "))
        else:
            wizard(args.library)
    compose(CONFIG, "up", "-d")
    print("MyHomeLib запущен на порту 5080. Первая индексация может занять несколько минут.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
