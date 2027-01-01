import { afterEach, beforeEach, expect, it, vi } from "vitest"

import { effectScope, nextTick } from "vue"

import { useServerLibrary } from "../useServerLibrary"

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
