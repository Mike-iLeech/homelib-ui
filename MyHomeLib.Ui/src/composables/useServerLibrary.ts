import { computed, nextTick, onScopeDispose, reactive, ref, watch } from "vue"

import { apiClient, saveBlob } from "../services/apiClient"
import { loadGenreLabels } from "../services/genreLabelsService"
import { localeRef, translate as t } from "../services/i18n"
import { type CatalogView, useCatalogHistory } from "./catalogHistory"

export type BookFilter = { field: "author" | "series" | "genre" | "lang"; value: string }
const languageToken = /(?:^|\s)lang:([\w-]+)(?=\s|$)/i

type Book = {
    uid: string
    authorList: string[]
    series: string
    seriesNo: string
    lang: string
    genres: string[]
    archive: string
    added: string
    file: string
    ext: string
}

type Page = {
    books: Book[]
    page: number
    pageSize: number
    total: number
    totalPages: number
    genreCounts: Record<string, number>
    yearCounts: Record<string, number>
}

export function useServerLibrary() {
    const status = ref<Awaited<ReturnType<typeof apiClient.status>> | null>(null)
    const page = ref<Page | null>(null)
    const searchTerm = ref("")
    const exact = ref<BookFilter[]>([])
    const selectedGenres = ref<string[]>([])
    const selectedYearFrom = ref<number | null>(null)
    const selectedYearTo = ref<number | null>(null)
    const availableYearRange = ref<{ min: number; max: number } | null>(null)
    const genreCounts = ref<Record<string, number>>({})
    const labels = ref(new Map<string, string>())
    const downloadingById = reactive<Record<string, boolean>>({})
    const error = ref("")
    const isLoading = ref(false)
    let request: AbortController | undefined
    let timer: ReturnType<typeof setTimeout>

    const totalBooks = computed(() => status.value?.totalBooks ?? 0)
    const metadata = computed(() => ({
        title: status.value?.collectionTitle ?? "",
        description: status.value?.collectionTitle ?? "",
        totalBooks: totalBooks.value,
    }))
    const isReady = computed(() => page.value !== null)
    const currentPage = computed(() => page.value?.page ?? 1)
    const totalPages = computed(() => Math.max(1, page.value?.totalPages ?? 1))
    const filteredBooks = computed(() =>
        (page.value?.books ?? []).map((book) => ({
            ...book,
            id: book.uid,
            archiveFile: book.archive,
            date: book.added,
        })),
    )
    const visibleRange = computed(() => {
        if (!page.value?.books.length) return { start: 0, end: 0 }
        const start = (page.value.page - 1) * page.value.pageSize + 1
        return { start, end: start + page.value.books.length - 1 }
    })

    watch(
        localeRef,
        async () => {
            labels.value = await loadGenreLabels()
        },
        { immediate: true },
    )
    const label = (code: string) => (code === "__no_genre__" ? t("genres.noGenre") : (labels.value.get(code) ?? code))
    const activeFilters = computed(() => [
        ...exact.value,
        ...selectedGenres.value.map((value) => ({ field: "genre" as const, value })),
    ])
    const genreFacets = computed(() =>
        Object.entries(genreCounts.value)
            .map(([genre, count]) => ({ genre, count, label: label(genre) }))
            .sort((a, b) => b.count - a.count || a.label.localeCompare(b.label, localeRef.value)),
    )

    function cancel() {
        clearTimeout(timer)
        request?.abort()
    }
    onScopeDispose(cancel)

    function view(number: number): CatalogView {
        return {
            page: number,
            term: searchTerm.value,
            exact: exact.value.map((filter) => ({ ...filter })),
            genres: [...selectedGenres.value],
            from: selectedYearFrom.value,
            to: selectedYearTo.value,
        }
    }

    let restoringForm = false
    let editing = false
    const navigation = typeof window === "undefined" ? null : useCatalogHistory(view(1), restore)

    function restore(saved: CatalogView) {
        editing = false
        restoringForm = true
        searchTerm.value = saved.term
        selectedGenres.value = [...saved.genres]
        selectedYearFrom.value = saved.from
        selectedYearTo.value = saved.to
        exact.value = Array.isArray(saved.exact) ? saved.exact : saved.exact ? [saved.exact] : []
        return load(saved.page, !isReady.value, true)
    }

    async function load(number = 1, checkStatus = false, restoring = false) {
        cancel()
        request = new AbortController()
        const { signal } = request
        isLoading.value = true
        error.value = ""
        try {
            if (checkStatus) {
                const snapshot = await apiClient.status(signal)
                if (signal.aborted) return
                status.value = snapshot
                if (snapshot.error || snapshot.phase === "Failed") throw new Error(snapshot.phase)
                if (!snapshot.ready) {
                    timer = setTimeout(() => load(number, true, restoring), 3000)
                    return
                }
            }

            const params = new URLSearchParams({ catalog: "true", page: String(number) })
            for (const filter of exact.value) params.append(filter.field, filter.value)
            // Bare language codes can be title words, e.g. "It".
            const term = searchTerm.value
                .replace(languageToken, (_, code: string) => {
                    params.set("lang", code.toLowerCase())
                    return ""
                })
                .trim()
            if (term) params.set("q", term)
            for (const code of selectedGenres.value) params.append("genre", code)
            if (selectedYearFrom.value) params.set("yearFrom", String(selectedYearFrom.value))
            if (selectedYearTo.value) params.set("yearTo", String(selectedYearTo.value))

            const result: Page = await apiClient.search(params, signal)
            if (signal.aborted) return
            // Only page one includes all selectable genres, including untagged books.
            if (restoring && number > 1) {
                params.set("page", "1")
                params.set("size", "1")
                const facets: Page = await apiClient.search(params, signal)
                if (signal.aborted) return
                genreCounts.value = facets.genreCounts
            } else if (number === 1 || restoring) {
                genreCounts.value = result.genreCounts
            }
            if (checkStatus) {
                // A reload can start on a filtered page. Keep the range collection-wide.
                const bounds: Page = restoring
                    ? await apiClient.search(new URLSearchParams("catalog=true&page=1&size=1"), signal)
                    : result
                if (signal.aborted) return
                const years = Object.keys(bounds.yearCounts)
                    .map(Number)
                    .filter((y) => y > 1000)
                if (years.length) availableYearRange.value = { min: Math.min(...years), max: Math.max(...years) }
            }
            if (!restoring && !checkStatus && number !== currentPage.value) navigation?.visit(view(number), false)
            page.value = result
            if (restoring) {
                await nextTick()
                if (!signal.aborted) navigation?.restoreScroll()
            }
        } catch {
            if (!signal.aborted) {
                if ((number === 1 || restoring) && page.value) {
                    page.value = { ...page.value, books: [], page: 1, total: 0, totalPages: 0 }
                }
                error.value = t("error.serverSearch")
            }
        } finally {
            if (!signal.aborted) isLoading.value = false
        }
    }

    function bootstrap() {
        if (navigation?.initial) return restore(navigation.initial)
        return load(1, true)
    }

    watch([searchTerm, selectedGenres, selectedYearFrom, selectedYearTo, exact], (next, prev) => {
        if (restoringForm) {
            restoringForm = false
            return
        }
        cancel()
        isLoading.value = true
        const typing = next[0] !== prev[0] && next[0] !== ""
        if (typing && languageToken.test(next[0]) && exact.value.some((f) => f.field === "lang")) {
            exact.value = exact.value.filter((f) => f.field !== "lang")
            return
        }
        function search() {
            navigation?.visit(view(1), typing && editing)
            editing = typing
            return load()
        }
        if (typing) timer = setTimeout(search, 220)
        else void search()
    })

    function goToPage(number: number) {
        editing = false
        if (!isLoading.value && isReady.value && number >= 1 && number <= totalPages.value) return load(number)
    }

    function toggleGenreFilter(code: string) {
        const selected = selectedGenres.value
        selectedGenres.value = selected.includes(code) ? selected.filter((g) => g !== code) : [...selected, code]
    }

    function clearYearFilter() {
        selectedYearFrom.value = selectedYearTo.value = null
    }

    function browse(filter?: BookFilter, additive = false) {
        if (!additive) {
            searchTerm.value = ""
            clearYearFilter()
            selectedGenres.value = []
            exact.value = []
        }
        if (!filter) return true
        const { field, value } = filter
        if (activeFilters.value.some((f) => f.field === field && f.value === value)) return false
        if (field === "lang" && languageToken.test(searchTerm.value)) return false
        if (field === "genre") {
            selectedGenres.value = [...selectedGenres.value, value]
        } else {
            // A book has one series and language, but may have several coauthors.
            const keep = exact.value.filter((f) => field === "author" || f.field !== field)
            exact.value = [...keep, filter]
        }
        return true
    }

    function removeFilter(filter: BookFilter) {
        if (filter.field === "genre") toggleGenreFilter(filter.value)
        else exact.value = exact.value.filter((f) => f.field !== filter.field || f.value !== filter.value)
    }

    async function downloadBook(book: Book) {
        downloadingById[book.uid] = true
        error.value = ""
        try {
            const { blob, fileName } = await apiClient.downloadBook({ uid: book.uid })
            saveBlob(blob, fileName || `${book.file}.${book.ext}`)
        } catch {
            error.value = t("error.downloadFailed")
        } finally {
            delete downloadingById[book.uid]
        }
    }

    return {
        bootstrap,
        isReady,
        isLoading,
        error,
        metadata,
        totalBooks,
        selectedYearFrom,
        selectedYearTo,
        availableYearRange,
        clearYearFilter,
        selectedGenres,
        genreFacets,
        toggleGenreFilter,
        searchTerm,
        beginSearch: () => {
            editing = false
        },
        browse,
        activeFilters,
        removeFilter,
        genreLabel: label,
        filteredBooks,
        currentPage,
        totalPages,
        visibleRange,
        downloadBook,
        downloadingById,
        totalFilteredBooks: computed(() => page.value?.total ?? 0),
        clearGenreFilters: () => {
            selectedGenres.value = []
        },
        formatBookGenres: (book: Book) => book.genres.map(label).join(", ") || t("genres.noGenre"),
        previousPage: () => goToPage(currentPage.value - 1),
        nextPage: () => goToPage(currentPage.value + 1),
        resetAll: () => browse(),
        magnetHash: computed(() => status.value?.collectionVersion || "—"),
        magnetUri: "/api/status",
        hasCache: false,
        lastUpdatedAt: computed(() => status.value?.indexedAt ?? ""),
        isReindexing: false,
        progressLabel: computed(() => (status.value && !status.value.ready ? t("status.serverIndex") : "")),
        indexProgress: computed(() => ({
            phase: isReady.value ? "ready" : "server",
            processed: 0,
            total: totalBooks.value,
            percent: status.value?.percent ?? 0,
        })),
    }
}
