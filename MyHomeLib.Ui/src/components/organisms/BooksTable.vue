<script setup lang="ts">
import DownloadButtons from "../molecules/DownloadButtons.vue"
import type { DownloadFormat } from "../../services/apiClient"
import type { BookFilter } from "../../composables/useServerLibrary"
import { type Shelf, tr, statuses } from "../../composables/useShelf"
import BookCover from "../molecules/BookCover.vue"
import { IS_STANDALONE } from "../../services/endpointStore"
import { useI18nState } from "../../services/i18n"
import TablePagination from "../molecules/TablePagination.vue"

const props = defineProps<{
    shelf?: Shelf
    excludeMode?: boolean
    order?: string
    books: any[]
    downloadingById: Record<string, boolean>
    currentPage: number
    totalPages: number
    visibleRange: { start: number; end: number }
    totalResults: number
    formatGenres?: (book: any) => string
    genreLabel?: (code: string) => string
}>()
const emit = defineEmits<{
    (e: "download", book: any, format?: DownloadFormat): void
    (e: "next-page"): void
    (e: "previous-page"): void
    (e: "browse", filter: BookFilter, additive: boolean): void
}>()
const { t } = useI18nState()
const columns = ["title", "authors", "series", "genres", "lang", "date"]
const keyOf = (key: string) => (key === "date" ? "added" : key)
function selectOne(uid: string, checked: boolean) {
    const shelf = props.shelf
    if (shelf) shelf.select(checked ? [...shelf.selected, uid] : shelf.selected.filter((id) => id !== uid))
}
function selectPage(checked: boolean) {
    const shelf = props.shelf
    if (!shelf) return
    const ids = props.books.map((b) => b.uid)
    shelf.select(
        checked
            ? [...new Set([...shelf.selected, ...ids])].slice(0, 300)
            : shelf.selected.filter((id) => !ids.includes(id)),
    )
}
function summary(uid: string) {
    const mark = props.shelf?.marks.get(uid)
    if (!mark) return ""
    return [
        mark.favorite ? "♥" : "",
        statuses()[mark.status as keyof ReturnType<typeof statuses>],
        "★".repeat(mark.stars),
        ...mark.shelves,
    ]
        .filter(Boolean)
        .join(" · ")
}

function facet(field: BookFilter["field"], value: string) {
    return {
        href: "?" + new URLSearchParams({ [field]: value }),
        title: props.excludeMode
            ? tr("Исключить из выдачи", "Exclude from results")
            : t("search.addFilter") + (props.shelf?.profile?.index.ready ? `\n${t("search.excludeFilter")}` : ""),
        onClick(event: MouseEvent) {
            if (
                event.button !== 0 ||
                event.ctrlKey ||
                event.metaKey ||
                (event.altKey && !props.shelf?.profile?.index.ready)
            )
                return
            event.preventDefault()
            const exclude = event.altKey || (!!props.excludeMode && !event.shiftKey)
            emit("browse", exclude ? { field, value, exclude: true } : { field, value }, event.shiftKey || exclude)
        },
    }
}
</script>

<template>
    <section
        :class="{ covers: shelf?.grid, excluding: excludeMode }"
        data-test="books-table-root"
    >
        <div
            class="overflow-x-auto"
            data-catalog-table
            data-test="books-table-scroll"
        >
            <table
                class="bg-base-100 table overflow-hidden rounded-xl"
                data-test="books-table-table"
            >
                <thead>
                    <tr
                        class="bg-base-300/70 text-base-content"
                        data-test="books-table-header-row"
                    >
                        <th
                            v-if="shelf"
                            class="pr-0"
                        >
                            <input
                                :aria-label="tr('Выбрать страницу', 'Select page')"
                                :checked="!!books.length && books.every((b) => shelf?.selected.includes(b.uid))"
                                class="checkbox checkbox-sm"
                                type="checkbox"
                                @change="selectPage(($event.target as HTMLInputElement).checked)"
                            />
                        </th>
                        <th
                            v-for="key in columns"
                            :key="key"
                            :aria-sort="
                                order === keyOf(key)
                                    ? 'ascending'
                                    : order === '-' + keyOf(key)
                                      ? 'descending'
                                      : undefined
                            "
                            :data-test="'books-table-col-' + key"
                        >
                            <button
                                v-if="shelf?.profile?.index.ready"
                                class="cursor-pointer whitespace-nowrap hover:underline"
                                type="button"
                                @click="shelf.sortBy(keyOf(key))"
                            >
                                {{ t("table." + key) }}
                                <span :class="{ 'opacity-40': order?.replace('-', '') !== keyOf(key) }">{{
                                    order === keyOf(key) ? "↑" : order === "-" + keyOf(key) ? "↓" : "↕"
                                }}</span>
                            </button>
                            <template v-else>{{ t("table." + key) }}</template>
                        </th>
                        <th data-test="books-table-col-action">{{ t("table.action") }}</th>
                    </tr>
                </thead>
                <tbody>
                    <tr
                        v-for="book in books"
                        :key="`${book.id}-${book.file || ''}-${book.archiveFile || ''}`"
                        class="odd:bg-base-100 even:bg-base-300/30"
                        :class="{ 'opacity-70': downloadingById[String(book.id)] }"
                        data-test="books-table-row"
                    >
                        <td
                            v-if="shelf"
                            class="pr-0"
                        >
                            <input
                                :aria-label="book.title"
                                :checked="shelf.selected.includes(book.uid)"
                                class="checkbox checkbox-sm"
                                :disabled="shelf.selected.length >= 300 && !shelf.selected.includes(book.uid)"
                                type="checkbox"
                                :value="book.uid"
                                @change="selectOne(book.uid, ($event.target as HTMLInputElement).checked)"
                            />
                        </td>
                        <td
                            class="min-w-40"
                            data-test="books-table-book-title"
                        >
                            <button
                                v-if="shelf"
                                class="cursor-pointer text-left font-semibold wrap-anywhere hover:underline"
                                @click="shelf.showCard(book)"
                            >
                                <BookCover
                                    v-if="shelf.grid"
                                    class="mb-2 w-full"
                                    :uid="book.uid"
                                />
                                {{ book.title }}
                            </button>
                            <template v-else>{{ book.title }}</template>
                            <p
                                v-if="summary(book.uid)"
                                class="text-primary text-xs wrap-anywhere"
                            >
                                {{ summary(book.uid) }}
                            </p>
                        </td>
                        <td
                            class="w-1/4 min-w-52"
                            data-test="books-table-book-authors"
                        >
                            <template v-if="!IS_STANDALONE && book.authorList?.length">
                                <template
                                    v-for="(author, i) in book.authorList"
                                    :key="i"
                                >
                                    <span v-if="i">, </span>
                                    <a
                                        class="facet"
                                        v-bind="facet('author', author)"
                                    >
                                        {{ author }}
                                    </a>
                                </template>
                            </template>
                            <template v-else>{{ book.authors || "—" }}</template>
                        </td>
                        <td
                            class="w-1/6 min-w-40"
                            data-test="books-table-book-series"
                        >
                            <component
                                :is="IS_STANDALONE ? 'span' : 'a'"
                                v-if="book.series"
                                :class="{ facet: !IS_STANDALONE }"
                                v-bind="IS_STANDALONE ? {} : facet('series', book.series)"
                            >
                                {{ book.series }}<span v-if="book.seriesNo"> #{{ book.seriesNo }}</span>
                            </component>
                            <span v-else>—</span>
                        </td>
                        <td
                            class="w-1/5 max-w-60 min-w-48"
                            :class="{ truncate: IS_STANDALONE }"
                            data-test="books-table-book-genres"
                            :title="formatGenres ? formatGenres(book) : book.genre || '—'"
                        >
                            <template v-if="genreLabel">
                                <template
                                    v-for="(code, i) in book.genres.length ? book.genres : ['__no_genre__']"
                                    :key="i"
                                >
                                    <span v-if="i">, </span>
                                    <a
                                        class="facet"
                                        v-bind="facet('genre', code)"
                                    >
                                        {{ genreLabel(code) }}
                                    </a>
                                </template>
                            </template>
                            <template v-else>{{ formatGenres ? formatGenres(book) : book.genre || "—" }}</template>
                        </td>
                        <td data-test="books-table-book-lang">
                            <a
                                v-if="!IS_STANDALONE && book.lang"
                                class="facet"
                                v-bind="facet('lang', book.lang)"
                            >
                                {{ book.lang }}
                            </a>
                            <template v-else>{{ book.lang || "—" }}</template>
                        </td>
                        <td class="text-base-content/60 text-xs whitespace-nowrap">{{ book.date || "—" }}</td>
                        <td>
                            <DownloadButtons
                                v-if="book.ext?.toLowerCase() === 'fb2'"
                                :busy="downloadingById[String(book.id)]"
                                compact
                                @download="$emit('download', book, $event)"
                            />
                            <button
                                v-else
                                class="btn btn-primary btn-xs"
                                :class="downloadingById[String(book.id)] ? 'animate-pulse opacity-80' : 'btn-outline'"
                                data-test="books-table-download-btn"
                                :disabled="downloadingById[String(book.id)]"
                                @click="$emit('download', book)"
                            >
                                {{
                                    downloadingById[String(book.id)] ? t("buttons.downloading") : t("buttons.download")
                                }}
                            </button>
                        </td>
                    </tr>
                    <tr v-if="!books.length">
                        <td
                            class="text-base-content/70 p-3 text-center"
                            :colspan="shelf ? 8 : 7"
                            data-test="books-table-empty"
                        >
                            {{ t("table.noBooks") }}
                        </td>
                    </tr>
                </tbody>
            </table>
        </div>

        <TablePagination
            :currentPage="currentPage"
            :totalPages="totalPages"
            :totalResults="totalResults"
            :visibleRange="visibleRange"
            @nextPage="$emit('next-page')"
            @previousPage="$emit('previous-page')"
        />
    </section>
</template>

<style scoped>
.excluding .facet::before {
    content: "− ";
    color: var(--color-error);
    font-weight: bold;
}

.covers table {
    display: block;
}
.covers thead {
    display: none;
}
.covers tbody {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(min(100%, 195px), 1fr));
    gap: 1rem;
}
.covers tr {
    position: relative;
    display: flex;
    flex-direction: column;
    border: 1px solid var(--color-base-300);
    border-radius: 1rem;
    padding: 0.75rem;
    min-width: 0;
    background: var(--color-base-100);
}
.covers td {
    display: block;
    min-width: 0;
    max-width: 100%;
    width: 100%;
    padding: 0.2rem;
    font-size: 0.82rem;
    overflow-wrap: anywhere;
}
.covers td:first-child:not([colspan]) {
    position: absolute;
    top: 1.5rem;
    left: 1.5rem;
    width: auto;
    border-radius: 0.35rem;
    background: var(--color-base-100);
}
.covers td:nth-child(2) button {
    width: 100%;
    font-size: 0.95rem;
}
.covers td:last-child {
    margin-top: auto;
}
.facet {
    display: inline;
    cursor: pointer;
    text-align: left;
    overflow-wrap: anywhere;
    text-decoration: underline dotted color-mix(in srgb, currentColor 35%, transparent);
    text-underline-offset: 0.2em;
}
.facet:hover,
.facet:focus-visible {
    color: color-mix(in srgb, var(--color-primary) 40%, currentColor);
    text-decoration: underline;
}
</style>
