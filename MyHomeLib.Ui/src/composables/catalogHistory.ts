import { onScopeDispose } from "vue"

import type { BookFilter } from "./useServerLibrary"

export type CatalogView = {
    page: number
    term: string
    extra?: Record<string, string>
    // Older history entries hold a single filter or null.
    exact: BookFilter[] | BookFilter | null
    genres: string[]
    from: number | null
    to: number | null
}

function position() {
    return {
        x: window.scrollX,
        y: window.scrollY,
        table: document.querySelector("[data-catalog-table]")?.scrollLeft ?? 0,
        sidebar: document.querySelector("[data-catalog-sidebar]")?.scrollTop ?? 0,
        genres: document.querySelector("[data-catalog-genres]")?.scrollTop ?? 0,
    }
}

type Entry = {
    step: number
    view: CatalogView
    scroll?: ReturnType<typeof position>
}

const keys = ["order", "unique", "annotation", "publisher", "translator", "days", "work", "shelf"] as const
export const filterKey = (f: BookFilter) => (f.exclude ? "not" + f.field[0]!.toUpperCase() + f.field.slice(1) : f.field)

export function queryOf(v: CatalogView) {
    const params = new URLSearchParams()
    if (v.term) params.set("q", v.term)
    for (const f of Array.isArray(v.exact) ? v.exact : v.exact ? [v.exact] : []) params.append(filterKey(f), f.value)
    for (const g of v.genres) params.append("genre", g)
    if (v.from) params.set("yearFrom", String(v.from))
    if (v.to) params.set("yearTo", String(v.to))
    if (v.page > 1) params.set("page", String(v.page))
    for (const k of keys) if (v.extra?.[k]) params.set(k, v.extra[k]!)
    return params.toString()
}

export function parseView(query: string): CatalogView {
    const params = new URLSearchParams(query)
    const exact: BookFilter[] = []
    for (const field of ["author", "series", "genre", "lang"] as const) {
        if (field !== "genre") for (const value of params.getAll(field).filter(Boolean)) exact.push({ field, value })
        for (const value of params.getAll(filterKey({ field, exclude: true, value: "" })).filter(Boolean))
            exact.push({ field, value, exclude: true })
    }
    const extra: Record<string, string> = {}
    for (const k of keys) if (params.get(k)) extra[k] = params.get(k)!
    const num = (key: string) => Number.parseInt(params.get(key) ?? "") || null
    return {
        term: params.get("q") ?? "",
        page: Math.max(1, num("page") ?? 1),
        from: num("yearFrom"),
        to: num("yearTo"),
        exact,
        genres: params.getAll("genre").filter(Boolean),
        extra,
    }
}

function pathOf(view: CatalogView) {
    const q = queryOf(view)
    return (window.location.pathname || "/") + (q ? "?" + q : "?catalog=1")
}

export function useCatalogHistory(initial: CatalogView, restore: (view: CatalogView) => void) {
    const history = window.history
    const previous = history.scrollRestoration
    history.scrollRestoration = "manual"
    const saved: Entry | undefined = history.state?.catalog
    const linked = window.location.search ? parseView(window.location.search) : undefined
    let current: Entry = saved ?? { step: 0, view: linked ?? initial }
    let pending = !!saved
    // At popstate the browser already points at the destination, so keep the outgoing
    // position here for Forward instead of overwriting the destination with replaceState.
    const positions = new Map<number, ReturnType<typeof position>>()

    function replace() {
        history.replaceState({ ...history.state, catalog: current }, "", pathOf(current.view))
    }

    function remember() {
        if (!pending) current.scroll = position()
        positions.delete(current.step)
        replace()
    }

    function visit(view: CatalogView, editing: boolean) {
        if (JSON.stringify(view) === JSON.stringify(current.view)) return
        if (editing) {
            current.view = view
            replace()
            return
        }
        remember()
        pending = false
        current = { step: current.step + 1, view }
        positions.delete(current.step)
        history.pushState({ ...history.state, catalog: current }, "", pathOf(view))
    }

    function onPop(event: PopStateEvent) {
        const target: Entry | undefined = event.state?.catalog
        if (!target) return
        // A second Back before the response still sees the previous table on screen.
        if (!pending) positions.set(current.step, position())
        current = target
        current.scroll = positions.get(target.step) ?? target.scroll
        pending = true
        restore(target.view)
    }

    function restoreScroll() {
        pending = false
        const scroll = current.scroll
        if (!scroll) return
        document.querySelector("[data-catalog-table]")?.scrollTo(scroll.table, 0)
        document.querySelector("[data-catalog-genres]")?.scrollTo(0, scroll.genres)
        document.querySelector("[data-catalog-sidebar]")?.scrollTo(0, scroll.sidebar ?? 0)
        window.scrollTo(scroll.x, scroll.y)
    }

    if (!saved) replace()
    window.addEventListener("popstate", onPop)
    window.addEventListener("pagehide", remember)
    onScopeDispose(() => {
        window.removeEventListener("popstate", onPop)
        window.removeEventListener("pagehide", remember)
        history.scrollRestoration = previous
    })
    return { initial: saved?.view ?? linked, visit, restoreScroll }
}
