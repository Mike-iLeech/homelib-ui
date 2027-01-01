import { onScopeDispose, ref, watch } from "vue"

import { apiClient } from "../services/apiClient"
import type { Book } from "./useServerLibrary"
import type { Shelf } from "./useShelf"

type Preview = { books: Book[]; total: number; page: number; totalPages: number }
export type ShelfSection = "reading" | "favorites" | "want"

export function useShelfPreview(shelf: Pick<Shelf, "profile">, section: ShelfSection) {
    const preview = ref<Preview>()
    const failedPage = ref<number>()
    const loading = ref(false)
    let request: AbortController | undefined
    onScopeDispose(() => request?.abort())

    async function load(page: number): Promise<void> {
        const id = shelf.profile?.id
        if (!id || !shelf.profile?.index.ready) return
        request?.abort()
        request = new AbortController()
        const { signal } = request
        loading.value = true
        failedPage.value = undefined
        try {
            const params = new URLSearchParams({ shelf: section, size: "3", page: String(page) })
            const result: Preview = await apiClient.search(params, signal, true, id)
            if (signal.aborted) return
            // Removing the last book on a page can shrink the shelf.
            if (page > 1 && page > result.totalPages && result.total) return load(result.totalPages)
            preview.value = result
        } catch {
            if (!signal.aborted) failedPage.value = page
        } finally {
            if (!signal.aborted) loading.value = false
        }
    }

    watch(
        [
            () => shelf.profile?.id,
            () => shelf.profile?.index.ready,
            () =>
                shelf.profile?.marks
                    ?.filter((m) => (section === "favorites" ? m.favorite : m.status === section))
                    .map((m) => m.uid)
                    .join(","),
        ],
        ([id, ready, marked], [previousId]) => {
            request?.abort()
            const page = id === previousId ? preview.value?.page : 1
            preview.value = undefined
            failedPage.value = undefined
            loading.value = false
            if (!id || !marked) {
                preview.value = { books: [], total: 0, page: 1, totalPages: 0 }
            } else if (ready) void load(page ?? 1)
        },
        { immediate: true },
    )
    return { preview, loading, failedPage, load }
}
