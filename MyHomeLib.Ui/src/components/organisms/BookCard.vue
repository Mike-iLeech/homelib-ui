<script setup lang="ts">
import { onMounted, reactive, ref } from "vue"
import type { Book } from "../../composables/useServerLibrary"
import { type Shelf, type Catalog, endpoint, statuses, tr } from "../../composables/useShelf"
import DownloadButtons from "../molecules/DownloadButtons.vue"
import type { DownloadFormat } from "../../services/apiClient"
import BookCover from "../molecules/BookCover.vue"

const { book, shelf, catalog } = defineProps<{ book: Book; shelf: Shelf; catalog: Catalog }>()
const emit = defineEmits<{ download: [book: Book, format: DownloadFormat] }>()
const dialog = ref<HTMLDialogElement>()
const info = ref<Record<string, string>>()
const missing = ref(false)
const previousShelves = [...(shelf.marks.get(book.uid)?.shelves ?? [])]
const mark = reactive({
    uid: book.uid,
    favorite: false,
    stars: 0,
    status: "",
    ...shelf.marks.get(book.uid),
    shelves: [...previousShelves],
    previousShelves,
    catalog: shelf.profile?.index.catalog,
})
const list = ref("")
function addList() {
    const name = list.value.trim()
    if (name && !mark.shelves.includes(name)) mark.shelves.push(name)
    list.value = ""
}
async function save() {
    addList()
    if (await shelf.send("mark", mark)) dialog.value?.close()
}
function editions() {
    dialog.value?.close()
    void catalog.openQuery("work=" + book.uid)
}
function login() {
    dialog.value?.close()
    shelf.showAccount()
}
onMounted(async () => {
    dialog.value?.showModal()
    try {
        const r = await fetch(endpoint + "info/" + book.uid)
        if (r.ok) info.value = await r.json()
        else missing.value = true
    } catch {
        missing.value = true
    }
})
</script>
<template>
    <dialog
        ref="dialog"
        class="modal"
        @close="shelf.showCard()"
    >
        <article class="modal-box max-w-3xl">
            <button
                :aria-label="tr('Закрыть', 'Close')"
                class="btn btn-ghost btn-circle btn-sm absolute top-3 right-3"
                @click="dialog?.close()"
            >
                ✕
            </button>
            <div class="grid gap-5 sm:grid-cols-[155px_1fr]">
                <div class="flex flex-col gap-2">
                    <BookCover
                        class="mx-auto w-32 sm:w-full"
                        :uid="book.uid"
                    />
                    <DownloadButtons
                        v-if="book.ext?.toLowerCase() === 'fb2'"
                        :busy="catalog.downloadingById[book.uid]"
                        @download="emit('download', book, $event)"
                    />
                    <button
                        v-else
                        class="btn btn-primary btn-sm"
                        :disabled="catalog.downloadingById[book.uid]"
                        @click="emit('download', book, 'fb2')"
                    >
                        {{ tr("Скачать", "Download") }} {{ book.ext?.toUpperCase() }}
                    </button>
                    <DownloadButtons
                        v-if="book.series"
                        :busy="shelf.bundleBusy"
                        :label="tr('Скачать серию', 'Download series')"
                        @download="shelf.bundle(book.series, 1, $event)"
                    />
                    <p
                        v-if="catalog.error.value"
                        class="text-error text-sm"
                        role="alert"
                    >
                        {{ catalog.error.value }}
                    </p>
                    <button
                        v-if="shelf.profile?.index.ready"
                        class="btn btn-ghost btn-sm h-auto py-2"
                        @click="editions"
                    >
                        {{ tr("Все издания", "All editions") }}
                    </button>
                </div>
                <div class="min-w-0 wrap-anywhere">
                    <h2 class="pr-6 text-xl font-bold">{{ book.title }}</h2>
                    <div
                        v-for="name in book.authorList"
                        :key="name"
                        class="mt-1 flex flex-wrap items-center gap-2"
                    >
                        <span>{{ name }}</span>
                        <button
                            v-if="shelf.profile?.id"
                            class="btn btn-xs"
                            :disabled="shelf.busy"
                            @click="shelf.follow(name)"
                        >
                            {{
                                shelf.profile.follows?.includes(name)
                                    ? tr("✓ Подписан · Отписаться", "✓ Following · Unfollow")
                                    : tr("+ Подписаться", "+ Follow")
                            }}
                        </button>
                        <button
                            v-if="shelf.profile?.id"
                            :aria-pressed="shelf.favoriteAuthors.includes(name)"
                            class="btn btn-xs"
                            :class="{ 'border-amber-500/50 bg-amber-400/20': shelf.favoriteAuthors.includes(name) }"
                            :disabled="shelf.busy"
                            @click="shelf.setFavoriteAuthor(name, shelf.favoriteAuthors.includes(name))"
                        >
                            {{
                                shelf.favoriteAuthors.includes(name)
                                    ? tr("★ Любимый автор", "★ Favorite author")
                                    : tr("☆ В любимые", "☆ Add to favorites")
                            }}
                        </button>
                    </div>
                    <p
                        v-if="book.series"
                        class="text-sm"
                    >
                        {{ book.series }} {{ book.seriesNo }}
                    </p>
                    <p class="text-base-content/70 mt-2 text-sm">
                        {{ catalog.formatBookGenres(book) }} · {{ book.lang }} ·
                        {{ (book.size / 1024 / 1024).toFixed(2) }} {{ tr("МБ", "MB") }}
                    </p>
                    <p
                        v-if="missing"
                        class="my-3 text-sm"
                    >
                        {{ tr("Описание FB2 недоступно", "FB2 details unavailable") }}
                    </p>
                    <template v-else-if="info">
                        <p
                            v-if="info.publisher || info.year"
                            class="text-sm"
                        >
                            {{ [info.publisher, info.year].filter(Boolean).join(", ") }}
                        </p>
                        <p
                            v-if="info.translator"
                            class="text-sm"
                        >
                            {{ tr("Перевод", "Translation") }} · {{ info.translator }}
                        </p>
                        <p
                            v-if="info.isbn"
                            class="text-sm"
                        >
                            ISBN {{ info.isbn }}
                        </p>
                        <p class="mt-4 max-h-60 overflow-y-auto text-sm leading-relaxed whitespace-pre-line">
                            {{ info.annotation || tr("Нет аннотации", "No description") }}
                        </p>
                    </template>
                    <span
                        v-else
                        class="loading loading-spinner"
                    />
                </div>
            </div>
            <p
                v-if="shelf.profile?.id && shelf.profile.index.switching"
                class="mt-4"
                role="status"
            >
                {{ tr("Восстанавливаем ваши отметки…", "Restoring your bookmarks…") }}
            </p>
            <form
                v-else-if="shelf.profile?.id"
                class="border-base-300 mt-5 flex flex-wrap items-center gap-3 border-t pt-4"
                @submit.prevent="save"
            >
                <button
                    :aria-pressed="mark.favorite"
                    class="btn btn-sm"
                    :class="{ 'btn-primary': mark.favorite }"
                    type="button"
                    @click="mark.favorite = !mark.favorite"
                >
                    {{ mark.favorite ? "♥" : "♡" }} {{ tr("Избранное", "Favorite") }}
                </button>
                <select
                    v-model="mark.status"
                    :aria-label="tr('Статус', 'Status')"
                    class="select select-sm w-auto"
                >
                    <option value="">{{ tr("Без статуса", "No status") }}</option>
                    <option
                        v-for="(label, key) in statuses()"
                        :key="key"
                        :value="key"
                    >
                        {{ label }}
                    </option>
                </select>
                <div class="flex">
                    <button
                        v-for="n in 5"
                        :key="n"
                        :aria-label="n + ' / 5'"
                        :aria-pressed="n === mark.stars"
                        class="cursor-pointer px-0.5 text-xl"
                        :class="n <= mark.stars ? 'text-amber-500' : 'text-base-content/30'"
                        type="button"
                        @click="mark.stars = mark.stars === n ? 0 : n"
                    >
                        ★
                    </button>
                </div>
                <div class="flex w-full flex-wrap gap-2">
                    <button
                        v-for="name in mark.shelves"
                        :key="name"
                        class="btn btn-xs"
                        type="button"
                        @click="mark.shelves = mark.shelves.filter((s) => s !== name)"
                    >
                        {{ name }} ×
                    </button>
                    <input
                        v-model="list"
                        class="input input-sm min-w-36 flex-1"
                        list="lists"
                        maxlength="200"
                        :placeholder="tr('Подборка', 'Collection')"
                        @keydown.enter.prevent="addList"
                    />
                    <datalist id="lists">
                        <option
                            v-for="name in shelf.lists"
                            :key="name"
                        >
                            {{ name }}
                        </option>
                    </datalist>
                    <button
                        class="btn btn-sm"
                        :disabled="!list.trim()"
                        type="button"
                        @click="addList"
                    >
                        {{ tr("Добавить", "Add") }}
                    </button>
                    <button
                        class="btn btn-primary btn-sm"
                        :disabled="shelf.busy"
                        type="submit"
                    >
                        {{ tr("Сохранить", "Save") }}
                    </button>
                </div>
            </form>
            <button
                v-else
                class="btn btn-sm mt-4"
                @click="login"
            >
                {{ tr("Войти для отметок и подписок", "Sign in for bookmarks and subscriptions") }}
            </button>
            <p
                v-if="shelf.error"
                class="text-error mt-2"
            >
                {{ shelf.error }}
            </p>
        </article>
        <form
            class="modal-backdrop"
            method="dialog"
        >
            <button>{{ tr("Закрыть", "Close") }}</button>
        </form>
    </dialog>
</template>
