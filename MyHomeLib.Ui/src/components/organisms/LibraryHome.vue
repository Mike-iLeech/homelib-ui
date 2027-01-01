<script setup lang="ts">
import { onScopeDispose, ref } from "vue"
import { randomBook } from "../../composables/useServerLibrary"
import { type Catalog, type Shelf, tr } from "../../composables/useShelf"
import { useI18nState } from "../../services/i18n"
import LibraryLogo from "../molecules/LibraryLogo.vue"
import ShelfPreview from "./ShelfPreview.vue"

const { catalog, shelf } = defineProps<{ catalog: Catalog; shelf: Shelf }>()
const { t } = useI18nState()
const term = ref("")
const message = ref("")
const busy = ref(false)
const request = new AbortController()
onScopeDispose(() => request.abort())

async function lucky() {
    busy.value = true
    message.value = ""
    try {
        const book = await randomBook(term.value, catalog.totalBooks.value, request.signal)
        if (book) shelf.showCard(book)
        else message.value = t("table.noBooks")
    } catch {
        message.value = t("error.serverSearch")
    } finally {
        busy.value = false
    }
}
</script>
<template>
    <div
        class="mx-auto max-w-6xl pb-10"
        data-test="library-home"
    >
        <div class="mx-auto max-w-2xl pt-8 pb-10 text-center sm:pt-[10vh] sm:pb-16">
            <LibraryLogo class="mb-6 text-4xl sm:text-6xl" />
            <form
                class="space-y-5"
                method="get"
                role="search"
            >
                <div
                    class="bg-base-100 border-base-300 focus-within:border-primary/60 focus-within:ring-primary/10 flex items-center rounded-full border p-1.5 pl-5 shadow-sm transition-shadow focus-within:ring-4 hover:shadow-md"
                >
                    <input
                        v-model="term"
                        :aria-label="t('search.serverPlaceholder')"
                        class="min-w-0 flex-1 outline-none sm:text-lg"
                        data-test="home-search"
                        name="q"
                        :placeholder="tr('Название, автор или серия', 'Title, author or series')"
                        :readonly="busy"
                        type="search"
                        @input="message = ''"
                    />
                    <button
                        :aria-label="tr('Найти', 'Search')"
                        class="btn btn-circle btn-primary ml-2"
                    >
                        <svg
                            aria-hidden="true"
                            class="size-5"
                            fill="none"
                            stroke="currentColor"
                            stroke-linecap="round"
                            stroke-width="2"
                            viewBox="0 0 24 24"
                        >
                            <circle
                                cx="10"
                                cy="10"
                                r="7"
                            />
                            <path d="m15 15 6 6" />
                        </svg>
                    </button>
                </div>
                <div class="flex flex-wrap justify-center gap-3">
                    <a
                        class="btn bg-base-100 rounded-full px-5"
                        href="?catalog=1"
                        >{{ tr("Весь каталог", "Catalog") }}</a
                    >
                    <button
                        class="btn bg-base-100 rounded-full px-5"
                        :disabled="busy || !shelf.profile"
                        type="button"
                        @click="lucky"
                    >
                        <span
                            v-if="busy"
                            class="loading loading-spinner loading-xs"
                        />
                        <svg
                            v-else
                            aria-hidden="true"
                            class="text-primary size-5"
                            fill="currentColor"
                            viewBox="0 0 24 24"
                        >
                            <path
                                d="M10 3Q10 11 1 12Q10 13 10 22Q11 13 20 12Q11 11 10 3M19 0Q19 5 14 5Q19 5 19 10Q19 5 24 5Q19 5 19 0"
                            />
                        </svg>
                        {{ tr("Мне повезёт", "I'm feeling lucky") }}
                    </button>
                </div>
            </form>
            <button
                v-if="shelf.more"
                class="btn btn-sm mt-3"
                :disabled="shelf.bundleBusy"
                @click="shelf.bundle(shelf.more.series, shelf.more.part)"
            >
                {{ shelf.more.series }} · {{ tr("Скачать часть", "Download part") }} {{ shelf.more.part }} /
                {{ shelf.more.parts }}
            </button>
            <p
                class="mt-3 text-sm"
                role="status"
            >
                {{ message || catalog.error.value || shelf.error }}
            </p>
        </div>
        <div
            v-if="shelf.profile"
            class="grid gap-5 lg:grid-cols-3"
        >
            <ShelfPreview
                color="text-indigo-500 bg-indigo-500/10"
                :hint="tr('Выберите «Читаю» в карточке книги.', 'Choose Reading on a book card.')"
                icon="M12 6Q7 3 2 5V19Q7 17 12 20Q17 17 22 19V5Q17 3 12 6V20"
                section="reading"
                :shelf="shelf"
                :title="tr('Читаемые книги', 'Currently reading')"
            />
            <ShelfPreview
                color="text-rose-500 bg-rose-500/10"
                :hint="tr('Отметьте любимые книги сердечком.', 'Mark your favorites with a heart.')"
                icon="M12 21L3.5 12C-1 6 6 0 12 6C18 0 25 6 20.5 12Z"
                section="favorites"
                :shelf="shelf"
                :title="tr('Избранные книги', 'Favorite books')"
            />
            <ShelfPreview
                color="text-teal-500 bg-teal-500/10"
                :hint="tr('Выберите «Хочу прочитать» в карточке книги.', 'Choose Want to read on a book card.')"
                icon="M5 21V5Q5 3 7 3H17Q19 3 19 5V21L12 16Z"
                section="want"
                :shelf="shelf"
                :title="tr('Хочу почитать', 'Want to read')"
            />
        </div>
        <p
            v-else
            class="text-error text-center"
        >
            {{ tr("Личные полки временно недоступны.", "Personal shelves are temporarily unavailable.") }}
        </p>
        <p
            v-if="shelf.profile && !shelf.profile.id"
            class="text-base-content/75 mt-6 text-center text-sm"
        >
            <button
                class="link font-semibold"
                @click="shelf.showAccount()"
            >
                {{ tr("Войдите", "Sign in") }}</button
            >{{ tr(", чтобы видеть свои книги на всех устройствах.", " to see your books on all devices.") }}
        </p>
    </div>
</template>
