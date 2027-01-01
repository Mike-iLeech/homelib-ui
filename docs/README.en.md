# MyHomeLib

[Русский](../README.md) · [Install](#install) · [Find and download books](#find-and-download-books) · [Manage the library](#manage-the-library) · [Development](#development)

MyHomeLib turns a folder of FB2 archives on your server or NAS into a searchable home library. Browse the catalog on your phone, download a book in its original format or convert it to EPUB on demand. Everyone in the household can keep separate reading lists, ratings and author subscriptions while sharing the same files.

![MyHomeLib catalog with sample data, filters, sortable columns and download buttons](images/catalog.png)

The server indexes book metadata once and keeps track of changes. Your browser requests one page of results at a time. The archive folder is mounted read-only. You supply the books and use your preferred reading app to open them.

## Install

You need a Linux machine with a local Docker Engine, Docker Compose v2 or newer, Git, Python 3.10+ and permission to use Docker. The website uses port 5080. The optional setup wizard uses port 5081 on loopback.

Prepare a directory with **one readable INPX file and ZIP archives containing FB2 books**. The INPX catalog maps books to archives and filenames. Keep the ZIP names consistent with it. The FB2 files must be at the top level inside each ZIP. You do not need to extract the archives.

```bash
git clone --branch main https://github.com/Mike-iLeech/homelib-ui.git
cd homelib-ui
python3 install.py
```

Open the one-time link printed by the installer on the same machine within 15 minutes. Select a directory and create the administrator account. For an SSH session, replace the last command with `python3 install.py --terminal`. To use the browser wizard over SSH, connect with `ssh -L 5081:127.0.0.1:5081 user@server` before starting the installer.

If you know the path, choose one of the following commands for the first installation.

```bash
# Local directory on the Docker host
python3 install.py --library /srv/books

# Remote share, interactive terminal setup
python3 install.py --terminal --library '//NAS/Books/Library'
```

For SMB 3.1.1, enter the share username and password when prompted. A domain login such as `DOMAIN\reader` is supported. Leave the username blank for guest access. Use a separate read-only account. Docker administrators can see SMB credentials in the volume options. Use a stable IPv4 address. For NFS, other SMB versions or credentials containing commas, mount the share on the server first and enter its local path.

The installer builds the fork, generates a search key and starts MyHomeLib and Meilisearch. The first index can take a while. Substitute your server's name or IP for `server` below.

| URL | Use |
| --- | --- |
| `http://server:5080/` | Desktop and mobile web app |
| `http://server:5080/m` | Lightweight HTML for e-ink devices, no JavaScript required |
| `http://server:5080/opds` | Add this URL as an OPDS 1.2 catalog in your reading app |
| `http://server:5080/api/status` | Check indexing progress and book count |

Some e-reader browsers are redirected to `/m` automatically. Use `/?full=1` to open the full site.

> [!IMPORTANT]
> Guests can search and download books even when registration is closed. Keep the service on a trusted network. Protect the entire site if the catalog must be private. Use HTTPS or an SSH tunnel when entering passwords.

## Find and download books

Try `Verne lang:en` or search by title, author or series. **I'm feeling lucky** picks a random match. The server also indexes available annotations, publisher and translator metadata in the background. Check progress under **More filters**. The search does not cover the full text of books.

| Action | Result |
| --- | --- |
| Click an author, series, genre or language | Start a new selection with just that filter |
| Shift + click | Add a filter |
| Alt + click | Exclude a value |
| Ctrl + click or middle click | Open the selection in another tab |
| Click a column heading | Sort the results. Click again to reverse the order. |
| Browser Back | Restore the previous query, page and scroll position |

Use the sidebar to review or reset filters. Multiple authors select books they wrote together. Multiple genres match any selected genre. **Hide duplicates** groups matching titles, authors and languages. Open a book and choose **All editions** to compare versions.

**FB2** downloads the original. **EPUB** converts the book on the server, preserving chapters, internal links and supported embedded images. Conversion accepts FB2 files up to 64 MiB with up to 12 million characters of body text. For complex files that fail conversion, choose FB2.

Select several books or open a book card and choose **Download series** to get a ZIP. Each part is limited to 300 books and 512 MiB. A failed conversion cancels the entire part. Download the affected title separately or choose FB2 for the batch.

## Personal shelves

Sign in to save your reading status, favorites, ratings, collections, download history and searches. Use the home page arrows to browse your shelves. Add favorite authors for quick access or follow them to see future arrivals in **Author updates**. The initial import is excluded from new arrivals.

Manage collections from your profile. Renaming a collection updates searches that use it. Removing one keeps your books, marks and other search conditions.

To change your own password, select **Change password** below your name. Enter the current password and confirm a different one of 10–128 characters. You stay signed in on this browser. Other sessions are revoked.

## Manage the library

The administrator has two tabs. **My profile** contains personal books. **Administration** has two sections.

- **Application settings** controls self-registration and the library connection. To switch folders or update SMB credentials, re-enter credentials if needed, confirm with your administrator password and choose **Check and connect**. The current library stays online while a separate index is built. Allow disk space for both indexes and a short application restart.
- **User management** lets you add readers even if registration is closed, reset their passwords or block and unblock accounts. Blocking or resetting a password revokes previous sessions and preserves the reader's data.

The installer configures a host helper for switching libraries. With systemd, check the service for the installation user. Without systemd, keep `python3 manage.py` running as that user. The helper needs Docker access. The web container communicates with it over a local Unix socket.

### How archive changes are handled

The server checks the folder every minute. It waits for two identical size and modification time checks before reading a new ZIP. Books missing from the INPX can be imported from FB2 headers with the default settings. Keep the same INPX filename when updating metadata.

After three consistent checks on a healthy share, the server removes books from missing archives. It verifies the INPX and another known ZIP. Failed checks, an empty share or a large disappearance reset the counter. The limit is 10% of known archives rounded down, with a minimum allowance of one. The final archive and the entire catalog are protected from automatic removal.

### Backup and upgrade

Back up the source books, `.homelib`, the `shelf` volume with SQLite and session keys, and the `search` volume with the index. Keep the SMB volume configuration when applicable. Use a consistent snapshot. Avoid removing volumes during updates.

From the original installer checkout on `main`, check for local changes before updating.

```bash
git status --short --branch
git pull --ff-only
python3 install.py
docker compose -f .homelib/compose.json ps
docker compose -f .homelib/compose.json logs --tail=80 app meilisearch
```

Do not pass `--library` during updates. A missing account volume blocks the upgrade until restored. The installer does not migrate unrelated manual Compose deployments.

## Development

The application uses .NET 10, Vue, TypeScript, SQLite and Meilisearch. CI uses Node.js 24 and Meilisearch v1.24. Build the local parser package before the UI.

```bash
(cd inpx-parser && npm ci && npm run build)
(cd MyHomeLib.Ui && npm ci && npm run ts && npm test && npm run build)
dotnet build MyHomeLibServer.slnx
```

Run `dotnet run --project MyHomeLib.Web` with a configured Meilisearch and local paths in `Library__InpxPath` and `Library__ArchiveDirectory`. Use a separate writable `Library__ShelfPath` for profiles, `Library__LocalScanSeconds=60` and `Library__RemoveMissingArchives=true`. For development, run `npm run dev` in `MyHomeLib.Ui` and open `http://127.0.0.1:5175/`. Use `dotnet publish MyHomeLib.Web -c Release -o ./publish` to include the web app in a release build.

The root Compose files target the alternative TorrServe setup and reference the upstream image. The separate `npm run build-standalone` client uses a browser index and defaults to an external API. Use the installer for the server-backed features of this fork.

See the [technical reference in Russian](development.md), [CI workflow](../.github/workflows/ci.yml) and [server guide in Russian](server.md). Based on [alfeg/homelib-ui](https://github.com/alfeg/homelib-ui). [MIT license](../LICENSE).
