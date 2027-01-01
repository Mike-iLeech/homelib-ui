# Технический справочник MyHomeLib

[На главную](../README.md) · [Руководство администратора](server.md) · [English](README.en.md)

## Какой режим выбрать

| Задача | Точка входа | Где работает поиск |
| --- | --- | --- |
| Подключить собственную папку с архивами | [install.py](../install.py) | На сервере, в Meilisearch и SQLite |
| Разрабатывать приложение | [MyHomeLib.Web](../MyHomeLib.Web) и [MyHomeLib.Ui](../MyHomeLib.Ui) | На сервере |
| Использовать библиотеку из BitTorrent | [docker-compose.yml](../docker-compose.yml) и TorrServe | На сервере |
| Собрать отдельный HTML-клиент для совместимого API | [vite.config.standalone.ts](../MyHomeLib.Ui/vite.config.standalone.ts) | В браузере, с локальным индексом |

Для домашнего сервера с личными профилями и управлением библиотекой используйте первый вариант. Все компоненты приложения собираются из исходников форка. Установщик создаёт проект Compose со своим именем и файлом `.homelib/compose.json`.

## Что за что отвечает

- [MyHomeLib.Library](../MyHomeLib.Library) читает записи INPX. Идентификатор книги зависит от архива, имени файла и расширения. Для ссылок берите `uid` из ответа сервера.
- [Серверный индекс](../MyHomeLib.Web/Services/Search) хранит в Meilisearch названия, авторов и серии для поиска. Отображаемые строки сохраняют оригинальное написание. В поисковых полях «ё» и «е» совпадают.
- [ShelfStore](../MyHomeLib.Web/Services/ShelfStore.cs) хранит в SQLite профили, отметки и дополнительный каталог. [ShelfIndex](../MyHomeLib.Web/Services/ShelfIndex.cs) в фоне обрабатывает описания книг. Отсюда берутся расширенные фильтры, группировка изданий и сведения о поступлениях.
- [Контроллер скачивания](../MyHomeLib.Web/Controllers/DownloadController.cs) получает книгу из ZIP. [Конвертер](../MyHomeLib.Web/Services/Fb2Epub.cs) формирует EPUB по запросу. Сборка серии или выделенных книг реализована в [ShelfController.Books.cs](../MyHomeLib.Web/Controllers/ShelfController.Books.cs).
- [Веб-интерфейс](../MyHomeLib.Ui/src/pages/LibraryPage.vue) написан на Vue и TypeScript. [История каталога](../MyHomeLib.Ui/src/composables/catalogHistory.ts) хранит условия поиска, страницу и положение прокрутки.
- [Установщик](../install.py) проверяет источник и создаёт владельца. [Помощник](../manage.py) проверяет новое подключение и переключает каталог. См. [подробности](server.md).

## Публичные маршруты

Для примеров ниже приложение слушает порт 5080. До готовности индекса запросы к каталогу могут возвращать HTTP 503.

```bash
curl -fsS http://127.0.0.1:5080/api/status
curl -fsSG http://127.0.0.1:5080/api/search \
  --data-urlencode 'q=Верн' --data 'lang=ru' --data 'catalog=true' --data 'size=5'
```

| GET | Что возвращает |
| --- | --- |
| `/api/status` | Поля `ready`, `phase`, `percent`, `totalBooks`, `indexedAt` и сообщение об ошибке |
| `/api/search` | Поиск по `q`. Допустимы `author`, `series`, `genre`, `lang`, `yearFrom`, `yearTo`, `page`, `size` и `sort=new`. Для режима каталога добавьте `catalog=true`. |
| `/api/genres` | Жанры и число книг |
| `/api/author?name=…`, `/api/series?name=…` | Книги указанного автора или серии |
| `/api/book/{uid}` | Сведения о книге |
| `/download/{uid}` | Исходный файл |
| `/download/{uid}.zip` | Одна книга в ZIP |
| `/download/{uid}.epub` | Конвертация из FB2 в EPUB |
| `/m`, `/opds` | Облегчённый HTML и каталог OPDS 1.2 |

Вместо `{uid}` подставьте значение `books[].uid`. Прямые ссылки и OPDS не передают заголовок личной полки. Для истории скачиваний используйте основной веб-интерфейс после входа.

При ответе `413` уменьшите размер пакета, при `422` скачайте исходник. Если сервер ответил `429`, проверьте `Retry-After` и повторите запрос позже.

## Сборка и разработка

Для контейнерной сборки из корня проекта достаточно Docker.

```bash
docker build -t homelib:dev .
```

Для разработки без контейнера приложения нужны .NET 10 SDK, Node.js с npm и доступный Meilisearch. В CI используются Node.js 24 и Meilisearch v1.24. До сборки интерфейса подготовьте пакет [inpx-parser](../inpx-parser), который подключён как локальная зависимость.

```bash
(cd inpx-parser && npm ci && npm run build)
(cd MyHomeLib.Ui && npm ci && npm run build)
dotnet build MyHomeLibServer.slnx
```

Пример для Bash с уже работающим Meilisearch и тестовой коллекцией. Подставьте имя своего INPX. Выберите отдельную базу для разработки. Если поисковый сервер требует авторизацию, передайте ключ через `Meili__ApiKey`.

```bash
export Library__InpxPath=/srv/books/library.inpx
export Library__ArchiveDirectory=/srv/books
export Library__LocalScanSeconds=60
export Library__RemoveMissingArchives=true
export Library__ShelfPath="$PWD/shelf"
export Meili__Url=http://127.0.0.1:7700
export Meili__IndexUid=books_dev
dotnet run --project MyHomeLib.Web
```

В другом терминале выполните `cd MyHomeLib.Ui` и `npm run dev`. Откройте `http://127.0.0.1:5175/`. Vite передаёт запросы к API и скачивания на `127.0.0.1:5080`. Для OPDS обращайтесь к серверу на порту 5080 напрямую. При ручном запуске первый зарегистрированный читатель не получает прав администратора.

Для выпуска приложения выполните `dotnet publish MyHomeLib.Web -c Release -o ./publish` после сборки парсера. Цель `BuildClientUi` собирает веб-интерфейс и копирует его в `wwwroot`. Параметр `-p:BuildClientApp=false` отключает этот шаг, когда интерфейс подготовлен отдельной стадией, как в [Dockerfile](../Dockerfile).

### Проверки

```bash
(cd MyHomeLib.Ui && npm run ts && npm exec -- eslint src && npm test)
python3 tests/smb-setup.py
```

Интеграционные тесты создают временные проекты Docker с синтетическими книгами. На отдельном тестовом Linux-хосте подготовьте образ `homelib:dev` командой сборки выше и выполните следующие команды. Последние два сценария работают с SQLite в каталогах, где контейнер создаёт файлы от root. В CI они запускаются через `sudo` с доступом к тому же Docker Engine.

```bash
docker pull getmeili/meilisearch:v1.24
python3 -u tests/first-run.py homelib:dev
python3 -u tests/local-refresh.py homelib:dev
sudo python3 -u tests/shelf.py homelib:dev
sudo python3 -u tests/change-library.py homelib:dev
```

Полная последовательность проверок находится в [ci.yml](../.github/workflows/ci.yml).

## Настройки сервера

Ниже приведены переменные окружения приложения для ручного развёртывания. В JSON двойное подчёркивание соответствует вложенной секции. Например, `Library__Title` задаёт поле `Title` секции `Library`. Установщик уже настраивает локальную библиотеку, опрос папки и личные полки.

| Переменная | Назначение |
| --- | --- |
| `Library__InpxPath` | Полный путь к INPX внутри контейнера или процесса |
| `Library__ArchiveDirectory` | Папка с ZIP, доступная приложению только для чтения. Имеет приоритет перед TorrServe. |
| `Library__ShelfPath` | Отдельная папка с правом записи для SQLite и ключей сеансов. Без неё маршруты `/api/shelf` отключены. |
| `Library__LocalScanSeconds` | Интервал проверки папки. По умолчанию 0 отключает опрос, установщик задаёт 60. |
| `Library__RemoveMissingArchives` | Подтверждать исчезновение ZIP и убирать его книги из поиска. В установщике включено. |
| `Library__IncludeDeleted` | По умолчанию `true`. Пометка об удалении в INPX не всегда означает отсутствие FB2 в архиве. При `false` для новых книг требуется запись в INPX. |
| `Library__ForceReindex` | Принудительно перестроить индекс при запуске. Для разовой пересборки верните `false` после завершения. |
| `Library__IndexBatchSize` | Число документов в пакете Meilisearch, по умолчанию 10 000 |
| `Library__Title` | Название коллекции, если его нет в INPX |
| `Library__BlockedGenres` | Массив кодов жанров для скрытия в `/m` и OPDS. API и прямые ссылки остаются доступны. |
| `Library__MagnetUri` | Источник для режима BitTorrent. Задаётся на сервере. |
| `Meili__Url`, `Meili__ApiKey` | URL Meilisearch и ключ доступа приложения |
| `Meili__IndexUid` | Имя индекса, по умолчанию `books`. Используйте отдельное имя для каждой коллекции. |

Для ручного Compose подключайте архивы и личные данные раздельно, например `/srv/books:/library:ro` и `./shelf:/data`. Указывайте пути внутри контейнера. Для полной работы личных полок используйте локальный INPX, опрос ZIP и `RemoveMissingArchives=true`. Смена источника из профиля дополнительно требует владельца и настроенного помощника на сервере.

### Индексация из командной строки

Для коллекции без автоматического исключения пропавших ZIP можно построить индекс без запуска сайта.

```bash
dotnet run --project MyHomeLib.Web -- index
dotnet run --project MyHomeLib.Web -- index --force
```

Вторая команда перестраивает индекс даже при неизменной коллекции. Код выхода `0` означает актуальный индекс, `1` — ошибку без рабочего индекса, `2` — ошибку чтения источника при наличии прежнего индекса.

При опросе с `RemoveMissingArchives=true` команда `index` заблокирована. INPX может ссылаться на архивы, которые давно удалены. Для такого каталога пересборку выполняет веб-сервер с `Library__ForceReindex=true`. Понадобится место под временный индекс.

## Другие варианты запуска

### BitTorrent

В этом режиме TorrServe получает INPX и фрагменты запрошенных архивов. Сервер загружает метаданные в Meilisearch. Клиент не может выбрать произвольную magnet-ссылку.

Корневые [docker-compose.yml](../docker-compose.yml) и [docker-compose.minimal.yml](../docker-compose.minimal.yml) относятся к этому режиму. В них указан образ исходного проекта `ghcr.io/alfeg/homelib-ui`. Минимальный файл не содержит стадии сборки. Чтобы запустить исходники форка, используйте основной файл с `--build` и отдельным окружением.

1. В отдельной копии проекта скопируйте [.env.example](../.env.example) в `.env`. Укажите `LIBRARY_MAGNET_URI`, `LIBRARY_TITLE` и собственный `MEILI_MASTER_KEY` длиной не менее 16 байт.
2. Проверьте соответствие ключей. В корневом файле Compose имя переменной приложения записано как `Meili__MasterKey`. [Клиент](../MyHomeLib.Web/Models/MeiliConfig.cs) читает `Meili__ApiKey`. Перед запуском с ключом замените имя переменной **у сервиса myhomelib** на `Meili__ApiKey`, сохранив значение из `MEILI_MASTER_KEY`. У сервиса Meilisearch оставьте `MEILI_MASTER_KEY`.
3. Проверьте публикацию портов. Основной Compose открывает сайт на порту 5080, Meilisearch на 7701 и TorrServe на автоматически выбранном порту хоста (внутри контейнера — 8090). Если поиск и TorrServe нужны только приложению, уберите секции `ports` у сервисов `meilisearch` и `torrserve`. Контейнеры смогут обращаться друг к другу по внутренней сети Compose.
4. Выполните `docker compose up -d --build`. Проверьте `/api/status`.

| Параметр | Значение по умолчанию |
| --- | --- |
| `Torrent__TorrServeUrl` | В Compose — `http://torrserve:8090`. При локальном запуске проверьте [appsettings.json](../MyHomeLib.Web/appsettings.json). |
| `Torrent__MaxConcurrentDownloads` | 2 одновременных обращения |
| `Torrent__MaxQueuedDownloads` | 40 ожидающих запросов |
| `Torrent__QueueTimeoutSeconds` | 180 секунд ожидания |
| `Torrent__FileListCacheMinutes` | 10 минут. Значение 0 отключает кеш списка файлов. |
| `Torrent__DownloadBurstPerClient` | Запас в 30 скачиваний на IP. Значение 0 отключает этот лимит. |
| `Torrent__DownloadsPerMinutePerClient` | Восстановление запаса со скоростью 10 запросов в минуту |

### Отдельная HTML-версия

Из `MyHomeLib.Ui` запустите `npm run build-standalone`. Сборка запишет [docs/index.html](index.html). Такой клиент скачивает INPX с совместимого API, строит индекс в браузере и хранит его в IndexedDB. Для получения файлов книг по-прежнему нужен сервер.

Адрес API по умолчанию задан в [конфигурации сборки](../MyHomeLib.Ui/vite.config.standalone.ts) и ведёт на внешний сервер исходного проекта. Его можно изменить в настройках подключения клиента. Для личных полок, серверного поиска и администрирования открывайте сайт своей установки.
