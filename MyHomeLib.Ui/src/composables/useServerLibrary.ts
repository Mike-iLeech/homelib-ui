import { computed, nextTick, onScopeDispose, reactive, ref, watch } from "vue"

import { apiClient, saveBlob, type DownloadFormat, EpubError } from "../services/apiClient"
import { loadGenreLabels } from "../services/genreLabelsService"
import { localeRef, translate as t } from "../services/i18n"
import { type CatalogView, filterKey, parseView, queryOf, useCatalogHistory } from "./catalogHistory"

export type BookFilter = { field: "author" | "series" | "genre" | "lang"; value: string; exclude?: boolean }
const languageToken = /(?:^|\s)lang:([\w-]+)(?=\s|$)/i

export type Book = {
    title: string
    authors: string
    size: number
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

export function splitSearchTerm(input: string) {
    // Bare language codes can be title words, e.g. "It".
    return { text: input.replace(languageToken, "").trim(), lang: input.match(languageToken)?.[1]?.toLowerCase() }
}

function applyTerm(params: URLSearchParams, input: string) {
    const { text, lang } = splitSearchTerm(input)
    if (lang) params.set("lang", lang)
    if (text) params.set("q", text)
}

export async function randomBook(term: string, signal: AbortSignal): Promise<Book | undefined> {
    const params = new URLSearchParams("catalog=true&size=1&page=1")
    applyTerm(params, term)
    // The catalog can change while home is open, and the engine caps reachable pages.
    const first: Page = await apiClient.search(params, signal)
    if (!first.books.length) return
    const page = 1 + Math.floor(Math.random() * first.totalPages)
    if (page === 1) return first.books[0]
    params.set("page", String(page))
    const result: Page = await apiClient.search(params, signal)
    return result.books[0] ?? first.books[0]
}

export function useServerLibrary(home = false) {
    const status = ref<Awaited<ReturnType<typeof apiClient.status>> | null>(null)
    const page = ref<Page | null>(null)
    const searchTerm = ref("")
    const exact = ref<BookFilter[]>([])
    const excludeMode = ref(false)
    const hasExcludedGenres = computed(() => exact.value.some((f) => f.field === "genre" && f.exclude))
    const extra = ref<Record<string, string>>({})
    const owner = ref("")
    const catalogVersion = ref("books")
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
    let pendingPage: number | undefined
    let timer: ReturnType<typeof setTimeout>

    const totalBooks = computed(() => status.value?.totalBooks ?? 0)
    const metadata = computed(() => ({
        title: status.value?.collectionTitle ?? "",
        description: status.value?.collectionTitle ?? "",
        totalBooks: totalBooks.value,
    }))
    const isReady = computed(() => (home ? !!status.value?.ready && !status.value.error : page.value !== null))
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
        async (_, previous) => {
            if (previous && extra.value.order?.endsWith("genres") && status.value?.ready)
                void load(pendingPage ?? currentPage.value, false, true)
            labels.value = await loadGenreLabels()
        },
        { immediate: true },
    )
    const label = (code: string) => (code === "__no_genre__" ? t("genres.noGenre") : (labels.value.get(code) ?? code))
    const activeFilters = computed<BookFilter[]>(() => [
        ...exact.value,
        ...selectedGenres.value.map((value) => ({ field: "genre" as const, value })),
    ])
    const genreFacets = computed(() =>
        Object.entries(genreCounts.value)
            .map(([genre, count]) => ({ genre, count, label: label(genre) }))
            .sort((a, b) => b.count - a.count || a.label.localeCompare(b.label, localeRef.value)),
    )

    function cancel() {
        pendingPage = undefined
        clearTimeout(timer)
        request?.abort()
    }
    onScopeDispose(cancel)

    function view(number: number): CatalogView {
        return {
            page: number,
            extra: { ...extra.value },
            term: searchTerm.value,
            exact: exact.value.map((filter) => ({ ...filter })),
            genres: [...selectedGenres.value],
            from: selectedYearFrom.value,
            to: selectedYearTo.value,
        }
    }

    let restoringForm = false
    let editing = false
    const navigation = home || typeof window === "undefined" ? null : useCatalogHistory(view(1), restore)

    function restore(saved: CatalogView) {
        excludeMode.value = false
        editing = false
        restoringForm = true
        extra.value = { ...saved.extra }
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

            if (home) return
            const params = new URLSearchParams({ catalog: "true", page: String(number) })
            for (const filter of exact.value) params.append(filterKey(filter), filter.value)
            for (const [k, v] of Object.entries(extra.value)) if (v) params.set(k, v)
            const extended = exact.value.some((f) => f.exclude) || Object.values(extra.value).some(Boolean)
            if (extra.value.order?.endsWith("genres")) params.set("locale", localeRef.value)
            const fetchPage = (p: URLSearchParams) =>
                apiClient.search(p, signal, extended, extra.value.shelf ? owner.value : "")
            applyTerm(params, searchTerm.value)
            for (const code of selectedGenres.value) params.append("genre", code)
            if (selectedYearFrom.value) params.set("yearFrom", String(selectedYearFrom.value))
            if (selectedYearTo.value) params.set("yearTo", String(selectedYearTo.value))

            const result: Page = await fetchPage(params)
            if (signal.aborted) return
            // A saved page can disappear when a shelf shrinks or a ZIP is withdrawn.
            const last = Math.max(1, result.totalPages)
            if (number > last) {
                navigation?.visit(view(last), true)
                return load(last, checkStatus, true)
            }
            // Only page one includes all selectable genres, including untagged books.
            if (restoring && number > 1) {
                params.set("page", "1")
                params.set("size", "1")
                const facets: Page = await fetchPage(params)
                if (signal.aborted) return
                genreCounts.value = facets.genreCounts
            } else if (number === 1 || restoring) {
                genreCounts.value = result.genreCounts
            }
            if (checkStatus || (!availableYearRange.value && restoring)) {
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
        } catch (reason) {
            if (!signal.aborted) {
                const code = reason instanceof Error && "status" in reason ? reason.status : undefined
                if (code === 401 || code === 503) pendingPage = number
                if (code === 503 && status.value?.ready) timer = setTimeout(() => load(number, false, true), 5000)
                if (!page.value && status.value?.ready && restoring) {
                    page.value = {
                        books: [],
                        page: 1,
                        total: 0,
                        pageSize: 30,
                        totalPages: 0,
                        genreCounts: {},
                        yearCounts: {},
                    }
                }
                if ((number === 1 || restoring) && page.value) {
                    page.value = { ...page.value, books: [], page: 1, total: 0, totalPages: 0 }
                }
                error.value = extra.value.shelf && !owner.value ? t("search.loginRequired") : t("error.serverSearch")
            }
        } finally {
            if (!signal.aborted) isLoading.value = false
        }
    }

    function bootstrap() {
        if (navigation?.initial) return restore(navigation.initial)
        return load(1, true)
    }

    watch([searchTerm, selectedGenres, selectedYearFrom, selectedYearTo, exact, extra], (next, prev) => {
        if (restoringForm) {
            restoringForm = false
            return
        }
        cancel()
        isLoading.value = true
        const typing = next[0] !== prev[0] && next[0] !== ""
        const lang = typing && splitSearchTerm(next[0]).lang
        if (lang) {
            const keep = exact.value.filter((f) => f.field !== "lang" || (f.exclude && f.value.toLowerCase() !== lang))
            if (keep.length !== exact.value.length) {
                exact.value = keep
                return
            }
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
        const key = code.toLowerCase()
        const remaining = selected.filter((g) => g.toLowerCase() !== key)
        if (remaining.length !== selected.length) {
            selectedGenres.value = remaining
            return
        }
        exact.value = exact.value.filter((f) => !(f.exclude && f.field === "genre" && f.value.toLowerCase() === key))
        selectedGenres.value = [...selected, code]
    }

    function clearYearFilter() {
        selectedYearFrom.value = selectedYearTo.value = null
    }

    function browse(filter?: BookFilter, additive = false) {
        if (!additive) {
            excludeMode.value = false
            searchTerm.value = ""
            clearYearFilter()
            selectedGenres.value = []
            exact.value = []
            extra.value = {}
        }
        if (!filter) return true
        const { field, value } = filter
        const previous = activeFilters.value.find(
            (f) => f.field === field && f.value.toLowerCase() === value.toLowerCase(),
        )
        if (previous && !!previous.exclude === !!filter.exclude) return false
        editing = false
        if (previous) removeFilter(previous)
        if (field === "lang" && previous?.exclude && !filter.exclude)
            searchTerm.value = splitSearchTerm(searchTerm.value).text
        if (filter.exclude) {
            if (field === "lang")
                searchTerm.value = searchTerm.value
                    .replace(languageToken, (s, c) => (c.toLowerCase() === value.toLowerCase() ? "" : s))
                    .trim()
            exact.value = [...exact.value, filter]
            return true
        }
        if (field === "lang" && languageToken.test(searchTerm.value)) return false
        if (field === "genre") {
            selectedGenres.value = [...selectedGenres.value, value]
        } else {
            // A book has one series and language, but may have several coauthors.
            const keep = exact.value.filter((f) => f.exclude || field === "author" || f.field !== field)
            exact.value = [...keep, filter]
        }
        return true
    }

    function removeFilter(filter: BookFilter) {
        if (filter.field === "genre" && !filter.exclude) toggleGenreFilter(filter.value)
        else
            exact.value = exact.value.filter(
                (f) => f.field !== filter.field || f.value.toLowerCase() !== filter.value.toLowerCase(),
            )
    }

    async function downloadBook(book: Book, format: DownloadFormat = "fb2") {
        downloadingById[book.uid] = true
        error.value = ""
        try {
            const { blob, fileName } = await apiClient.downloadBook({
                uid: book.uid,
                format,
                owner: owner.value,
                catalog: catalogVersion.value,
            })
            saveBlob(blob, fileName || `${book.file}.${format === "epub" ? format : book.ext}`)
        } catch (e) {
            error.value = e instanceof EpubError ? e.message : t("error.downloadFailed")
        } finally {
            delete downloadingById[book.uid]
        }
    }

    return {
        bootstrap,
        owner,
        catalogVersion,
        extra,
        update: (values: Record<string, string>) => {
            extra.value = { ...extra.value, ...values }
        },
        query: () => queryOf(view(currentPage.value)),
        openQuery: (query: string) => {
            if (home) return window.location.assign("?" + (query || "catalog=1"))
            const saved = parseView(query)
            navigation?.visit(saved, false)
            return restore(saved)
        },
        reload: () => load(pendingPage ?? currentPage.value, false, true),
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
        excludeMode,
        hasExcludedGenres,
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
            exact.value = exact.value.filter((f) => f.field !== "genre")
            selectedGenres.value = []
        },
        formatBookGenres: (book: Book) => book.genres.map(label).join(", ") || t("genres.noGenre"),
        previousPage: () => goToPage(currentPage.value - 1),
        nextPage: () => goToPage(currentPage.value + 1),
        resetFilters: () => {
            const order = extra.value.order
            browse()
            if (order) extra.value = { order }
        },
        resetAll: () => (home ? window.location.assign(window.location.pathname) : browse()),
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
