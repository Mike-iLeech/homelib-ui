import { onScopeDispose } from "vue"

import type { BookFilter } from "./useServerLibrary"

export type CatalogView = {
    page: number
    term: string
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
        genres: document.querySelector("[data-catalog-genres]")?.scrollTop ?? 0,
    }
}

type Entry = {
    step: number
    view: CatalogView
    scroll?: ReturnType<typeof position>
}

function linkedView(initial: CatalogView): CatalogView | undefined {
    const params = new URLSearchParams(window.location.search)
    for (const field of ["author", "series", "genre", "lang"] as const) {
        const value = params.get(field)
        if (!value?.trim()) continue
        return field === "genre" ? { ...initial, genres: [value] } : { ...initial, exact: [{ field, value }] }
    }
}

export function useCatalogHistory(initial: CatalogView, restore: (view: CatalogView) => void) {
    const history = window.history
    const previous = history.scrollRestoration
    history.scrollRestoration = "manual"
    const saved: Entry | undefined = history.state?.catalog
    const linked = linkedView(initial)
    let current: Entry = saved ?? { step: 0, view: linked ?? initial }
    let pending = !!saved
    // At popstate the browser already points at the destination, so keep the outgoing
    // position here for Forward instead of overwriting the destination with replaceState.
    const positions = new Map<number, ReturnType<typeof position>>()

    function replace() {
        history.replaceState({ ...history.state, catalog: current }, "")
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
        // Keep the link on its original entry only. Back restores it along with the view.
        const path = linkedView(initial) ? window.location.pathname : undefined
        history.pushState({ ...history.state, catalog: current }, "", path)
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
