# MyHomeLib UI

![MyHomeLib UI Preview](./docs/preview.png)

Этот форк ищет и скачивает книги прямо из локальной или сетевой библиотеки. Вариант с BitTorrent описан ниже отдельно.

> **English version** — [see below](#myhomelib-ui--english)

---

## Скачивание книг

В таблице и карточке книги нажмите **FB2**, чтобы получить оригинал, или **EPUB**, чтобы сервер преобразовал его при скачивании. Для серии и выделенных книг формат выбирается так же, книги придут в одном ZIP. В облегчённой версии и OPDS доступна ссылка `/download/{uid}.epub`.

Конвертер сохраняет текст, главы, внутренние ссылки и встроенные JPEG, PNG и GIF. Исходные архивы не меняются. Временный файл удаляется после ответа. Для EPUB подходят FB2 до 64 МиБ и до 12 млн знаков основного текста. У очень сложных документов есть дополнительные ограничения. Если одну из книг не удалось преобразовать, ZIP не выдаётся частично. Можно выбрать FB2 или скачать книги по отдельности.

## Установка форка со своей библиотекой

Нужны Linux с локальным Docker Engine, Docker Compose v2 или новее, Git, Python 3.10+ и доступ к Docker. В одной папке должны лежать **один файл INPX и ZIP-архивы с FB2**. Установщик собирает текущую копию форка, создаёт ключ поиска и запускает MyHomeLib и Meilisearch. TorrServe и magnet-ссылка не нужны.

```bash
git clone --branch main https://github.com/Mike-iLeech/homelib-ui.git
cd homelib-ui
python3 install.py
```

Откройте одноразовую ссылку из терминала на этом компьютере в течение 15 минут. Укажите папку и создайте администратора. Если путь уже известен, передайте его в команде установки. Тогда мастер пропустит ввод пути и предложит параметры доступа для сетевой папки.

```bash
# Пример для локальной папки
python3 install.py --library /srv/books

# Пример для сетевой папки и настройки целиком в терминале
python3 install.py --terminal --library '//NAS/Books/Flibusta'
```

- По SSH удобнее запустить `python3 install.py --terminal`. Без параметра `--library` установщик спросит путь. Для браузерного мастера подключитесь командой `ssh -L 5081:127.0.0.1:5081 user@server` и откройте ссылку на своём компьютере. Мастер слушает только адрес 127.0.0.1 и закрывается после настройки.
- Путь относится к серверу Docker. Поддерживаются пути вида `\\NAS\Books` и `//NAS/Books` по SMB 3.1.1. Папка подключается только для чтения. Для гостевого доступа оставьте флажок снятым. Для защищённой папки включите **Использовать логин и пароль SMB** и введите логин (можно `ДОМЕН\логин`) и пароль от шары. В терминале нажмите Enter вместо логина для гостевого доступа. Пароль вводится скрыто.
- Для SMB заведите отдельную учётную запись с правом чтения. Установщик передаёт пароль через стандартный ввод. Docker хранит его в параметрах тома `<проект>_books`, доступных администраторам Docker. В `compose.json` сохраняется только ссылка на этот том. Сохраните том при обновлении. Используйте стабильный IPv4 сервера. Для NFS, других версий SMB и логинов или паролей с запятыми сначала смонтируйте ресурс на сервере и укажите точку монтирования.
- После запуска зайдите на `http://адрес-сервера:5080/`. Первая проверка стабильности архивов занимает минуту, затем начинается индексация. Изменения отслеживаются автоматически. Администратор видит в профиле число учётных записей. По умолчанию регистрация читателей открыта. Каталог и скачивание доступны без входа. Используйте доверенную сеть или настройте защищённый доступ через HTTPS.
- Для обновления этой установки обновите исходники и снова выполните `python3 install.py`. Папка `.homelib` содержит конфигурацию и ключ поиска. Сохраняйте её и тома Docker `shelf` (учётные записи и полки) и `search` (индекс). Если том учётных записей утерян, установщик прервёт обновление до его восстановления. Не публикуйте конфигурацию. Команда `docker compose -f .homelib/compose.json ps` покажет состояние сервисов.
- Это отдельная установка на свободном порту 5080. Она не переносит существующие данные из вручную настроенного Compose и не назначает администратором первого зарегистрировавшегося пользователя.

### Смена библиотеки без переустановки

Войдите администратором и откройте **Профиль → Администрирование → Настройки приложения → Подключение библиотеки**. Укажите новую папку на сервере или сетевой путь. Для защищённой шары введите логин и пароль SMB заново. Для перехода на гостевой доступ снимите флажок. Подтвердите действие паролем администратора MyHomeLib и нажмите **Проверить и подключить**. Для передачи паролей используйте HTTPS или SSH-туннель.

Приложение проверяет папку и строит отдельный индекс. До переключения старая библиотека остаётся доступной. Нужен запас диска под второй индекс. При переключении контейнер приложения ненадолго перезапускается, затем личные полки сверяются с новым каталогом. Учётные записи, отметки и сохранённые поиски остаются в прежней базе. Статус можно посмотреть, снова открыв профиль. Если новая папка не прошла проверку, прежняя конфигурация сохраняется.

При обновлении старой установки, созданной через `install.py`, один раз запустите обновлённый установщик без параметров. Он подключит локальный помощник `manage.py`. На Linux с systemd помощник работает как служба от имени пользователя установки. Для пользовательской службы понадобится действующий сеанс systemd или включённый linger. Без systemd запустите `python3 manage.py` из каталога установки под тем же пользователем и оставьте процесс работающим. Помощник использует доступ к Docker на сервере и локальный Unix-сокет в `.homelib/control`. Веб-контейнер не получает сокет Docker. Защитите каталог установки от записи посторонними пользователями.

## Как работает вариант с BitTorrent

Библиотека Флибусты — один большой торрент (~500 ГБ), содержащий тысячи ZIP-архивов с книгами в формате FB2, а также INPX-файл с метаданными всех книг.

MyHomeLib **не скачивает весь торрент**. Вместо этого:

1. **При старте сервера** — скачивается только INPX-файл (~35 МБ) через [TorrServe](https://github.com/YouROK/TorrServer), парсится на сервере и загружается в [Meilisearch](https://www.meilisearch.com/). Первая индексация ~700 000 книг занимает около 5 минут; при последующих перезапусках индекс переиспользуется, если коллекция не изменилась.
2. **При поиске** — запрос уходит в Meilisearch: полнотекстовый поиск с опечатками, фасеты по жанрам, языкам и сериям. Ответ приходит за единицы миллисекунд.
3. **При скачивании** — сервер через TorrServe HTTP Range запросы читает только нужный диапазон байт из ZIP-архива (~2–2,5 ГБ каждый) и отдаёт одну книгу.

Магнет-ссылка задаётся **только через настройки сервера** (`Library__MagnetUri`). Клиент не может её подменить.

### Интерфейсы

| Адрес | Для кого |
|-------|----------|
| `/` | Vue SPA — обычный браузер на компьютере или телефоне |
| `/m` | Серверный HTML без JavaScript — читалки, e-ink, слабые устройства |
| `/opds` | OPDS 1.2 каталог — приложения-читалки с поддержкой OPDS |
| `/api` | JSON API — `search`, `author`, `series`, `book`, `status`, `genres` |
| `/download/{uid}` | Скачивание одной книги (`/download/{uid}.zip` — в ZIP) |

`/m` и `/opds` умеют: поиск, жанры, языки, авторы, серии, «Новые поступления» (`new`) и «Все книги» (`all`). Поиск в `/m` можно ограничить текущим разделом. Язык интерфейса `/m` — русский или английский, переключается ссылкой внизу страницы (запоминается в cookie).

Браузеры читалок (PocketBook, Kindle, Kobo, Onyx, Boox, reMarkable) с корня автоматически перенаправляются на `/m`. Чтобы этого избежать, откройте `/?full=1`.

---

## Способы запуска

| | Способ | Когда подходит |
|---|--------|----------------|
| 🥇 | [Standalone HTML](#standalone-версия-один-html-файл) | Просто пользоваться — без сервера, без установки |
| 🥈 | [Docker Compose](#быстрый-старт-через-docker-compose) | Самохостинг на своём сервере |

---

## Быстрый старт через Docker Compose

Самый простой способ запустить всё вместе:

```bash
git clone <репозиторий>
cd homelib-ui
cp .env.example .env
```

Отредактируйте `.env` — как минимум укажите магнет-ссылку библиотеки:

```ini
LIBRARY_MAGNET_URI=magnet:?xt=urn:btih:...
LIBRARY_TITLE=Flibusta
MEILI_MASTER_KEY=не-менее-16-байт
```

```bash
docker compose up -d
```

`docker-compose.yml` поднимает три сервиса:
- **torrserve** — TorrServe, вся работа с BitTorrent
- **meilisearch** — поисковый движок, данные в томе `meili_data`
- **myhomelib** — веб-приложение на порту `5080`

Откройте в браузере: [http://localhost:5080](http://localhost:5080)

Пошаговая инструкция: [docs/docker](https://alfeg.github.io/homelib-ui/docker/).

Минимальный вариант — `docker-compose.minimal.yml`: те же три сервиса, готовый образ `ghcr.io/alfeg/homelib-ui` (клонировать репозиторий не нужно), наружу открыт только порт `5080`, Meilisearch без ключа:

```bash
LIBRARY_MAGNET_URI='magnet:?xt=urn:btih:...' docker compose -f docker-compose.minimal.yml up -d
```

Защита от ботов: `/robots.txt` закрывает `/download/` и `/api/`, краулеры на `/download` получают `403`, а с одного IP можно скачать разом до 30 книг (`Torrent:DownloadBurstPerClient`), дальше — 10 в минуту (`Torrent:DownloadsPerMinutePerClient`).

> **Первый запуск занимает около 5 минут** — скачивание INPX и построение индекса. Пока индекс строится, `/m` и `/opds` показывают прогресс и обновляются сами.

### Требования к ресурсам

| | |
|---|---|
| Диск под индекс Meilisearch | ~1,5–2 ГБ на ~700 000 книг |
| RAM при индексации | ограничена `MEILI_MAX_INDEXING_MEMORY` (по умолчанию 512 МБ) |
| RAM в работе | несколько сотен МБ |

### Изменение настроек

Правьте `.env` или переменные окружения в `docker-compose.yml`. Разделитель вложенных ключей — двойное подчёркивание (`__`).

---

## Локальный запуск (без Docker)

### Предварительные требования

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js 20+](https://nodejs.org/) — только для сборки фронтенда
- **TorrServe** — [бинарник со страницы релизов](https://github.com/YouROK/TorrServer/releases), по умолчанию слушает `http://127.0.0.1:8090`
- **Meilisearch** — проще всего поднять из compose:

  ```bash
  docker compose up -d meilisearch
  ```

  Он слушает `http://127.0.0.1:7701`. Ключ должен быть не короче 16 байт, иначе Meilisearch не стартует в режиме production.

### Сборка фронтенда

Сначала пакет-парсер, потом SPA — `MyHomeLib.Ui` подключает `inpx-parser` как локальную зависимость и без собранного `dist` не соберётся:

```bash
cd inpx-parser && npm ci && npm run build
cd ../MyHomeLib.Ui && npm ci && npm run build
```

### Запуск бэкенда

```bash
dotnet run --project MyHomeLib.Web
```

Магнет-ссылка и адреса сервисов задаются переменными окружения:

```bash
Library__MagnetUri="magnet:?xt=urn:btih:..."
Torrent__TorrServeUrl="http://127.0.0.1:8090"
Meili__Url="http://127.0.0.1:7701"
Meili__ApiKey="ваш-ключ"
```

> Используйте `127.0.0.1`, а не `localhost`: при наличии VPN-адаптеров подключение к `localhost` может стоить ~200 мс на каждый запрос из-за неудачной попытки IPv6.

Для разработки удобно указать локальный INPX-файл и не ждать TorrServe:

```bash
Library__InpxPath="D:\books\flibusta_fb2_local.inpx"
```

### Автоматическое пополнение локальной библиотеки

Для сервера с локальным INPX задайте `Library__ArchiveDirectory` и `Library__LocalScanSeconds=60`.
Подключите папку только для чтения. После двух проверок с одинаковыми размером и временем
изменения сервер добавляет книги из новых ZIP. Если их ещё нет в INPX, он читает описание
из FB2 в корне ZIP. Для таких книг дата берётся из записи ZIP. При `IncludeDeleted=false`
сервер ждёт INPX, поскольку только он содержит отметку об удалении.

Обновляйте INPX под прежним именем. Сведения из него имеют приоритет. Поиск остаётся
доступным. Пропущенные строки сохраняются. При `IncludeDeleted=false` явная отметка
об удалении убирает книгу из поиска. Крупные файлы лучше копировать с временным расширением и переименовывать
после завершения. Проверка на тестовых данных требует Docker и локальных образов
приложения и Meilisearch v1.24 — `python3 tests/local-refresh.py IMAGE`.

#### Удаление книг при удалении ZIP

Для локальной папки включите `Library__RemoveMissingArchives=true` вместе с опросом.
После трёх успешных проверок подряд с одним и тем же списком пропавших ZIP сервер удалит
из поиска только книги этих архивов. Папка остаётся доступной только для чтения.
Возврат архива запускает импорт, даже если его имя, размер и дата сохранились.

Сервер проверяет отсутствие файлов по отдельности, открывает INPX и другой известный ZIP.
Ошибка доступа, пустая папка или пропажа более 10% известных архивов сбрасывает отсчёт.
В небольшой коллекции допускается удаление одного ZIP. Последний архив и последние книги
автоматически не удаляются. Массовое удаление требует отдельного обслуживания.
В этом режиме команда `index` заблокирована, поскольку INPX может содержать удалённые ZIP.
Для принудительной пересборки запустите сервер с `Library__ForceReindex=true`.

При пересборке существующей коллекции в режиме опроса сервер сначала строит временный
индекс. Нужен запас дискового пространства под вторую копию. При потере известных ZIP
переключение откладывается. Совместимый старый индекс продолжает обслуживать поиск.

### Личные полки и дополнительные фильтры

Для локальной библиотеки с опросом ZIP и `RemoveMissingArchives=true` подключите отдельную
записываемую папку. Пример настроек сервиса приложения в Docker Compose

```yaml
environment:
  Library__ShelfPath: /data
volumes:
  - ./shelf:/data
```

Сохраните существующие параметры и подключение архивов только для чтения. Ограничьте доступ
к папке `shelf`. В ней находятся SQLite с учётными записями, отметками и дополнительным каталогом,
а также ключи сеансов. Резервируйте их вместе при остановленном приложении либо используйте
согласованную копию SQLite. Обычная переиндексация Meilisearch не удаляет личные данные.

Регистрация открыта посетителям приложения. Гостям доступны поиск и скачивание.
Используйте HTTPS для передачи паролей. Каждая учётная запись имеет собственные оценки,
подборки, статусы, историю скачиваний через основной интерфейс и сохранённые запросы.
В карточке по клику на название можно подписаться на автора. Лента «Подписки» показывает
новые поступления после подписки внутри приложения. Первичная загрузка исключена из новинок.
Столбец даты сохраняет значение INPX или ZIP.

Чтобы сменить свой пароль, откройте профиль и выберите **Сменить пароль** под именем. Введите текущий пароль и дважды новый (10–128 символов). Текущий сеанс сохранится, на других устройствах потребуется войти заново.

У администратора в профиле две вкладки. На вкладке **Мой профиль** доступны личные книги и подписки. В **Администрировании** есть два раздела.

- В **Настройках приложения** можно сменить подключение библиотеки и закрыть или открыть самостоятельную регистрацию.
- В **Управлении пользователями** можно создать читателя даже при закрытой регистрации, сменить его пароль, заблокировать или разблокировать учётную запись. Подтвердите действие своим паролем администратора. Блокировка и смена пароля завершают сеансы читателя и сохраняют его данные. Доступ к общедоступному каталогу остаётся открытым.

Нажмите на имя в шапке, чтобы открыть профиль. Счётчики статусов и избранного ведут
на соответствующие полки и учитывают доступные книги. Любимых авторов можно добавить
через поиск в профиле, из списка подписок или в карточке книги. Их имена на главной
открывают книги выбранного автора. Удаление из любимых сохраняет подписку и наоборот.

В разделе «Мои подборки» нажмите на название, чтобы открыть книги, на карандаш,
чтобы переименовать подборку, или на корзину, чтобы удалить её после подтверждения.
Книги, отметки и другие подборки сохраняются. Новое название должно быть свободно.
При переименовании подборки все ваши сохранённые поиски с ней автоматически
переходят на новое название. При удалении подборки из них убирается только её фильтр.
Остальные условия, сортировка и номер страницы сохраняются. Если подборка была
единственным условием, сохранённый поиск открывает весь каталог.

Заголовки таблицы сортируют всю выдачу. Shift добавляет условие, Alt исключает его.
«Исключать по клику» позволяет исключать авторов, серии, жанры и языки из выдачи.
Кнопка «−» рядом с жанром или активным условием исключает значение, «+» делает его
положительным фильтром, а «×» снимает условие.
Адрес сохраняет параметры выдачи. «Скрыть дубли» группирует по названию, авторам и языку.
Через карточку доступны остальные издания. Пакеты ZIP ограничены 300 книгами и 512 МиБ
до сжатия. Для длинных серий доступны следующие части. При превышении размера уменьшите выборку.

Фоновый обработчик сохраняет прогресс по книгам и читает только заголовки FB2. Поля
аннотации, переводчика и издательства доступны для поиска по мере обработки. Покрытие
показано в «Ещё фильтры». Обложки загружаются по запросу и кешируются в памяти.
Проверка с синтетическими архивами и отдельными контейнерами — `python3 tests/shelf.py IMAGE`.

### Индексация из командной строки

Индекс можно построить без запуска веб-сервера — удобно для cron или шага деплоя:

```bash
dotnet run --project MyHomeLib.Web -- index           # или: dotnet MyHomeLib.Web.dll index
dotnet run --project MyHomeLib.Web -- index --force   # перестроить, даже если ничего не изменилось
```

| Код выхода | Значение |
|---|---|
| `0` | Индекс актуален (перестроен или уже был свежим) |
| `1` | Индексация не удалась, рабочего индекса нет |
| `2` | Коллекцию прочитать не удалось; отдаётся прежний индекс, возможно устаревший |

### Полная сборка вместе с SPA

```bash
dotnet publish MyHomeLib.Web -c Release -o ./publish
```

Цель `BuildClientUi` сама соберёт SPA и положит её в `wwwroot`. Чтобы этого не делать, добавьте `-p:BuildClientApp=false`.

### Разработка фронтенда с hot-reload

```bash
cd MyHomeLib.Ui
npm run dev
```

---

## Конфигурация

### Секция `Library`

| Ключ | Обязательно | По умолчанию | Описание |
|------|-------------|--------------|----------|
| `MagnetUri` | Для торрента | — | Магнет-ссылка библиотеки |
| `InpxPath` | Для локального индекса | — | Путь к файлу INPX для индексации и загрузки в браузер |
| `ArchiveDirectory` | Для локальных ZIP | — | Каталог с архивами из INPX. Подключите его только для чтения. Приоритет перед TorrServe |
| `LocalScanSeconds` | Нет | 0 | Интервал проверки локальных архивов и INPX в секундах. 0 отключает проверку |
| `RemoveMissingArchives` | Нет | false | Убирать книги после подтверждённого удаления локального ZIP |
| `Title` | Нет | `MyHomeLib` | Название коллекции, если его нет в самом INPX |
| `ForceReindex` | Нет | `false` | Переиндексировать при старте, даже если ничего не изменилось |
| `IncludeDeleted` | Нет | `true` | Индексировать книги, помеченные в INPX как удалённые. Флаг означает «снято с сайта», а не «нет в торренте» — файл почти всегда на месте |
| `BlockedGenres` | Нет | `[]` | Коды жанров, скрытые в `/m` и `/opds` (например, `love_erotica`, `love_hard`, `home_sex` для детской читалки). Это фильтр, а не замок: `/api` и скачивание по прямой ссылке не ограничиваются |
| `IndexBatchSize` | Нет | `10000` | Размер пачки документов при загрузке в Meilisearch |

### Секция `Meili`

| Ключ | Обязательно | По умолчанию | Описание |
|------|-------------|--------------|----------|
| `Url` | Да | `http://localhost:7700` | Адрес Meilisearch |
| `ApiKey` | Нет | — | Мастер-ключ, если Meilisearch запущен с ключом |
| `IndexUid` | Нет | `books` | Имя индекса |

### Секция `Torrent`

| Ключ | Обязательно | По умолчанию | Описание |
|------|-------------|--------------|----------|
| `TorrServeUrl` | Да | `http://127.0.0.1:8090` | Адрес TorrServe |
| `MaxConcurrentDownloads` | Нет | `2` | Сколько скачиваний одновременно обращаются к TorrServe |
| `MaxQueuedDownloads` | Нет | `40` | Сколько скачиваний может ждать в очереди; остальные получают `503` |
| `QueueTimeoutSeconds` | Нет | `180` | Сколько скачивание ждёт в очереди, прежде чем получить отказ |
| `FileListCacheMinutes` | Нет | `10` | Сколько минут доверять списку файлов торрента до повторного добавления. `0` — не кэшировать |
| `DownloadBurstPerClient` | Нет | `30` | Сколько скачиваний один IP может начать разом (например, серию); сверх — `429`. `0` — без ограничения |
| `DownloadsPerMinutePerClient` | Нет | `10` | С какой скоростью этот запас восстанавливается, скачиваний в минуту |

### Пример `appsettings.json`

```json
{
  "Library": {
    "MagnetUri": "magnet:?xt=urn:btih:...",
    "Title": "Flibusta"
  },
  "Meili": {
    "Url": "http://127.0.0.1:7700",
    "ApiKey": "",
    "IndexUid": "books"
  },
  "Torrent": {
    "TorrServeUrl": "http://127.0.0.1:8090"
  }
}
```

---

## Standalone-версия (один HTML-файл)

Если вы просто хотите пользоваться библиотекой, не поднимая собственный сервер — используйте standalone-сборку.

**🌐 Публичная ссылка:** [https://alfeg.github.io/homelib-ui/index.html](https://alfeg.github.io/homelib-ui/index.html)

Или скачайте файл:

1. Скачайте файл [`docs/index.html`](docs/index.html) — его собирает `npm run build-standalone`.
2. Откройте его в браузере (двойной клик или `file://`).
3. По умолчанию приложение подключается к публичному серверу **books.alfeg.net**.

Индекс (~700 000 книг) скачивается с публичного сервера, парсится в браузере и сохраняется в IndexedDB. Повторные открытия — мгновенные.

### Хотите использовать собственный сервер?

В форме подключения библиотеки раскройте раздел **⚙ API сервер** и введите URL вашего инстанса, например `https://my-server.example.com`. Значение сохраняется в `localStorage` браузера.

> Собственный сервер разворачивается через Docker Compose (см. выше). Библиотеку выбирает сервер через `LIBRARY_MAGNET_URI`, в браузере магнет-ссылка не вводится.

---

## Первый запуск

1. Сервер скачивает INPX (~35 МБ) через TorrServe. На холодном торренте это может занять минуту-другую.
2. INPX парсится (~700 000 строк за ~1,5 с) и загружается в Meilisearch пачками. Полная индексация — около 5 минут.
3. Пока идёт индексация, `/m` и `/opds` отдают страницу с прогрессом и сами обновляются; `/api/status` возвращает то же самое в JSON.
4. После готовности поиск отвечает за единицы миллисекунд.

**При перезапуске** индекс не строится заново: сервер сверяет содержимое коллекции и, если оно не изменилось, готов через несколько секунд.

---

## Поиск и фильтры

- **Поиск** по названию, автору, серии — с допуском опечаток (Meilisearch). `ё` и `е` не различаются.
- **Фильтры** — жанр, язык, автор, серия.
- На основной странице нажмите на значение в таблице для новой выборки. **Shift + клик** добавляет фильтр к текущему поиску, средняя кнопка открывает отдельную вкладку. Для нескольких авторов показываются их совместные книги. Из выбранных жанров достаточно совпадения с одним. Чтобы снять фильтр, нажмите на него под строкой поиска.
- **Год** — это год **поступления книги в коллекцию**, а не год издания: даты издания в INPX нет.

Основная страница (`/`) проверяет `/api/status` и запрашивает по 30 книг через `/api/search?catalog=true`. Поиск и фильтрацию выполняет Meilisearch. Книги скачиваются по UID через `/download/{uid}`.

---

## Скачивание книг

1. Найдите книгу в поиске.
2. Нажмите ⬇ рядом с нужной книгой — сервер стримит книгу из TorrServe напрямую в браузер.

Ничего не сохраняется на сервере.

TorrServe загружает только те фрагменты торрента, которые содержат нужную книгу. Типичное время — несколько секунд; если архив «холодный», сервер повторяет попытку. Одновременных скачиваний ограниченное число (см. `Torrent:MaxConcurrentDownloads`), лишние ждут в очереди или получают `503`.

---

## Использование памяти

- **Сервер** (~100–200 МБ): INPX держится в памяти только во время индексации, книги на диск не сохраняются.
- **Meilisearch**: ~1,5–2 ГБ на диске под индекс ~700 000 книг. Пик потребления RAM приходится на индексацию и ограничивается `MEILI_MAX_INDEXING_MEMORY`.
- **Браузер** загружает страницу результатов и счётчики фильтров. Только отдельная standalone-сборка скачивает INPX и строит индекс в IndexedDB.

---

## Структура проекта

```
MyHomeLibServer.slnx
├── MyHomeLib.Library/   # Модель книги, парсер INPX, отпечаток коллекции (.NET)
├── MyHomeLib.Web/       # ASP.NET Core: индексация, поиск, OPDS, /m, загрузки
├── MyHomeLib.Ui/        # Vue 3 + TypeScript + Vite SPA
└── inpx-parser/         # парсер INPX для standalone-сборки
```

### Ключевые файлы

| Файл | Назначение |
|------|-----------|
| `MyHomeLib.Library/InpReader.cs` | Разбор строк `.inp`: разделитель `\x04`, UTF-8/CP1251, устойчив к битым полям |
| `MyHomeLib.Library/BookUid.cs` | Стабильный идентификатор книги. Id из INPX не уникальны |
| `MyHomeLib.Library/InpxSignature.cs` | Отпечаток коллекции: решает, нужна ли переиндексация |
| `MyHomeLib.Web/Services/Search/LibraryIndexerService.cs` | Загрузка INPX в Meilisearch при старте |
| `MyHomeLib.Web/Services/Search/LibrarySearchService.cs` | Единственный путь запросов для API, OPDS и `/m` |
| `MyHomeLib.Web/LibraryCli.cs` | Команда `index`: индексация без веб-сервера |
| `MyHomeLib.Web/Services/TorrServe/TorrServeThrottle.cs` | Ограничение и очередь одновременных скачиваний |
| `MyHomeLib.Web/Services/HttpRangeStream.cs` | Seekable Stream поверх HTTP Range |
| `MyHomeLib.Web/Controllers/OpdsController.cs` | OPDS 1.2 каталог |
| `MyHomeLib.Web/Views/Thin/` | Страницы `/m` без JavaScript |
| `MyHomeLib.Ui/src/composables/useServerLibrary.ts` | Поиск и фильтры основной страницы |
| `MyHomeLib.Ui/src/workers/searchIndex.worker.ts` | MiniSearch в standalone-сборке |
| `Dockerfile` | Многоэтапная сборка (.NET 10 + Node.js → ASP.NET runtime, порт 8080) |
| `docker-compose.yml` | TorrServe + Meilisearch + MyHomeLib |

---

## Лицензия

[MIT](LICENSE)

---

---

# MyHomeLib UI — English

Choose **FB2** for the original or **EPUB** for on-demand server conversion. This works for individual downloads, selections and series. The latter two produce ZIP files. EPUB conversion accepts FB2 files up to 64 MiB with up to 12 million text characters and supports inline JPEG, PNG and GIF images. Very complex documents may exceed conversion limits. Download the original if conversion fails.

A self-hosted web application for searching and downloading books from the [Flibusta](https://flibusta.is/) e-book library distributed as a BitTorrent.

## Installing this fork with a local library

On a Linux host with local Docker Engine, Compose v2+, Git and Python 3.10+, clone the `main` branch of `Mike-iLeech/homelib-ui`. Run `python3 install.py` and open the one-time loopback link, or use `python3 install.py --terminal` over SSH. Optionally add `--library /srv/books` or `--library '//NAS/Books'` to skip the path prompt. Create the administrator before opening the site on port 5080.

The read-only folder needs one INPX and FB2 ZIPs. SMB 3.1.1 supports guest access or a separate username (optionally `DOMAIN\user`) and password. Docker administrators can see credentials in the external volume options. Keep that volume and use a stable server IP. If the credentials contain commas, mount the share on the host first. Use a trusted network, as the catalog and downloads are public. Keep `.homelib` and the Docker volumes. Rerun the same installer without arguments after updating the sources. The torrent configuration below is separate.

To change your own password, select **Change password** below your name in your profile. Enter the current password and confirm a new one (10–128 characters). You stay signed in here and other sessions are revoked.

The administrator has two profile tabs. **My profile** contains personal books and subscriptions. Under **Administration → User management**, confirm with your own password to add readers, change their passwords or block and unblock accounts. Blocking or changing a password revokes sessions and preserves reader data. **Application settings** controls self-registration (open by default). Closing registration still allows the administrator to create accounts. The public catalog remains accessible.

Administrators can change the library folder and SMB credentials under **Profile → Administration → Application settings → Library connection**. Confirm with the administrator password over HTTPS or an SSH tunnel. The old catalog remains available while a separate index is built. Allow disk space for both indexes and a short application restart. The installer configures a local systemd helper with Docker access. Without systemd, keep `python3 manage.py` running as the installer user. The web container only sees the helper's Unix socket.

## How the BitTorrent version works

The Flibusta library is a single large torrent (~500 GB) containing thousands of ZIP archives with FB2 books and an INPX index file with metadata for all books.

MyHomeLib **never downloads the full torrent**. Instead:

1. **On server start** — only the INPX index (~35 MB) is fetched via [TorrServe](https://github.com/YouROK/TorrServer), parsed on the server and bulk loaded into [Meilisearch](https://www.meilisearch.com/). The first build of ~700,000 books takes around five minutes; later restarts reuse the index when the collection has not changed.
2. **On search** — the query goes to Meilisearch: full-text with typo tolerance, plus facets over genres, languages and series. Responses come back in single-digit milliseconds.
3. **On download** — the server reads only the needed byte range out of a ZIP archive (~2–2.5 GB each) through TorrServe HTTP Range requests and returns the one book.

The magnet URI is set **only in server configuration** (`Library__MagnetUri`). Clients cannot supply one.

### Interfaces

| Path | Audience |
|------|----------|
| `/` | Vue SPA — a normal desktop or phone browser |
| `/m` | Server-rendered HTML with no JavaScript — e-readers, e-ink, low-power devices |
| `/opds` | OPDS 1.2 catalog — reader apps that speak OPDS |
| `/api` | JSON API — `search`, `author`, `series`, `book`, `status`, `genres` |
| `/download/{uid}` | Download one book (`/download/{uid}.zip` wraps it in a ZIP) |

`/m` and `/opds` offer search, genres, languages, authors, series, recently added (`new`) and all books (`all`). A `/m` search can be scoped to the section you are in. The `/m` interface is in Russian or English, switched from a link at the foot of each page and remembered in a cookie.

E-reader browsers (PocketBook, Kindle, Kobo, Onyx, Boox, reMarkable) are redirected from the site root to `/m`. Open `/?full=1` to get the SPA anyway.

---

## Standalone build (single HTML file)

The easiest way to start — no installation or server required.

**🌐 Public link:** [https://alfeg.github.io/homelib-ui/index.html](https://alfeg.github.io/homelib-ui/index.html)

Or download the file:

1. Download [`docs/index.html`](docs/index.html) — produced by `npm run build-standalone`.
2. Open it in any browser (double-click or `file://`).
3. By default it connects to the public server **books.alfeg.net**.

The index (~700,000 books) is downloaded from the public server, parsed in the browser, and cached in IndexedDB. Repeat visits are instant.

### Using your own server

On the library connection screen expand **⚙ API Server** and enter your instance URL, e.g. `https://my-server.example.com`. The value is saved in `localStorage`.

> Your server is deployed via Docker Compose (see above). The server picks the library through `LIBRARY_MAGNET_URI`; the magnet URI is never entered in the browser.

---

## Getting started

| | Option | When to use |
|---|--------|-------------|
| 🥇 | [Standalone HTML](#standalone-build-single-html-file) | Just use it — no server, no installation |
| 🥈 | [Docker Compose](#quick-start-with-docker-compose) | Self-hosting on your own server |

---

## Quick start with Docker Compose

```bash
git clone <repo>
cd homelib-ui
cp .env.example .env
```

Edit `.env` — at minimum point it at a library:

```ini
LIBRARY_MAGNET_URI=magnet:?xt=urn:btih:...
LIBRARY_TITLE=Flibusta
MEILI_MASTER_KEY=at-least-16-bytes
```

```bash
docker compose up -d
```

`docker-compose.yml` starts three services:
- **torrserve** — TorrServe, which does all the BitTorrent work
- **meilisearch** — the search engine, with data in the `meili_data` volume
- **myhomelib** — the web app on port `5080`

Open [http://localhost:5080](http://localhost:5080).

Step-by-step guide: [docs/docker](https://alfeg.github.io/homelib-ui/docker/#en).

For the smallest setup use `docker-compose.minimal.yml`: the same three services, the published `ghcr.io/alfeg/homelib-ui` image (no clone needed), only port `5080` exposed, Meilisearch without a key:

```bash
LIBRARY_MAGNET_URI='magnet:?xt=urn:btih:...' docker compose -f docker-compose.minimal.yml up -d
```

Bot protection: `/robots.txt` disallows `/download/` and `/api/`, crawlers on `/download` get `403`, and one IP may start up to 30 downloads at once (`Torrent:DownloadBurstPerClient`), then 10 a minute (`Torrent:DownloadsPerMinutePerClient`).

> **The first start takes about five minutes** — fetching the INPX and building the index. While that runs, `/m` and `/opds` serve a progress page that refreshes itself.

### Resource requirements

| | |
|---|---|
| Disk for the Meilisearch index | ~1.5–2 GB for ~700,000 books |
| RAM while indexing | capped by `MEILI_MAX_INDEXING_MEMORY` (512 MB by default) |
| RAM when serving | a few hundred MB |

### Customising settings

Edit `.env`, or the environment variables in `docker-compose.yml`. Nested config keys use a double underscore (`__`) as the separator.

---

## Running locally (without Docker)

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js 20+](https://nodejs.org/) — only needed to build the frontend
- **TorrServe** — grab a binary from the [releases page](https://github.com/YouROK/TorrServer/releases); it listens on `http://127.0.0.1:8090` by default
- **Meilisearch** — easiest from compose:

  ```bash
  docker compose up -d meilisearch
  ```

  It listens on `http://127.0.0.1:7701`. The master key must be at least 16 bytes or Meilisearch refuses to start in production mode.

### Build the frontend

Parser package first, then the SPA: `MyHomeLib.Ui` consumes `inpx-parser` as a local dependency and will not build without its `dist`.

```bash
cd inpx-parser && npm ci && npm run build
cd ../MyHomeLib.Ui && npm ci && npm run build
```

### Run the backend

```bash
dotnet run --project MyHomeLib.Web
```

The magnet URI and service addresses come from environment variables:

```bash
Library__MagnetUri="magnet:?xt=urn:btih:..."
Torrent__TorrServeUrl="http://127.0.0.1:8090"
Meili__Url="http://127.0.0.1:7701"
Meili__ApiKey="your-key"
```

> Prefer `127.0.0.1` over `localhost`. On a machine with VPN adapters, connecting to `localhost` can cost ~200 ms per request on a failed IPv6 attempt before falling back.

For development you can point at a local INPX file and skip TorrServe entirely:

```bash
Library__InpxPath="D:\books\flibusta_fb2_local.inpx"
```

### Personal shelves

For a monitored local ZIP library with removal checks, mount a separate persistent writable
directory at `/data` and set `Library__ShelfPath=/data`. Keep the library read-only. Back up
the SQLite database and session keys together. Registration is open to visitors, and guests
can still browse and download. Use HTTPS for credentials. The first import establishes a baseline.
Following an author adds future arrivals to an in-app feed. Metadata search covers the FB2
headers processed so far. The More filters panel reports progress. Click column headers to
sort, Shift-click to add a filter and Alt-click to exclude one. ZIP batches allow up to
300 books and 512 MiB before compression. Run `python3 tests/shelf.py IMAGE` to test.

### Automatic local additions

With a local INPX, set `Library__ArchiveDirectory` and `Library__LocalScanSeconds=60`.
Mount the directory read-only. After two scans with the same size and modification time,
the server reads new ZIPs. For books missing from INPX it reads metadata from root-level
FB2 entries and uses the ZIP entry date. With `IncludeDeleted=false` it waits for INPX
because only INPX records withdrawals.

Replace INPX under the same name to supply authoritative metadata. Search stays online.
Missing rows are kept. With `IncludeDeleted=false`, explicit withdrawals remove books from search.
Copy large files under temporary extensions and rename when complete. The synthetic test
requires Docker and cached app and Meilisearch v1.24 images — `python3 tests/local-refresh.py IMAGE`.

#### Removing books when a ZIP is deleted

Enable `Library__RemoveMissingArchives=true` alongside local polling. After three successful
scans with the same missing ZIPs, the server removes just their books from search. The
directory stays read-only. Restoring a ZIP triggers import even if its timestamp is unchanged.

Each check confirms individual file absence and opens the INPX and another known ZIP.
Access errors, an empty directory or loss of more than 10% of known archives reset the
counter. Small collections allow one removal. Automatic removal never drops the last
archive or empties the index. Bulk removals require separate maintenance.
This mode blocks the INPX-only `index` command, which could restore missing ZIPs.
To rebuild, start the web server with `Library__ForceReindex=true`.

Rebuilding a nonempty collection in polling mode requires disk space for a second copy.
Missing known ZIPs defer the swap. A compatible live index stays searchable during retries.

### Indexing from the command line

The index can be built without starting the web server — handy for cron or a deploy step:

```bash
dotnet run --project MyHomeLib.Web -- index           # or: dotnet MyHomeLib.Web.dll index
dotnet run --project MyHomeLib.Web -- index --force   # rebuild even when nothing changed
```

| Exit code | Meaning |
|---|---|
| `0` | The index is current (rebuilt, or already up to date) |
| `1` | Indexing failed and no usable index is present |
| `2` | The collection could not be read; the existing, possibly stale, index is served |

### Full build including the SPA

```bash
dotnet publish MyHomeLib.Web -c Release -o ./publish
```

The `BuildClientUi` target builds the SPA and copies it into `wwwroot`. Pass `-p:BuildClientApp=false` to skip it.

### Frontend development with hot-reload

```bash
cd MyHomeLib.Ui
npm run dev
```

---

## Configuration

### `Library` section

| Key | Required | Default | Description |
|-----|----------|---------|-------------|
| `MagnetUri` | For torrents | — | Library magnet URI |
| `InpxPath` | For a local index | — | INPX file used for indexing and served to the browser |
| `ArchiveDirectory` | For local ZIPs | — | Read-only directory containing the ZIPs named in the INPX. Takes precedence over TorrServe |
| `LocalScanSeconds` | No | 0 | Local ZIP and INPX polling interval in seconds. 0 disables polling |
| `RemoveMissingArchives` | No | false | Remove books after confirming a local ZIP was deleted |
| `Title` | No | `MyHomeLib` | Collection name, used when the INPX does not carry one |
| `ForceReindex` | No | `false` | Rebuild on startup even when nothing changed |
| `IncludeDeleted` | No | `true` | Index books the INPX flags as deleted. The flag means "withdrawn from the website", not "missing from the torrent" — the file is almost always there |
| `BlockedGenres` | No | `[]` | Genre codes hidden from `/m` and `/opds` (e.g. `love_erotica`, `love_hard`, `home_sex` for a child's reader). A filter, not a lock: `/api` and direct download links are not restricted |
| `IndexBatchSize` | No | `10000` | Documents per batch when loading Meilisearch |

### `Meili` section

| Key | Required | Default | Description |
|-----|----------|---------|-------------|
| `Url` | Yes | `http://localhost:7700` | Meilisearch address |
| `ApiKey` | No | — | Master key, when Meilisearch runs with one |
| `IndexUid` | No | `books` | Index name |

### `Torrent` section

| Key | Required | Default | Description |
|-----|----------|---------|-------------|
| `TorrServeUrl` | Yes | `http://127.0.0.1:8090` | TorrServe address |
| `MaxConcurrentDownloads` | No | `2` | Downloads allowed to talk to TorrServe at once |
| `MaxQueuedDownloads` | No | `40` | Downloads allowed to wait for a slot; beyond this they get `503` |
| `QueueTimeoutSeconds` | No | `180` | How long a queued download waits before it is refused |
| `FileListCacheMinutes` | No | `10` | How long the torrent's file list is trusted before the torrent is re-added. `0` disables |
| `DownloadBurstPerClient` | No | `30` | Downloads one IP may start at once (e.g. a series); beyond that, `429`. `0` disables |
| `DownloadsPerMinutePerClient` | No | `10` | How fast that allowance refills, in downloads per minute |

### Example `appsettings.json`

```json
{
  "Library": {
    "MagnetUri": "magnet:?xt=urn:btih:...",
    "Title": "Flibusta"
  },
  "Meili": {
    "Url": "http://127.0.0.1:7700",
    "ApiKey": "",
    "IndexUid": "books"
  },
  "Torrent": {
    "TorrServeUrl": "http://127.0.0.1:8090"
  }
}
```

---

## First start

1. The server fetches the INPX (~35 MB) through TorrServe. On a cold torrent this can take a minute or two.
2. The INPX is parsed (~700,000 rows in ~1.5 s) and loaded into Meilisearch in batches. A full build takes about five minutes.
3. While indexing runs, `/m` and `/opds` serve a progress page that refreshes itself; `/api/status` returns the same as JSON.
4. Once ready, searches answer in single-digit milliseconds.

**On restart** nothing is rebuilt: the server fingerprints the collection and, when it has not changed, is ready within seconds.

---

## Search and filters

- **Search** over title, author and series, with typo tolerance (Meilisearch). `ё` and `е` are treated as the same letter.
- **Filters** — genre, language, author, series.
- On the main page, click a value in the table to start a new search. **Shift + click** adds a filter to the current search. Middle-click opens a separate tab. Books must match every selected author and at least one of the selected genres. Click a filter below the search bar to remove it.
- **Year** is the year a book **entered the collection**, not its publication year: the INPX carries no publication date.

The hosted SPA (`/`) checks `/api/status` and requests 30 books per page from `/api/search?catalog=true`. Meilisearch handles search and filters. Downloads use `/download/{uid}`.

---

## Downloading books

1. Find the book.
2. Click ⬇ next to it — the server streams the book from TorrServe straight to the browser.

Nothing is stored on the server. TorrServe fetches only the torrent pieces that cover the book; a download typically takes a few seconds, and a cold archive is retried. Concurrent downloads are capped (`Torrent:MaxConcurrentDownloads`); the rest queue or get `503`.

---

## Memory usage

- **Server** (~100–200 MB): the INPX is held in memory only while indexing, and no book is written to disk.
- **Meilisearch**: ~1.5–2 GB on disk for an index of ~700,000 books. RAM peaks during indexing and is capped by `MEILI_MAX_INDEXING_MEMORY`.
- **Browser** loads one page of results and facet counts. Only the standalone build downloads the INPX and builds an IndexedDB index.

---

## Project structure

```
MyHomeLibServer.slnx
├── MyHomeLib.Library/   # Book model, INPX parser, collection fingerprint (.NET)
├── MyHomeLib.Web/       # ASP.NET Core: indexing, search, OPDS, /m, downloads
├── MyHomeLib.Ui/        # Vue 3 + TypeScript + Vite SPA
└── inpx-parser/         # browser-side INPX parser for the standalone build
```

### Key files

| File | Purpose |
|------|---------|
| `MyHomeLib.Library/InpReader.cs` | Parses `.inp` rows: `\x04` delimiter, UTF-8/CP1251, tolerant of malformed fields |
| `MyHomeLib.Library/BookUid.cs` | Stable book identifier — INPX ids are not unique |
| `MyHomeLib.Library/InpxSignature.cs` | Collection fingerprint that decides whether a reindex is needed |
| `MyHomeLib.Web/Services/Search/LibraryIndexerService.cs` | Loads the INPX into Meilisearch at startup |
| `MyHomeLib.Web/Services/Search/LibrarySearchService.cs` | The single query path behind the API, OPDS and `/m` |
| `MyHomeLib.Web/LibraryCli.cs` | The `index` command: indexing without the web server |
| `MyHomeLib.Web/Services/TorrServe/TorrServeThrottle.cs` | Caps and queues concurrent downloads |
| `MyHomeLib.Web/Services/HttpRangeStream.cs` | Seekable `Stream` backed by HTTP Range — lets `ZipArchive` read a remote ZIP without downloading all of it |
| `MyHomeLib.Web/Controllers/OpdsController.cs` | OPDS 1.2 catalog |
| `MyHomeLib.Web/Views/Thin/` | The no-JavaScript `/m` pages |
| `MyHomeLib.Ui/src/composables/useServerLibrary.ts` | Hosted search and filters |
| `MyHomeLib.Ui/src/workers/searchIndex.worker.ts` | MiniSearch for the standalone build |
| `Dockerfile` | Multi-stage build: .NET 10 SDK + Node.js → ASP.NET runtime, port 8080 |
| `docker-compose.yml` | Starts TorrServe + Meilisearch + MyHomeLib |

---

## License

[MIT](LICENSE)
