import { computed, onScopeDispose, reactive, ref, shallowRef, watch } from "vue"

import { saveBlob, type DownloadFormat } from "../services/apiClient"
import { localeRef, translate as t } from "../services/i18n"
import { type Book, randomBook, type useServerLibrary } from "./useServerLibrary"

export type Catalog = ReturnType<typeof useServerLibrary>
export type Shelf = ReturnType<typeof useShelf>
export const tr = (ru: string, en: string) => (localeRef.value === "ru" ? ru : en)
export const authorLink = (name: string) => "?" + new URLSearchParams({ author: name })
export const statuses = () => ({
    want: tr("Хочу прочитать", "Want to read"),
    reading: tr("Читаю", "Reading"),
    read: tr("Прочитано", "Finished"),
    dropped: tr("Брошено", "Dropped"),
})
export type Mark = {
    uid: string
    favorite: boolean
    stars: number
    status: string
    shelves: string[]
    downloaded?: number
}
type Profile = {
    id?: string
    name?: string
    registeredUsers?: number | null
    registrationOpen?: boolean
    marks?: Mark[]
    counts?: Record<keyof ReturnType<typeof statuses> | "favorites", number> | null
    collectionCounts?: Record<string, number> | null
    favoriteAuthors?: string[]
    follows?: string[]
    presets?: { name: string; query: string }[]
    index: { catalog?: string; switching?: boolean; ready: boolean; checked: number; total: number; skipped: number }
}
export function useLuckyBook(shelf: Pick<Shelf, "card" | "account" | "showCard">) {
    const term = ref("")
    const message = ref("")
    const request = shallowRef<AbortController>()
    const cancel = () => request.value?.abort()
    watch(() => shelf.card || shelf.account, cancel)
    onScopeDispose(cancel)

    async function lucky() {
        if (request.value) return
        request.value = new AbortController()
        const { signal } = request.value
        message.value = ""
        try {
            const book = await randomBook(term.value, signal)
            if (signal.aborted || shelf.card || shelf.account) return
            if (book) shelf.showCard(book)
            else message.value = t("table.noBooks")
        } catch {
            if (!signal.aborted) message.value = t("error.serverSearch")
        } finally {
            request.value = undefined
        }
    }

    return { term, message, busy: computed(() => !!request.value), lucky }
}

export const endpoint = "/api/shelf/"
export function useShelf(catalog: Catalog) {
    const profile = ref<Profile>()
    const selected = ref<string[]>([])
    const grid = ref(localStorage.getItem("homelib.grid") === "1")
    const card = ref<Book>()
    const account = ref(false)
    const busy = ref(false)
    const error = ref("")
    const bundleBusy = ref(false)
    const more = ref<{ series: string; part: number; parts: number; format: DownloadFormat }>()
    const marks = computed(() => new Map(profile.value?.marks?.map((m) => [m.uid, m])))
    const lists = computed(() =>
        Array.from(
            new Set([
                ...(profile.value?.marks?.flatMap((m) => m.shelves) ?? []),
                ...Object.keys(profile.value?.collectionCounts ?? {}),
            ]),
        ).sort(),
    )
    const options = computed(() => ({
        favorites: tr("Избранное", "Favorites"),
        ...statuses(),
        rated: tr("С оценкой", "Rated"),
        history: tr("История скачиваний", "Downloads"),
        feed: tr("Новинки авторов", "Author updates"),
        ...Object.fromEntries(lists.value.map((name) => ["list:" + name, name])),
    }))
    let timer: number | undefined
    let disposed = false
    let request = 0
    function visible() {
        if (document.visibilityState === "visible") void refresh()
    }
    document.addEventListener("visibilitychange", visible)
    onScopeDispose(() => {
        document.removeEventListener("visibilitychange", visible)
        disposed = true
        clearTimeout(timer)
    })
    async function refresh() {
        const seq = ++request
        clearTimeout(timer)
        try {
            const response = await fetch(endpoint + "profile", { cache: "no-store" })
            if (!response.ok) return
            const next: Profile = await response.json()
            if (disposed || request !== seq) return
            if (profile.value?.index.catalog && profile.value.index.catalog !== next.index.catalog) {
                window.location.reload()
                return
            }
            if (profile.value && catalog.owner.value !== (next.id ?? "")) {
                selected.value = []
                card.value = undefined
                more.value = undefined
                if (catalog.owner.value && catalog.extra.value.shelf) catalog.resetAll()
            }
            // Collection names can also be Vue proxy keys, such as "hasOwnProperty".
            if (next.collectionCounts) Object.freeze(next.collectionCounts)
            profile.value = next
            catalog.owner.value = next.id ?? ""
            catalog.catalogVersion.value = next.index.catalog ?? "books"
            if (!next.index.ready || next.index.checked < next.index.total) timer = window.setTimeout(refresh, 30000)
        } catch {
            if (!disposed && request === seq) timer = window.setTimeout(refresh, 30000)
        }
    }
    async function send(action: string, body: unknown, feedback = error) {
        if (busy.value) return false
        busy.value = true
        feedback.value = ""
        try {
            const response = await fetch(endpoint + action, {
                method: "POST",
                headers: {
                    "Content-Type": "application/json",
                    "X-Shelf": action === "login" ? "login" : catalog.owner.value || "guest",
                },
                body: JSON.stringify(body),
            })
            if (action === "login" && response.status === 403) {
                await refresh()
                feedback.value = tr(
                    "Регистрация закрыта. Обратитесь к администратору.",
                    "Registration is closed. Contact the administrator.",
                )
                return false
            }
            if (action === "password" && response.status === 401) {
                await refresh()
                feedback.value = tr(
                    "Проверьте текущий пароль или войдите заново.",
                    "Check your current password or sign in again.",
                )
                return false
            }
            if (action === "mark" && response.status === 409) {
                await refresh()
                feedback.value = tr(
                    "Библиотека или пользователь изменились. Обновите страницу.",
                    "Library or account changed. Reload the page.",
                )
                return false
            }
            if (action === "mark" && response.status === 412) {
                await refresh()
                feedback.value = tr(
                    "Подборки этой книги изменились. Откройте карточку заново.",
                    "Collections for this book changed. Reopen the book card.",
                )
                return false
            }
            if (!response.ok) {
                feedback.value =
                    response.status === 429
                        ? tr("Слишком много попыток. Подождите минуту.", "Too many attempts. Wait a minute.")
                        : action === "login"
                          ? response.status === 409
                              ? tr("Логин занят", "Name already taken")
                              : tr("Проверьте логин и пароль", "Check your name and password")
                          : tr(
                                "Не удалось сохранить. Проверьте вход и попробуйте ещё раз.",
                                "Could not save. Check your session and try again.",
                            )
                return false
            }
            if (action === "logout") {
                if (profile.value)
                    profile.value = { index: profile.value.index, registrationOpen: profile.value.registrationOpen }
                catalog.owner.value = ""
                selected.value = []
                more.value = undefined
                if (catalog.extra.value.shelf) catalog.resetAll()
            }
            await refresh()
            if ((action === "mark" || action === "follow") && catalog.extra.value.shelf) void catalog.reload()
            return true
        } catch {
            feedback.value = tr("Сервер недоступен", "Server unavailable")
            return false
        } finally {
            busy.value = false
        }
    }
    async function changeCollection(name: string, newName: string | null) {
        const owner = catalog.owner.value
        if (!(await send("collection", { name, newName, remove: newName === null }))) return false
        if (owner === catalog.owner.value && catalog.extra.value.shelf === "list:" + name)
            catalog.update({ shelf: newName === null ? "" : "list:" + newName })
        return true
    }
    async function bundle(series?: string, part = 1, format: DownloadFormat = "fb2") {
        if (bundleBusy.value) return
        const uids = series ? [] : [...selected.value]
        bundleBusy.value = true
        error.value = ""
        try {
            const response = await fetch(endpoint + "bundle", {
                method: "POST",
                headers: {
                    "Content-Type": "application/json",
                    "X-Shelf": catalog.owner.value || "guest",
                    "X-Catalog": catalog.catalogVersion.value,
                },
                body: JSON.stringify({ series, part, uids, format }),
            })
            if (!response.ok) {
                if (response.status === 409) void refresh()
                error.value =
                    response.status === 422
                        ? t("error.epubBundleFailed")
                        : response.status === 413
                          ? tr("Больше 512 МБ. Выберите меньше книг.", "Over 512 MB. Select fewer books.")
                          : tr("Не удалось собрать архив. Попробуйте позже.", "Could not build ZIP. Try later.")
                return
            }
            const parts = Number(response.headers.get("X-Parts"))
            const filename = series
                ? series.replace(/[\\/:*?"<>|]/g, "_").slice(0, 85) + (parts > 1 ? "-" + part : "")
                : "books"
            saveBlob(await response.blob(), filename + ".zip")
            if (series) more.value = parts > part ? { series, part: part + 1, parts, format } : undefined
            else selected.value = selected.value.filter((uid) => !uids.includes(uid))
            if (catalog.owner.value) void refresh()
        } catch {
            error.value = tr("Ошибка скачивания", "Download failed")
        } finally {
            bundleBusy.value = false
        }
    }
    const follow = (name: string) => send("follow", { name, remove: profile.value?.follows?.includes(name) ?? false })
    return reactive({
        profile,
        selected,
        grid,
        card,
        account,
        error,
        busy,
        marks,
        lists,
        options,
        bundleBusy,
        more,
        refresh,
        send,
        changeCollection,
        bundle,
        follow,
        favoriteAuthors: computed(() => profile.value?.favoriteAuthors ?? []),
        setFavoriteAuthor: (name: string, remove = false) => send("favorite-author", { name, remove }),
        sortBy: (key: string) => catalog.update({ order: catalog.extra.value.order === key ? "-" + key : key }),
        showCard(book?: Book) {
            error.value = ""
            card.value = book
        },
        showAccount(active = true) {
            error.value = ""
            account.value = active
        },
        select(ids: string[]) {
            selected.value = ids
        },
        toggleGrid() {
            grid.value = !grid.value
            localStorage.setItem("homelib.grid", grid.value ? "1" : "0")
        },
    })
}
