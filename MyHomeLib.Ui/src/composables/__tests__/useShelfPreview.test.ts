import { afterEach, expect, it, vi } from "vitest"

import { effectScope, nextTick, reactive } from "vue"

import { apiClient } from "../../services/apiClient"
import type { Shelf } from "../useShelf"
import { useShelfPreview } from "../useShelfPreview"

function setup() {
    const shelf = reactive<Pick<Shelf, "profile">>({
        profile: {
            id: "reader",
            index: { ready: true, checked: 4, total: 4, skipped: 0 },
            marks: ["a", "b", "c", "d"].map((uid) => ({
                uid,
                status: "reading",
                favorite: true,
                shelves: [],
                stars: 0,
            })),
        },
    })
    const search = vi.spyOn(apiClient, "search").mockImplementation(async (params) => {
        const page = Number(params.get("page"))
        return {
            page,
            total: 4,
            totalPages: 2,
            books: page === 1 ? [{ uid: "a" }, { uid: "b" }, { uid: "c" }] : [{ uid: "d" }],
        }
    })
    const scope = effectScope()
    const reading = scope.run(() => useShelfPreview(shelf, "reading"))!
    const favorites = scope.run(() => useShelfPreview(shelf, "favorites"))!
    return { shelf, search, reading, favorites, scope }
}

afterEach(() => vi.restoreAllMocks())

it("pages only the requested shelf and returns to the last available page after a removal", async () => {
    const { shelf, search, reading, favorites, scope } = setup()
    try {
        await reading.load(2)
        expect(search.mock.calls.at(-1)?.[0].toString()).toBe("shelf=reading&size=3&page=2")
        expect(search.mock.calls.at(-1)?.[3]).toBe("reader")
        expect(reading.preview.value?.books[0]?.uid).toBe("d")
        expect(favorites.preview.value?.page).toBe(1)
        search.mockResolvedValueOnce({ page: 2, total: 3, totalPages: 1, books: [] })
        shelf.profile!.marks![3]!.status = "want"
        await nextTick()
        await vi.waitFor(() => expect(reading.preview.value?.page).toBe(1))
        expect(search.mock.calls.slice(-2).map(([p]) => p.get("page"))).toEqual(["2", "1"])
        expect(reading.loading.value).toBe(false)
    } finally {
        scope.stop()
    }
})

it("keeps the previous page after a failure and discards a late retry on logout", async () => {
    const { shelf, search, reading, scope } = setup()
    try {
        await nextTick()
        search.mockRejectedValueOnce(new Error("offline"))
        await reading.load(2)
        expect(reading.failedPage.value).toBe(2)
        expect(reading.preview.value?.page).toBe(1)
        let reply!: (result: unknown) => void
        search.mockImplementationOnce(
            () =>
                new Promise((resolve) => {
                    reply = resolve
                }),
        )
        const pending = reading.load(2)
        shelf.profile = undefined
        await nextTick()
        expect(search.mock.calls.at(-1)?.[1].aborted).toBe(true)
        reply({ page: 2, total: 4, totalPages: 2, books: [{ uid: "private" }] })
        await pending
        expect(reading.preview.value?.books).toEqual([])
        expect(reading.failedPage.value).toBeUndefined()
    } finally {
        scope.stop()
    }
})
