import { afterEach, beforeEach, expect, it, vi } from "vitest"

import { effectScope, nextTick, reactive } from "vue"

import { getCurrentLocale, setLocale } from "../../services/i18n"
import { parseView } from "../catalogHistory"
import { type Book, randomBook, useServerLibrary } from "../useServerLibrary"
import { useLuckyBook, useShelf } from "../useShelf"

const page = {
    page: 1,
    totalPages: 4,
    pageSize: 30,
    total: 100,
    books: [{ uid: "first", archive: "books.zip", added: "2025-01-01", genres: ["sf"] }],
    genreCounts: { sf: 2 },
    yearCounts: { 2008: 1, 2025: 1 },
    langCounts: { ru: 1, it: 1 },
}

const request = vi.fn()
let scope: ReturnType<typeof effectScope>
let state: ReturnType<typeof useServerLibrary>

beforeEach(() => {
    vi.useFakeTimers()
    vi.stubGlobal("fetch", request.mockReset())
    scope = effectScope()
    state = scope.run(useServerLibrary)!
})

afterEach(() => {
    scope.stop()
    vi.unstubAllGlobals()
    vi.useRealTimers()
})

it("keeps unavailable collections and sends the current catalog on downloads", async () => {
    vi.stubGlobal("document", { addEventListener: vi.fn(), removeEventListener: vi.fn() })
    vi.stubGlobal("localStorage", { getItem: vi.fn() })
    const shelf = scope.run(() => useShelf(state))!
    request.mockResolvedValueOnce(
        Response.json({
            id: "reader",
            index: { ready: true, catalog: "books_switch_1" },
            marks: [{ uid: "first", shelves: ["Active"] }],
            collectionCounts: { Active: 1, Offline: 0 },
        }),
    )
    await shelf.refresh()
    expect(shelf.lists).toEqual(["Active", "Offline"])
    request.mockResolvedValue(new Response(null, { status: 503 }))
    await state.downloadBook(page.books[0] as Book)
    shelf.select(["first"])
    await shelf.bundle()
    expect(request.mock.calls[1][0]).toBe("/download/first")
    expect(JSON.parse(request.mock.calls[2][1].body).format).toBe("fb2")
    await state.downloadBook(page.books[0] as Book, "epub")
    await shelf.bundle("Series", 1, "epub")
    expect(request.mock.calls[3][0]).toBe("/download/first.epub")
    expect(JSON.parse(request.mock.calls[4][1].body)).toMatchObject({ series: "Series", format: "epub" })
    for (const call of [1, 2, 3, 4]) expect(request.mock.calls[call][1].headers["X-Catalog"]).toBe("books_switch_1")
})

it("loads only status on home and opens editions as a catalog link", async () => {
    const assign = vi.fn()
    vi.stubGlobal("window", { location: { assign } })
    const home = scope.run(() => useServerLibrary(true))!
    request.mockResolvedValueOnce(Response.json({ ready: true, totalBooks: 20 }))
    await home.bootstrap()
    expect(home.isReady.value).toBe(true)
    await home.openQuery("work=abc")
    expect(assign).toHaveBeenCalledWith("?work=abc")
    expect(request).toHaveBeenCalledTimes(1)
})

it("chooses a single random book within the requested language and search", async () => {
    const signal = new AbortController().signal
    request
        .mockResolvedValueOnce(Response.json({ ...page, total: 3, totalPages: 3 }))
        .mockResolvedValueOnce(Response.json({ ...page, books: [{ uid: "last" }] }))
    const rng = vi.spyOn(Math, "random").mockReturnValue(0.999)
    try {
        expect((await randomBook("It lang:EN", signal))?.uid).toBe("last")
        expect(request.mock.calls[1][0]).toContain("size=1&page=3&lang=en&q=It")
    } finally {
        rng.mockRestore()
    }
    request.mockResolvedValueOnce(Response.json({ total: 0, books: [] }))
    expect(await randomBook("missing", signal)).toBeUndefined()
    expect(request).toHaveBeenCalledTimes(3)
})

it.each(["card", "account"])("discards a late lucky response after opening %s", async (action) => {
    const shelf = reactive({ card: undefined as Book | undefined, account: false, showCard: vi.fn() })
    const chooser = scope.run(() => useLuckyBook(shelf))!
    let reply!: (response: Response) => void
    request.mockImplementationOnce(
        () =>
            new Promise((resolve) => {
                reply = resolve
            }),
    )
    const pending = chooser.lucky()
    if (action === "card") shelf.card = { uid: "chosen" } as Book
    else shelf.account = true
    await nextTick()
    expect(request.mock.calls[0][1].signal.aborted).toBe(true)
    shelf.card = undefined
    shelf.account = false
    reply(Response.json({ ...page, totalPages: 1 }))
    await pending
    expect(shelf.showCard).not.toHaveBeenCalled()
    expect(chooser.message.value).toBe("")
    expect(chooser.busy.value).toBe(false)
})

it("uses the current reachable pages even without a search term", async () => {
    request.mockResolvedValueOnce(Response.json({ ...page, totalPages: 1 }))
    expect((await randomBook("", new AbortController().signal))?.uid).toBe("first")
    expect(request).toHaveBeenCalledTimes(1)
})

it("resets all filters, keeps the sort and preserves a reloadable empty catalog", async () => {
    const history = { replaceState: vi.fn(), pushState: vi.fn(), scrollRestoration: "auto" }
    vi.stubGlobal(
        "window",
        Object.assign(new EventTarget(), {
            history,
            location: { search: "?q=It&lang=ru&yearFrom=2008&genre=sf&notAuthor=Ivan&shelf=want&unique=1&order=title" },
        }),
    )
    vi.stubGlobal("document", { querySelector: () => null })
    state = scope.run(useServerLibrary)!
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockImplementation(() => Promise.resolve(Response.json(page)))
    await state.bootstrap()
    state.resetFilters()
    await nextTick()
    expect(state.query()).toBe("order=title")
    state.resetAll()
    await nextTick()
    expect(history.pushState.mock.calls.at(-1)?.[2]).toBe("/?catalog=1")
})

it.each([
    ["author", "Лев Толстой"],
    ["series", "O'Neil & друзья #1 + 2"],
    ["genre", "sf_social"],
    ["genre", "__no_genre__"],
    ["lang", "ru"],
] as const)("opens a new tab directly on the linked %s", async (field, value) => {
    const history = { replaceState: vi.fn(), pushState: vi.fn(), scrollRestoration: "auto" }
    const location = { search: "?" + new URLSearchParams({ [field]: value }) }
    vi.stubGlobal("window", Object.assign(new EventTarget(), { history, location }))
    state = scope.run(useServerLibrary)!
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockImplementation(() => Promise.resolve(Response.json(page)))
    await state.bootstrap()
    const params = new URL(request.mock.calls[1][0], "http://localhost").searchParams
    expect(Object.fromEntries(params)).toEqual({ catalog: "true", page: "1", [field]: value })
    expect(state.activeFilters.value).toEqual([{ field, value }])
    expect(history.replaceState.mock.calls[0][0].catalog.view).toMatchObject({
        exact: field === "genre" ? [] : [{ field, value }],
        genres: field === "genre" ? [value] : [],
    })
    expect(history.pushState).not.toHaveBeenCalled()
})

it("restores the filtered page and all scroll offsets, including after branching and rapid Back", async () => {
    const entries: unknown[] = []
    let index = 0
    const history = {
        scrollRestoration: "auto",
        get state() {
            return structuredClone(entries[index])
        },
        replaceState(value: unknown) {
            entries[index] = structuredClone(value)
        },
        pushState(value: unknown) {
            entries.splice(++index, entries.length, structuredClone(value))
        },
    }
    const win = Object.assign(new EventTarget(), {
        history,
        location: { search: "" },
        scrollX: 0,
        scrollY: 0,
        scrollTo: vi.fn(),
    })
    const table = { scrollLeft: 51, scrollTo: vi.fn() }
    const genres = { scrollTop: 77, scrollTo: vi.fn() }
    vi.stubGlobal("window", win)
    const sidebar = { scrollTop: 121, scrollTo: vi.fn() }
    vi.stubGlobal("document", {
        querySelector: (selector: string) =>
            selector.includes("table") ? table : selector.includes("sidebar") ? sidebar : genres,
    })
    state = scope.run(useServerLibrary)!
    request.mockResolvedValueOnce(Response.json({ ready: true })).mockImplementation((url: string) => {
        const params = new URL(url, "http://localhost").searchParams
        return Promise.resolve(Response.json({ ...page, page: Number(params.get("page")) }))
    })
    const flush = async (ms = 0) => {
        await nextTick()
        await vi.advanceTimersByTimeAsync(ms)
    }
    function move(delta: number) {
        index += delta
        win.dispatchEvent(Object.assign(new Event("popstate"), { state: history.state }))
    }

    await state.bootstrap()
    state.searchTerm.value = "Тол"
    await flush(220)
    state.searchTerm.value = "Толстой lang:ru"
    await flush(220)
    expect(index).toBe(1)
    state.toggleGenreFilter("sf")
    state.selectedYearFrom.value = 2008
    await flush()
    await state.nextPage()
    win.scrollY = 1234
    state.browse({ field: "author", value: "Лев Толстой" })
    await flush()
    win.scrollY = 321
    state.browse({ field: "series", value: "ПСС" })
    await flush()
    win.scrollY = 100
    const late = Promise.withResolvers<Response>()
    request.mockReturnValueOnce(late.promise)
    move(-1)
    move(-1)
    await flush()
    late.resolve(Response.json(page))
    await flush()
    expect(index).toBe(3)
    expect(state.currentPage.value).toBe(2)
    expect(state.selectedYearFrom.value).toBe(2008)
    expect(state.activeFilters.value).toEqual([{ field: "genre", value: "sf" }])
    expect(state.searchTerm.value).toBe("Толстой lang:ru")
    expect(win.scrollTo).toHaveBeenLastCalledWith(0, 1234)
    expect(table.scrollTo).toHaveBeenLastCalledWith(51, 0)
    expect(genres.scrollTo).toHaveBeenLastCalledWith(0, 77)
    expect(sidebar.scrollTo).toHaveBeenLastCalledWith(0, 121)
    win.scrollY = 1234
    move(1)
    await flush()
    expect(state.activeFilters.value).toEqual([{ field: "author", value: "Лев Толстой" }])
    expect(win.scrollTo).toHaveBeenLastCalledWith(0, 321)
    move(-1)
    await flush()
    win.scrollY = 456
    state.browse({ field: "lang", value: "fr" })
    await flush()
    move(-1)
    await flush()
    expect(win.scrollTo).toHaveBeenLastCalledWith(0, 456)
    scope.stop()
    expect(history.scrollRestoration).toBe("auto")
})

it("waits for the server and loads one page without a worker, INPX or IndexedDB", async () => {
    request
        .mockResolvedValueOnce(Response.json({ ready: false, percent: 40 }))
        .mockResolvedValueOnce(Response.json({ ready: true, totalBooks: 100 }))
        .mockResolvedValueOnce(Response.json(page))
    await state.bootstrap()
    expect(state.isReady.value).toBe(false)
    await vi.advanceTimersByTimeAsync(3000)
    expect(request.mock.calls.map(([url]) => url)).toEqual([
        "/api/status",
        "/api/status",
        "/api/search?catalog=true&page=1",
    ])
    expect(state.filteredBooks.value[0]).toMatchObject({ id: "first", date: "2025-01-01" })
    expect(state.availableYearRange.value).toEqual({ min: 2008, max: 2025 })
})

it("resets the page, combines filters and discards late results", async () => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true, totalBooks: 100 }))
        .mockResolvedValueOnce(Response.json(page))
        .mockResolvedValueOnce(Response.json({ ...page, page: 2 }))
    await state.bootstrap()
    await state.nextPage()
    expect(state.currentPage.value).toBe(2)
    const late = Promise.withResolvers<Response>()
    request.mockReturnValueOnce(late.promise).mockResolvedValueOnce(Response.json({ ...page, total: 2 }))
    state.searchTerm.value = "old"
    await nextTick()
    await state.nextPage()
    expect(request).toHaveBeenCalledTimes(3)
    await vi.advanceTimersByTimeAsync(220)
    await state.previousPage()
    expect(request).toHaveBeenCalledTimes(4)
    state.searchTerm.value = "new"
    state.toggleGenreFilter("sf")
    state.toggleGenreFilter("history")
    state.selectedYearFrom.value = 2020
    await nextTick()
    await vi.advanceTimersByTimeAsync(220)
    expect(request.mock.calls[3][1].signal.aborted).toBe(true)
    expect(request.mock.calls[4][0]).toBe("/api/search?catalog=true&page=1&q=new&genre=sf&genre=history&yearFrom=2020")
    late.resolve(Response.json(page))
    await vi.advanceTimersByTimeAsync(1)
    expect(state.currentPage.value).toBe(1)
    expect(state.totalFilteredBooks.value).toBe(2)
})

it.each([
    ["author", "Анна О'Нил"],
    ["series", "Мир & космос #1"],
    ["genre", "sf_social"],
    ["genre", "__no_genre__"],
    ["lang", "ru"],
] as const)("browses only the clicked %s from page one and keeps the filter when paging", async (field, value) => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockImplementation(() => Promise.resolve(Response.json(page)))
    await state.bootstrap()
    state.searchTerm.value = "old lang:en"
    state.toggleGenreFilter("history")
    state.selectedYearFrom.value = 2000
    state.selectedYearTo.value = 2025
    await nextTick()
    await vi.advanceTimersByTimeAsync(220)
    request.mockResolvedValueOnce(Response.json({ ...page, page: 2 }))
    await state.nextPage()
    expect(state.currentPage.value).toBe(2)
    const params = () => Object.fromEntries(new URL(request.mock.calls.at(-1)![0], "http://localhost").searchParams)
    state.browse({ field, value })
    await nextTick()
    await vi.advanceTimersByTimeAsync(0)
    expect(params()).toEqual({ catalog: "true", page: "1", [field]: value })
    expect(state.activeFilters.value).toEqual([{ field, value }])
    expect(state.selectedGenres.value).toEqual(field === "genre" ? [value] : [])
    await state.nextPage()
    expect(params()).toEqual({ catalog: "true", page: "2", [field]: value })
    state.removeFilter({ field, value })
    await nextTick()
    await vi.advanceTimersByTimeAsync(0)
    expect(params()).toEqual({ catalog: "true", page: "1" })
})

it("adds exact filters and genres without losing the query or years, then removes only the chosen chip", async () => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockImplementation(() => Promise.resolve(Response.json(page)))
    await state.bootstrap()
    state.searchTerm.value = "Мир"
    state.selectedYearFrom.value = 2008
    state.selectedYearTo.value = 2025
    state.toggleGenreFilter("sf")
    await nextTick()
    await vi.advanceTimersByTimeAsync(220)
    request.mockResolvedValueOnce(Response.json({ ...page, page: 2 }))
    await state.nextPage()
    const params = () => new URL(request.mock.calls.at(-1)![0], "http://localhost").searchParams
    const filters = [
        { field: "series", value: "Мир & космос" },
        { field: "author", value: "А. Первый" },
        { field: "author", value: "Б. Второй" },
        { field: "lang", value: "ru" },
        { field: "genre", value: "history" },
    ] as const
    for (const filter of filters) {
        expect(state.browse(filter, true)).toBe(true)
        await nextTick()
        await vi.advanceTimersByTimeAsync(0)
        expect(state.browse(filter, true)).toBe(false)
    }
    expect(params().getAll("author")).toEqual(["А. Первый", "Б. Второй"])
    expect(params().getAll("genre")).toEqual(["sf", "history"])
    expect(Object.fromEntries(params())).toMatchObject({
        page: "1",
        q: "Мир",
        series: "Мир & космос",
        lang: "ru",
        yearFrom: "2008",
        yearTo: "2025",
    })
    expect(state.activeFilters.value).toHaveLength(6)
    state.removeFilter(filters[1])
    await nextTick()
    await vi.advanceTimersByTimeAsync(0)
    await state.nextPage()
    expect(params().get("page")).toBe("2")
    expect(params().getAll("author")).toEqual(["Б. Второй"])
    expect(params().get("series")).toBe("Мир & космос")
    state.browse(filters[0])
    expect(state.activeFilters.value).toEqual([filters[0]])
    expect(state.searchTerm.value).toBe("")
    expect(state.selectedYearFrom.value).toBeNull()
})

it("inverts a selected filter, preserves other exclusions and resets genres independently", async () => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockImplementation(() => Promise.resolve(Response.json(page)))
    await state.bootstrap()
    state.searchTerm.value = "Мир lang:ru"
    state.selectedYearFrom.value = 2008
    state.update({ order: "title" })
    state.excludeMode.value = true
    state.toggleGenreFilter("sf")
    for (const [field, value] of [
        ["genre", "SF"],
        ["genre", "humor"],
        ["author", "А. Первый"],
        ["author", "Б. Второй"],
        ["series", "Мир"],
        ["lang", "ru"],
    ] as const)
        state.browse({ field, value, exclude: true }, true)
    await nextTick()
    await vi.advanceTimersByTimeAsync(220)
    const result = new URL(request.mock.calls.at(-1)![0], "http://localhost")
    expect(result.pathname).toBe("/api/shelf/search")
    expect(result.searchParams.getAll("notGenre")).toEqual(["SF", "humor"])
    expect(result.searchParams.getAll("notAuthor")).toEqual(["А. Первый", "Б. Второй"])
    expect(Object.fromEntries(result.searchParams)).toMatchObject({
        q: "Мир",
        yearFrom: "2008",
        order: "title",
        notSeries: "Мир",
        notLang: "ru",
    })
    expect(result.searchParams.has("lang")).toBe(false)
    expect(result.searchParams.has("genre")).toBe(false)
    expect(state.hasExcludedGenres.value).toBe(true)
    state.browse({ field: "genre", value: "sf" }, true)
    expect(state.selectedGenres.value).toEqual(["sf"])
    state.clearGenreFilters()
    expect(state.activeFilters.value.some((f) => f.field === "genre")).toBe(false)
    expect(state.activeFilters.value).toHaveLength(4)
    state.searchTerm.value = "Мир lang:RU"
    await nextTick()
    expect(state.query()).not.toContain("notLang")
    state.resetFilters()
    expect(state.excludeMode.value).toBe(false)
    expect(state.query()).toBe("order=title")
})

it("treats a book genre and its lowercase grouped facet as one selection", async () => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockImplementation(() => Promise.resolve(Response.json(page)))
    await state.bootstrap()
    state.browse({ field: "genre", value: "SF" })
    state.update({ unique: "1" })
    await nextTick()
    state.toggleGenreFilter("sf")
    expect(state.selectedGenres.value).toEqual([])
    state.toggleGenreFilter("sf")
    state.browse({ field: "genre", value: "SF", exclude: true }, true)
    expect(state.selectedGenres.value).toEqual([])
    expect(state.activeFilters.value).toEqual([{ field: "genre", value: "SF", exclude: true }])
    await state.openQuery("genre=SF&genre=sf&unique=1")
    state.browse({ field: "genre", value: "sf", exclude: true }, true)
    expect(state.query()).toBe("notGenre=sf&unique=1")
})

it("round-trips an ordered multi-filter link including exclusions and Unicode", async () => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockImplementation(() => Promise.resolve(Response.json(page)))
    await state.bootstrap()
    state.searchTerm.value = "Космос & Ёж"
    state.browse({ field: "author", value: "И. Петров" }, true)
    state.browse({ field: "genre", value: "sf" }, true)
    state.browse({ field: "genre", value: "romance", exclude: true }, true)
    state.update({ order: "-added", publisher: "Мир" })
    await nextTick()
    await vi.advanceTimersByTimeAsync(220)
    expect(parseView(state.query())).toMatchObject({
        term: "Космос & Ёж",
        genres: ["sf"],
        extra: { order: "-added", publisher: "Мир" },
        exact: [
            { field: "author", value: "И. Петров" },
            { field: "genre", value: "romance", exclude: true },
        ],
    })
    const url = new URL(request.mock.calls.at(-1)![0], "http://localhost")
    expect(url.pathname).toBe("/api/shelf/search")
    expect(url.searchParams.get("notGenre")).toBe("romance")
    state.toggleGenreFilter("romance")
    expect(state.activeFilters.value.filter((f) => f.value === "romance")).toEqual([
        { field: "genre", value: "romance" },
    ])
    state.resetAll()
    expect(state.extra.value).toEqual({})
})

it.each([401, 503])("resumes a bookmarked shelf on its original page after %i", async (code) => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockResolvedValueOnce(new Response(null, { status: code }))
        .mockImplementation((url: string) =>
            Promise.resolve(
                Response.json({ ...page, page: Number(new URL(url, "http://localhost").searchParams.get("page")) }),
            ),
        )
    await state.openQuery("shelf=favorites&order=title&page=2")
    expect(state.error.value).toBeTruthy()
    if (code === 401) {
        state.owner.value = "owner"
        await state.reload()
    } else await vi.advanceTimersByTimeAsync(5000)
    expect(state.error.value).toBe("")
    expect(state.currentPage.value).toBe(2)
    expect(state.availableYearRange.value).toEqual({ min: 2008, max: 2025 })
    expect(state.extra.value).toEqual({ shelf: "favorites", order: "title" })
})

it("clamps saved pages to the last available page and replaces the stale URL", async () => {
    const history = { replaceState: vi.fn(), pushState: vi.fn(), scrollRestoration: "auto" }
    vi.stubGlobal("window", Object.assign(new EventTarget(), { history, location: { search: "?page=3&order=title" } }))
    state = scope.run(useServerLibrary)!
    request.mockResolvedValueOnce(Response.json({ ready: true })).mockImplementation((url: string) =>
        Promise.resolve(
            Response.json({
                ...page,
                totalPages: 1,
                page: Number(new URL(url, "http://localhost").searchParams.get("page")),
            }),
        ),
    )
    await state.bootstrap()
    expect(state.currentPage.value).toBe(1)
    expect(history.replaceState.mock.calls.at(-1)?.[2]).toBe("/?order=title")
    expect(history.pushState).not.toHaveBeenCalled()
})

it.each(["ru", "en"] as const)("keeps the page when changing genre sorting locale from %s", async (initial) => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockImplementation((url: string) =>
            Promise.resolve(
                Response.json({ ...page, page: Number(new URL(url, "http://localhost").searchParams.get("page")) }),
            ),
        )
    const previous = getCurrentLocale()
    const next = initial === "ru" ? "en" : "ru"
    try {
        setLocale(initial)
        await state.openQuery("order=-genres&page=2")
        request.mockClear()
        setLocale(next)
        await nextTick()
        await vi.advanceTimersByTimeAsync(0)
        expect(request.mock.calls[0]?.[0]).toContain(`page=2&order=-genres&locale=${next}`)
    } finally {
        setLocale(previous)
    }
})

it("replaces a clicked language when a language is typed explicitly", async () => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockImplementation(() => Promise.resolve(Response.json(page)))
    await state.bootstrap()
    const author = { field: "author", value: "King" } as const
    state.browse(author)
    state.browse({ field: "lang", value: "ru" }, true)
    await nextTick()
    await vi.advanceTimersByTimeAsync(0)
    state.searchTerm.value = "It lang:en"
    await nextTick()
    await vi.advanceTimersByTimeAsync(220)
    expect(request.mock.calls.at(-1)![0]).toBe("/api/search?catalog=true&page=1&author=King&lang=en&q=It")
    expect(state.browse({ field: "lang", value: "en" }, true)).toBe(false)
    expect(state.activeFilters.value).toEqual([author])
    state.browse({ field: "series", value: "S" })
    state.resetAll()
    expect(state.activeFilters.value).toEqual([])
})

it("keeps the form usable after a failed query and sends the language separately", async () => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true, totalBooks: 100 }))
        .mockResolvedValueOnce(Response.json(page))
        .mockResolvedValueOnce(new Response(null, { status: 414 }))
        .mockResolvedValueOnce(Response.json({ ...page, yearCounts: { 2020: 1 } }))
    await state.bootstrap()
    state.searchTerm.value = "bad query"
    await nextTick()
    await vi.advanceTimersByTimeAsync(220)
    expect(state.isReady.value).toBe(true)
    expect(state.error.value).toBeTruthy()
    expect(state.filteredBooks.value).toEqual([])
    state.searchTerm.value = "Толстой lang:ru"
    await nextTick()
    await vi.advanceTimersByTimeAsync(220)
    const params = new URL(request.mock.calls[3][0], "http://localhost").searchParams
    expect(params.get("q")).toBe("Толстой")
    expect(params.get("lang")).toBe("ru")
    expect(state.availableYearRange.value).toEqual({ min: 2008, max: 2025 })
    expect(state.error.value).toBe("")
    expect(state.filteredBooks.value).toHaveLength(1)
})

it.each([
    ["King It", "King It", null],
    ["It", "It", null],
    ["lang:RU Толстой", "Толстой", "ru"],
    ["lang:it", null, "it"],
])("only treats explicit language filters as filters in %s", async (term, q, lang) => {
    request
        .mockResolvedValueOnce(Response.json({ ready: true }))
        .mockImplementation(() => Promise.resolve(Response.json(page)))
    await state.bootstrap()
    state.searchTerm.value = term!
    await nextTick()
    await vi.advanceTimersByTimeAsync(220)
    const params = new URL(request.mock.calls[2][0], "http://localhost").searchParams
    expect(params.get("q")).toBe(q)
    expect(params.get("lang")).toBe(lang)
})
