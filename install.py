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


def is_share(path):
    return bool(path and path.strip().startswith(("//", "\\\\")))


def smb_options(user, password):
    if not user and not password:
        return "username=guest"
    if not user.strip() or not password:
        raise ValueError("Для доступа по SMB заполните логин и пароль.")
    if any(c == "," or ord(c) < 32 for c in user + password):
        raise ValueError("Логин и пароль SMB не должны содержать запятые или управляющие символы.")
    domain, sep, login = user.strip().rpartition("\\")
    if sep and (not domain or not login or "\\" in domain):
        raise ValueError(r"Укажите логин SMB или ДОМЕН\логин.")
    return (f"domain={domain}," if domain else "") + f"username={login},password={password}"


def library_mount(path, volumes, smb_user="", smb_password=""):
    path = path.strip()
    if not path or any(ord(c) < 32 for c in path):
        raise ValueError("Укажите папку с библиотекой.")
    mount = dict(target="/library", read_only=True)
    if is_share(path):
        auth = smb_options(smb_user, smb_password)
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
            o=f"ro,nosuid,nodev,noexec,ip={ip},vers=3.1.1,{auth}"))
        return dict(mount, type="volume", source="books", volume=dict(nocopy=True))
    if smb_user or smb_password:
        raise ValueError("Учётные данные SMB можно указать только для сетевой папки.")
    folder = Path(path)
    if not folder.is_absolute() or not folder.is_dir() or folder.resolve() == Path("/"):
        raise ValueError("Укажите полный путь к существующей папке на сервере.")
    return dict(mount, type="bind", source=str(folder.resolve()), bind=dict(create_host_path=False))


def compose_json(project):
    return json.dumps(project, indent=2).replace("$", "$$")


def compose(config, *args, **kwargs):
    if isinstance(config, dict):
        project = config
        config = "-"
        kwargs["input"] = compose_json(project).encode()
        kwargs.setdefault("stdout", subprocess.DEVNULL)
    else:
        project = json.loads(config.read_text())
    # A failed CIFS mount can include the driver options in Docker's error output.
    private = project["volumes"].get("books", {}).get("external") or config == "-"
    if private:
        if kwargs.pop("capture_output", False):
            kwargs["stdout"] = subprocess.PIPE
        kwargs["stderr"] = subprocess.DEVNULL
    try:
        return subprocess.run(["docker", "compose", "--env-file", "/dev/null", "-p",
                               project["name"], "-f", str(config), *args], check=True, **kwargs)
    except subprocess.CalledProcessError:
        if private:
            if args[0] == "up":
                raise ValueError("Не удалось запустить сервисы. Проверьте Docker, порт 5080 и доступ к тому SMB.") from None
            if "setup" in args:
                raise ValueError("Проверьте доступ к библиотеке, один INPX и ZIP с FB2 в сетевой папке.") from None
            if "down" in args:
                raise ValueError(f"Не удалось убрать временный проект {project['name']}. Проверьте Docker.") from None
            raise ValueError("Не удалось подключить сетевую папку. Проверьте Docker, путь, логин и пароль SMB.") from None
        raise


def configure(path, name, password, repeat, port="5080", *, smb_user="", smb_password=""):
    if CONFIG.parent.exists():
        raise ValueError("Настройки уже существуют. Повторите запуск без параметров.")
    if not all(isinstance(s, str) for s in (path, name, password, repeat, smb_user, smb_password)):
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
    mount = library_mount(path, volumes, smb_user, smb_password)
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
    project["x-library"] = dict(path=path.strip(), login=smb_user.strip(), revision=secrets.token_hex(8))

    # Publish the configuration only after the actual image can read the mount and create the owner.
    with tempfile.TemporaryDirectory(prefix=".homelib-", dir=ROOT) as folder:
        config = Path(folder) / CONFIG.name

        try:
            if smb_user:
                # Send driver options on stdin once. Only the external volume name goes to disk here.
                compose(project, "run", "--rm", "--no-deps", "-T", "--entrypoint", "/bin/true", "app")
                volumes["books"] = dict(external=True, name=project["name"] + "_books")
            config.write_text(compose_json(project), encoding="utf-8")
            result = compose(config, "run", "--rm", "--no-deps", "-T", "app", "setup",
                             input=json.dumps([name, password]), text=True, stdout=subprocess.PIPE)
            index = result.stdout.strip()
            if not index.startswith("/library/") or not index.lower().endswith(".inpx"):
                raise ValueError("Не удалось определить путь к INPX.")
            env["Library__InpxPath"] = index
            config.write_text(compose_json(project), encoding="utf-8")
            compose(config, "config", "-q")
            Path(folder).rename(CONFIG.parent)
        except BaseException:
            # Only this attempt owns this randomly named project. Never remove an installed volume.
            if smb_user:
                volumes["books"] = {}
                compose(project, "down", "--volumes", "--remove-orphans")
            elif config.exists():
                compose(config, "down", "--volumes")
            raise


def wizard(path):
    token = secrets.token_urlsafe(32)
    address = "127.0.0.1:5081"
    page = (ROOT / "setup.html").read_text(encoding="utf-8")
    page = page.replace("<!--library-->", "hidden disabled" if path else "")
    page = page.replace("<!--network-->", "true" if is_share(path) else "false")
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
                configure(path or data["path"], data["name"], data["password"], data["repeat"],
                          smb_user=data.get("smb_user", ""), smb_password=data.get("smb_password", ""))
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
            path = args.library or input("Папка библиотеки: ")
            user = secret = ""
            if is_share(path):
                print("Администраторы Docker могут видеть пароль SMB в параметрах тома.")
                user = input("Логин SMB (Enter для гостевого доступа): ").strip()
                if user:
                    secret = getpass.getpass("Пароль SMB: ")
            configure(path, input("Имя администратора: "), getpass.getpass("Пароль администратора (10–128 символов): "),
                      getpass.getpass("Повторите пароль администратора: "), smb_user=user, smb_password=secret)
        else:
            wizard(args.library)
    from manage import enable, project_lock
    with project_lock(CONFIG):
        enable(CONFIG)
        compose(CONFIG, "up", "-d")
    print("MyHomeLib запущен на порту 5080. Первая индексация может занять несколько минут.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
