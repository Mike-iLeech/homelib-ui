<script setup lang="ts">
import type { BookFilter } from "../../composables/useServerLibrary"
import { IS_STANDALONE } from "../../services/endpointStore"
import { useI18nState } from "../../services/i18n"
import TablePagination from "../molecules/TablePagination.vue"

defineProps<{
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
    (e: "download", book: any): void
    (e: "next-page"): void
    (e: "previous-page"): void
    (e: "browse", filter: BookFilter): void
}>()
const { t } = useI18nState()

function facet(field: BookFilter["field"], value: string) {
    return {
        href: "?" + new URLSearchParams({ [field]: value }),
        onClick(event: MouseEvent) {
            // Let the browser handle middle-click and modified clicks on the real link.
            if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return
            event.preventDefault()
            emit("browse", { field, value })
        },
    }
}
</script>

<template>
    <section data-test="books-table-root">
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
                        <th data-test="books-table-col-title">{{ t("table.title") }}</th>
                        <th data-test="books-table-col-authors">{{ t("table.authors") }}</th>
                        <th data-test="books-table-col-series">{{ t("table.series") }}</th>
                        <th data-test="books-table-col-genres">{{ t("table.genres") }}</th>
                        <th data-test="books-table-col-lang">{{ t("table.lang") }}</th>
                        <th data-test="books-table-col-date">{{ t("table.date") }}</th>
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
                            class="min-w-40"
                            data-test="books-table-book-title"
                        >
                            {{ book.title }}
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
                            <button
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
                            colspan="7"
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
