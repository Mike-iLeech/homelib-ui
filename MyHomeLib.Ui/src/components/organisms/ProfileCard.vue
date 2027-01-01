<script setup lang="ts">
import { computed, nextTick, ref, watch } from "vue"
import type { Book } from "../../composables/useServerLibrary"
import { authorLink, type Shelf, statuses, tr } from "../../composables/useShelf"
import LibrarySettings from "./LibrarySettings.vue"
import { apiClient } from "../../services/apiClient"

const { shelf } = defineProps<{ shelf: Shelf }>()
const profile = computed(() => shelf.profile!)
const collectionLink = (name: string) => "?" + new URLSearchParams({ shelf: "list:" + name })
const collection = ref<{ name: string; draft: string; remove: boolean }>()
const collectionInput = ref<HTMLInputElement>()
const cancelButton = ref<HTMLButtonElement>()
const duplicate = computed(() => {
    const item = collection.value
    return item && !item.remove && item.draft.trim() !== item.name && shelf.lists.includes(item.draft.trim())
})

watch(
    () => shelf.lists,
    (lists) => {
        if (collection.value && !lists.includes(collection.value.name)) collection.value = undefined
    },
)

async function editCollection(name: string, remove: boolean) {
    collection.value = { name, draft: name, remove }
    await nextTick()
    if (remove) cancelButton.value?.focus()
    else {
        collectionInput.value?.focus()
        collectionInput.value?.select()
    }
}

async function saveCollection() {
    const item = collection.value
    if (!item || shelf.busy || duplicate.value) return
    const next = item.remove ? null : item.draft.trim()
    if (next === "" || next === item.name) return
    if (await shelf.changeCollection(item.name, next)) collection.value = undefined
}

const colors = { reading: "bg-indigo-500", want: "bg-sky-500", read: "bg-emerald-500", dropped: "bg-amber-500" }
const editing = ref(false)
const input = ref<HTMLInputElement>()
const query = ref("")
const choices = ref<string[]>([])
const loading = ref(false)
const failed = ref(false)

async function edit(active: boolean) {
    query.value = ""
    editing.value = active
    if (active) {
        await nextTick()
        input.value?.focus()
    }
}

async function choose(name: string) {
    if (await shelf.setFavoriteAuthor(name)) await edit(true)
}

watch(query, (value, _, onCleanup) => {
    const q = value.trim()
    choices.value = []
    failed.value = false
    loading.value = !!q
    if (!q) return
    const request = new AbortController()
    const { signal } = request
    const timer = setTimeout(async () => {
        try {
            const result: { authorHits: { name: string }[]; books: Book[] } = await apiClient.search(
                new URLSearchParams({ q, size: "20" }),
                signal,
            )
            if (signal.aborted) return
            // Entity hits omit authors with a single book and very short surnames.
            const fold = (s: string) => s.toLowerCase().replaceAll("ё", "е")
            const words = fold(q).split(/\s+/)
            const names = result.books
                .flatMap((b) => b.authorList)
                .filter((name) => words.every((word) => fold(name).includes(word)))
            choices.value = [...new Set([...names, ...result.authorHits.map((hit) => hit.name)])].slice(0, 8)
        } catch {
            if (!signal.aborted) failed.value = true
        } finally {
            if (!signal.aborted) loading.value = false
        }
    }, 250)
    onCleanup(() => {
        clearTimeout(timer)
        request.abort()
    })
})
</script>
<template>
    <div
        class="grid min-w-0 gap-5"
        data-test="profile-card"
    >
        <header class="flex items-center gap-3 pr-7">
            <span
                aria-hidden="true"
                class="bg-primary text-primary-content grid size-12 shrink-0 place-items-center rounded-full text-xl font-bold"
                >{{ profile.name?.[0]?.toUpperCase() }}</span
            >
            <div class="min-w-0">
                <p class="text-base-content/65 text-sm">
                    <template v-if="profile.registeredUsers != null">
                        {{ tr("Администратор · Читателей", "Administrator · Readers") }} {{ profile.registeredUsers }}
                    </template>
                    <template v-else>{{ tr("Профиль читателя", "Reader profile") }}</template>
                </p>
                <h2 class="text-xl font-bold wrap-anywhere">{{ profile.name }}</h2>
            </div>
        </header>
        <LibrarySettings
            v-if="profile.registeredUsers != null && profile.id"
            :owner="profile.id"
        />

        <section class="rounded-xl border border-amber-500/25 bg-amber-500/5 p-3">
            <div class="flex flex-wrap items-center justify-between gap-2">
                <h3 class="font-semibold">
                    <span
                        aria-hidden="true"
                        class="mr-1 text-amber-500"
                        >★</span
                    >
                    {{ tr("Любимые авторы", "Favorite authors") }}
                    <span class="text-base-content/65 ml-1">{{ shelf.favoriteAuthors.length }}</span>
                </h3>
                <button
                    :aria-expanded="editing"
                    class="btn btn-sm"
                    :disabled="shelf.busy"
                    @click="edit(!editing)"
                >
                    {{ editing ? tr("Готово", "Done") : tr("Добавить", "Add") }}
                </button>
            </div>
            <ul
                v-if="shelf.favoriteAuthors.length"
                class="mt-1 max-h-40 divide-y divide-amber-500/15 overflow-y-auto"
                data-test="favorite-author-list"
            >
                <li
                    v-for="name in shelf.favoriteAuthors"
                    :key="name"
                    class="flex items-center justify-between gap-2 py-1.5"
                >
                    <a
                        class="link link-hover min-w-0 font-medium wrap-anywhere"
                        :href="authorLink(name)"
                        >{{ name }}</a
                    >
                    <button
                        :aria-label="tr('Убрать из любимых', 'Remove from favorites') + ' · ' + name"
                        class="btn btn-ghost btn-xs shrink-0"
                        :disabled="shelf.busy"
                        @click="shelf.setFavoriteAuthor(name, true)"
                    >
                        {{ tr("Убрать", "Remove") }}
                    </button>
                </li>
            </ul>
            <div
                v-if="editing"
                class="mt-3"
            >
                <input
                    ref="input"
                    v-model="query"
                    :aria-label="tr('Поиск автора', 'Search authors')"
                    class="input w-full"
                    maxlength="200"
                    :placeholder="tr('Имя или фамилия автора', 'Author name')"
                    type="search"
                />
                <div
                    aria-live="polite"
                    class="text-sm"
                >
                    <p
                        v-if="failed"
                        class="text-error mt-2"
                    >
                        {{ tr("Не удалось найти авторов. Повторите поиск.", "Could not load authors. Try again.") }}
                    </p>
                    <span
                        v-else-if="loading"
                        class="loading loading-spinner loading-sm mt-2"
                    />
                    <p
                        v-else-if="query.trim() && !choices.length"
                        class="mt-2"
                    >
                        {{ tr("Авторы не найдены.", "No authors found.") }}
                    </p>
                </div>
                <button
                    v-for="name in choices"
                    :key="name"
                    class="btn btn-ghost btn-sm h-auto w-full justify-start py-2 text-left wrap-anywhere"
                    :disabled="shelf.busy || shelf.favoriteAuthors.includes(name)"
                    @click="choose(name)"
                >
                    {{ name }}
                    <span
                        v-if="shelf.favoriteAuthors.includes(name)"
                        class="ml-auto"
                        >✓ {{ tr("В любимых", "Added") }}</span
                    >
                </button>
            </div>
        </section>

        <section>
            <h3 class="mb-2 font-semibold">{{ tr("Мои книги", "My books") }}</h3>
            <div class="grid grid-cols-2 gap-2 text-sm">
                <a
                    v-for="(label, key) in statuses()"
                    :key="key"
                    class="bg-base-200 hover:bg-base-300 grid grid-cols-[auto_1fr] items-center gap-x-2 rounded-xl p-2 min-[480px]:flex sm:p-3"
                    :href="'?shelf=' + key"
                >
                    <span
                        class="size-2 shrink-0 rounded-full"
                        :class="colors[key]"
                    />
                    <span>{{ label }}</span>
                    <strong class="col-start-2 text-lg tabular-nums min-[480px]:ml-auto">{{
                        profile.counts?.[key] ?? "…"
                    }}</strong>
                </a>
                <a
                    class="col-span-2 flex items-center gap-2 rounded-xl bg-rose-500/10 px-3 py-2 hover:bg-rose-500/20"
                    href="?shelf=favorites"
                >
                    <span
                        aria-hidden="true"
                        class="text-lg text-rose-500"
                        >♥</span
                    >
                    {{ tr("Избранное", "Favorites") }}
                    <strong class="ml-auto text-lg tabular-nums">{{ profile.counts?.favorites ?? "…" }}</strong>
                </a>
            </div>
            <p
                v-if="!profile.index.ready"
                class="text-base-content/70 mt-2 text-xs"
            >
                {{ tr("Сервер готовит полки…", "Preparing shelves…") }}
            </p>
        </section>

        <section data-test="profile-collections">
            <h3 class="mb-2 font-semibold">
                {{ tr("Мои подборки", "My collections") }}
                <span class="text-base-content/65 ml-1">{{ shelf.lists.length }}</span>
            </h3>
            <p
                v-if="!shelf.lists.length"
                class="text-base-content/70 text-sm"
            >
                {{
                    tr(
                        "В карточке книги введите название подборки и нажмите «Сохранить».",
                        "Enter a collection name on a book card and click Save.",
                    )
                }}
            </p>
            <form
                v-else-if="collection"
                class="bg-base-200 grid gap-2 rounded-xl p-3 text-sm"
                @keydown.esc.stop.prevent="!shelf.busy && (collection = undefined)"
                @submit.prevent="saveCollection"
            >
                <div
                    v-if="collection.remove"
                    class="wrap-anywhere"
                    role="alert"
                >
                    <p class="font-semibold">
                        {{ tr("Удалить подборку", "Delete collection") }} «{{ collection.name }}»?
                    </p>
                    <p class="text-base-content/70 mt-1">
                        {{
                            tr(
                                "Книги, отметки и другие подборки сохранятся.",
                                "Books, marks and other collections will be kept.",
                            )
                        }}
                    </p>
                </div>
                <label
                    v-else
                    class="grid gap-1"
                >
                    {{ tr("Новое название подборки", "New collection name") }}
                    <input
                        ref="collectionInput"
                        v-model="collection.draft"
                        :aria-invalid="!!duplicate"
                        class="input input-sm w-full"
                        :disabled="shelf.busy"
                        maxlength="200"
                        required
                    />
                </label>
                <p
                    v-if="duplicate"
                    class="text-error"
                    role="alert"
                >
                    {{ tr("Подборка с таким названием уже есть.", "A collection with this name already exists.") }}
                </p>
                <div class="flex flex-wrap justify-end gap-2">
                    <button
                        ref="cancelButton"
                        class="btn btn-ghost btn-sm"
                        :disabled="shelf.busy"
                        type="button"
                        @click="collection = undefined"
                    >
                        {{ tr("Отмена", "Cancel") }}
                    </button>
                    <button
                        class="btn btn-sm"
                        :class="collection.remove ? 'btn-error' : 'btn-primary'"
                        :disabled="
                            shelf.busy ||
                            (!collection.remove &&
                                (!collection.draft.trim() || collection.draft.trim() === collection.name || duplicate))
                        "
                        type="submit"
                    >
                        {{ collection.remove ? tr("Удалить", "Delete") : tr("Сохранить", "Save") }}
                    </button>
                </div>
            </form>
            <ul
                v-else
                class="grid max-h-48 gap-1.5 overflow-y-auto"
            >
                <li
                    v-for="name in shelf.lists"
                    :key="name"
                    class="bg-base-200 flex min-w-0 items-center rounded-xl pr-1"
                >
                    <a
                        class="hover:bg-base-300 flex min-w-0 flex-1 items-center gap-2 rounded-xl px-3 py-2 text-sm"
                        :href="collectionLink(name)"
                    >
                        <span class="min-w-0 flex-1 font-medium wrap-anywhere">{{ name }}</span>
                        <strong class="tabular-nums">{{ profile.collectionCounts?.[name] ?? "…" }}</strong>
                        <span
                            aria-hidden="true"
                            class="text-base-content/60"
                            >→</span
                        >
                    </a>
                    <button
                        :aria-label="tr('Переименовать подборку', 'Rename collection') + ' · ' + name"
                        class="btn btn-sm btn-ghost btn-square"
                        :disabled="shelf.busy"
                        :title="tr('Переименовать', 'Rename')"
                        type="button"
                        @click="editCollection(name, false)"
                    >
                        <svg
                            aria-hidden="true"
                            class="size-4"
                            fill="none"
                            stroke="currentColor"
                            stroke-linejoin="round"
                            stroke-width="1.8"
                            viewBox="0 0 24 24"
                        >
                            <path d="M15 5l4 4M4 16L17 3a2.83 2.83 0 0 1 4 4L8 20l-5 1z" />
                        </svg>
                    </button>
                    <button
                        :aria-label="tr('Удалить подборку', 'Delete collection') + ' · ' + name"
                        class="btn btn-sm btn-ghost btn-square text-error"
                        :disabled="shelf.busy"
                        :title="tr('Удалить', 'Delete')"
                        type="button"
                        @click="editCollection(name, true)"
                    >
                        <svg
                            aria-hidden="true"
                            class="size-4"
                            fill="none"
                            stroke="currentColor"
                            stroke-linecap="round"
                            stroke-linejoin="round"
                            stroke-width="1.8"
                            viewBox="0 0 24 24"
                        >
                            <path d="M3 6h18M9 6V3h6v3M5 6l1 15h12l1-15M10 10v7m4-7v7" />
                        </svg>
                    </button>
                </li>
            </ul>
        </section>

        <section>
            <div class="mb-2 flex flex-wrap items-center justify-between gap-2">
                <h3 class="font-semibold">
                    {{ tr("Подписки", "Following") }}
                    <span class="text-base-content/65 ml-1">{{ profile.follows?.length ?? 0 }}</span>
                </h3>
                <a
                    class="link link-hover text-sm"
                    href="?shelf=feed"
                    >{{ tr("Новинки авторов", "Author updates") }} →</a
                >
            </div>
            <p
                v-if="!profile.follows?.length"
                class="text-base-content/70 text-sm"
            >
                {{ tr("Подписаться на автора можно в карточке книги.", "Follow an author from a book card.") }}
            </p>
            <ul
                v-else
                class="divide-base-300 max-h-52 divide-y overflow-y-auto"
            >
                <li
                    v-for="name in profile.follows"
                    :key="name"
                    class="flex flex-wrap items-center gap-2 py-2 text-sm"
                >
                    <a
                        class="link link-hover min-w-24 flex-1 wrap-anywhere"
                        :href="authorLink(name)"
                        >{{ name }}</a
                    >
                    <button
                        :aria-label="
                            (shelf.favoriteAuthors.includes(name)
                                ? tr('Убрать из любимых', 'Clear favorite')
                                : tr('Добавить в любимые', 'Add to favorites')) +
                            ' · ' +
                            name
                        "
                        :aria-pressed="shelf.favoriteAuthors.includes(name)"
                        class="btn btn-ghost btn-sm btn-circle text-lg"
                        :class="{ 'text-amber-500': shelf.favoriteAuthors.includes(name) }"
                        :disabled="shelf.busy"
                        :title="tr('Любимый автор', 'Favorite author')"
                        @click="shelf.setFavoriteAuthor(name, shelf.favoriteAuthors.includes(name))"
                    >
                        {{ shelf.favoriteAuthors.includes(name) ? "★" : "☆" }}
                    </button>
                    <button
                        class="btn btn-ghost btn-xs"
                        :disabled="shelf.busy"
                        @click="shelf.follow(name)"
                    >
                        {{ tr("Отписаться", "Unfollow") }}
                    </button>
                </li>
            </ul>
        </section>
    </div>
</template>
