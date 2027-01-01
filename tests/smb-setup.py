"""Run python3 tests/smb-setup.py. No Docker or network access required."""
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import install

SHARE = r"\\127.0.0.1\Books\fb2"
USER = r"WORKGROUP\reader"
PASSWORD = "test$Pass =#!"


class SmbSetup(unittest.TestCase):
    def test_guest_and_validation(self):
        volumes = {}
        install.library_mount(SHARE, volumes)
        self.assertIn("username=guest", volumes["books"]["driver_opts"]["o"])
        for user, secret in [(USER, ""), ("", PASSWORD), ("name,rw", PASSWORD),
                             (USER, "x,rw"), (USER, "x\n"), ("domain\\", "x")]:
            with self.assertRaises(ValueError):
                install.library_mount(SHARE, {}, user, secret)
        with self.assertRaises(ValueError):
            install.library_mount("/srv/books", {}, USER, PASSWORD)

    def test_config_and_rollback(self):
        for failure in ("mount", "setup", None):
            with self.subTest(failure=failure), tempfile.TemporaryDirectory() as folder:
                root = Path(folder)
                config = root / ".homelib" / "compose.json"
                calls = []

                def docker(args, **kw):
                    self.assertNotIn(PASSWORD, str(args))
                    self.assertEqual(kw["stderr"], subprocess.DEVNULL)
                    if "down" in args:
                        stage = "cleanup"
                        self.assertIn("--volumes", args)
                        self.assertNotIn(b"password=", kw["input"])
                    elif "setup" in args:
                        stage = "setup"
                        self.assertNotIn(PASSWORD, kw["input"])
                        self.assertNotIn("password=", Path(args[args.index("-f") + 1]).read_text())
                    elif "run" in args:
                        stage = "mount"
                        self.assertEqual(args[args.index("-f") + 1], "-")
                        options = json.loads(kw["input"])["volumes"]["books"]["driver_opts"]["o"]
                        self.assertTrue(options.startswith("ro,"))
                        self.assertIn("domain=WORKGROUP,username=reader,password=test$$Pass =#!", options)
                    else:
                        stage = "validate"
                    calls.append(stage)
                    if stage == failure:
                        raise subprocess.CalledProcessError(1, args, stderr=PASSWORD)
                    return subprocess.CompletedProcess(args, 0, stdout="/library/books.inpx")

                with patch.object(install, "ROOT", root), patch.object(install, "CONFIG", config), \
                        patch.object(subprocess, "run", docker):
                    try:
                        install.configure(SHARE, "Admin", "admin-only", "admin-only",
                                          smb_user=USER, smb_password=PASSWORD)
                    except ValueError as ex:
                        self.assertNotIn(PASSWORD, str(ex))
                        self.assertEqual(calls[-2:], [failure, "cleanup"])
                        self.assertFalse(config.exists())
                    else:
                        self.assertIsNone(failure)
                        self.assertEqual(calls, ["mount", "setup", "validate"])
                        self.assertNotIn(PASSWORD, config.read_text())
                        project = json.loads(config.read_text())
                        self.assertEqual(project["volumes"]["books"],
                                         dict(external=True, name=project["name"] + "_books"))

    def test_failed_rollback_keeps_both_catalogs(self):
        import manage
        with tempfile.TemporaryDirectory() as folder:
            config = Path(folder) / "compose.json"
            app = dict(image="test", environment={}, volumes=[dict(type="bind", target="/library", source=folder)])
            manage.save(config, dict(name="test", services=dict(app=app), volumes={}))
            def fail_rollback(path, project):
                if "x-library" not in project:
                    raise OSError("Disk full")
                path.write_text(install.compose_json(project))

            with patch("manage.save", fail_rollback), patch("manage.start", side_effect=RuntimeError), \
                    patch("manage.compose") as compose, patch("manage.discard_index") as discard:
                compose.return_value.stdout = b"/library/test.inpx"
                with self.assertRaises(OSError):
                    manage.switch(config, SHARE, USER, PASSWORD)
                self.assertEqual(compose.call_count, 1)
                discard.assert_not_called()
                self.assertTrue(manage.load(config)["volumes"]["books"]["external"])

    def test_startup_error_hides_driver_details(self):
        with tempfile.TemporaryDirectory() as folder:
            config = Path(folder) / "compose.json"
            config.write_text(json.dumps(dict(name="test", volumes=dict(books=dict(external=True)))))
            failure = subprocess.CalledProcessError(1, ["docker"], stderr=PASSWORD)
            with patch("subprocess.run", side_effect=failure), self.assertRaisesRegex(ValueError, "5080") as error:
                install.compose(config, "up", "-d")
            self.assertNotIn(PASSWORD, str(error.exception))

    @patch("install.getpass.getpass", side_effect=[PASSWORD, "admin-only", "admin-only"])
    @patch("builtins.input", side_effect=[USER, "Admin"])
    def test_terminal_preset(self, prompt, hidden):
        with patch.object(sys, "argv", ["install.py", "--terminal", "--library", SHARE]), \
                patch.object(sys.stdin, "isatty", return_value=True), patch("os.umask"), \
                patch("install.CONFIG") as config, patch("subprocess.run"), patch("install.compose"), \
                patch("install.configure") as setup, patch("manage.enable"), patch("manage.project_lock"), patch("builtins.print"):
            config.exists.return_value = config.parent.exists.return_value = False
            install.main()
            setup.assert_called_once_with(SHARE, "Admin", "admin-only", "admin-only",
                                          smb_user=USER, smb_password=PASSWORD)


if __name__ == "__main__":
    unittest.main()
