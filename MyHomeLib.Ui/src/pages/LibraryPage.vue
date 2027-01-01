<script lang="ts">
import { useServerLibrary } from "../composables/useServerLibrary"

// Only the standalone HTML build ships the INPX parser and browser index worker.
const useLibrary =
    import.meta.env.VITE_STANDALONE === "true"
        ? (await import("../composables/useLibraryState")).useLibraryState
        : useServerLibrary
</script>

<script setup lang="ts">
import { useLocalStorage } from "@vueuse/core"

import { nextTick, onMounted, ref, watch } from "vue"

import AccountMenu from "../components/organisms/AccountMenu.vue"
import ShelfFilters from "../components/organisms/ShelfFilters.vue"
import LibraryHome from "../components/organisms/LibraryHome.vue"
import SearchBar from "../components/molecules/SearchBar.vue"
import BookCard from "../components/organisms/BookCard.vue"
import ShelfTools from "../components/organisms/ShelfTools.vue"
import { useShelf } from "../composables/useShelf"
import BooksTable from "../components/organisms/BooksTable.vue"
import GenreSidebar from "../components/organisms/GenreSidebar.vue"
import LibraryControls from "../components/organisms/LibraryControls.vue"
import LibraryLoading from "../components/organisms/LibraryLoading.vue"
import type { DownloadFormat } from "../services/apiClient"
import type { BookFilter } from "../composables/useServerLibrary"

const home = import.meta.env.VITE_STANDALONE !== "true" && !window.location.search
const state = useLibrary(home)
const server = "browse" in state ? state : null
const shelf = server ? useShelf(server) : undefined
async function download(book: Parameters<typeof state.downloadBook>[0], format: DownloadFormat = "fb2") {
    await state.downloadBook(book, format)
    if (shelf?.profile?.id) await shelf.refresh()
}
const results = ref<HTMLElement>()

async function browse(filter: BookFilter, additive: boolean) {
    if (!server?.browse(filter, additive)) return
    await nextTick()
    results.value?.focus({ preventScroll: true })
    results.value?.scrollIntoView({ block: "start" })
}
const THEME_STORAGE_KEY = "mhl-ui-theme"
const selectedTheme = useLocalStorage<string>(THEME_STORAGE_KEY, "light")
const {
    isReady,
    isLoading,
    error,
    magnetHash,
    magnetUri,
    metadata,
    indexProgress,
    progressLabel,
    hasCache,
    lastUpdatedAt,
    isReindexing,
    resetAll,
    genreFacets,
    selectedGenres,
    toggleGenreFilter,
    clearGenreFilters,
    selectedYearFrom,
    selectedYearTo,
    availableYearRange,
    clearYearFilter,
    searchTerm,
    totalBooks,
    filteredBooks,
    totalFilteredBooks,
    downloadingById,
    currentPage,
    totalPages,
    visibleRange,
    nextPage,
    previousPage,
    formatBookGenres,
    bootstrap,
} = state

function applyTheme(theme: string) {
    document.documentElement.setAttribute("data-theme", theme)
}

function onThemeChange(theme: string) {
    selectedTheme.value = theme
}

watch(
    selectedTheme,
    (theme) => {
        applyTheme(theme)
    },
    { immediate: true },
)

onMounted(async () => {
    selectedTheme.value = selectedTheme.value === "dark" ? "dark" : "light"
    applyTheme(selectedTheme.value)
    if (shelf) await shelf.refresh()
    bootstrap()
})
</script>

<template>
    <LibraryLoading
        v-if="!isReady && !isReindexing && indexProgress.phase !== 'loading-cache'"
        data-test="library-loading"
        :error="error"
        :loading="isLoading"
        :progress="indexProgress"
        :progressLabel="progressLabel"
        :title="metadata?.title"
        @retry="bootstrap"
    >
        <AccountMenu
            v-if="server && shelf?.profile"
            :catalog="server"
            :shelf="shelf"
        />
    </LibraryLoading>

    <section
        v-else
        class="mx-auto max-w-450 p-3 md:p-5"
        data-test="library-section"
    >
        <LibraryControls
            data-test="library-controls"
            :hasCache="hasCache"
            :hash="magnetHash"
            :home="home"
            :lastUpdatedAt="lastUpdatedAt"
            :magnetUri="magnetUri"
            :metadata="metadata"
            :progress="indexProgress"
            :reindexing="isReindexing"
            :theme="selectedTheme"
            @reset="resetAll"
            @themeToggle="(enabled) => onThemeChange(enabled ? 'dark' : 'light')"
        >
            <template #account>
                <AccountMenu
                    v-if="server && shelf?.profile"
                    :catalog="server"
                    :shelf="shelf"
                />
            </template>
        </LibraryControls>
        <BookCard
            v-if="server && shelf?.card"
            :key="[shelf.card.uid, shelf.profile?.id, shelf.profile?.index.switching].join(':')"
            :book="shelf.card"
            :catalog="server"
            :shelf="shelf"
            @download="download"
        />

        <LibraryHome
            v-if="home && server && shelf"
            :catalog="server"
            :shelf="shelf"
        />
        <div
            v-else-if="isReady"
            class="grid grid-cols-1 items-start gap-4 lg:grid-cols-[auto_minmax(0,1fr)]"
            data-test="library-ready-layout"
        >
            <GenreSidebar
                :availableYearRange="availableYearRange"
                :canExclude="shelf?.profile?.index.ready"
                data-test="genre-sidebar"
                :genres="genreFacets"
                :hasExcludedGenres="server?.hasExcludedGenres.value"
                :selectedGenres="selectedGenres"
                :yearFrom="selectedYearFrom"
                :yearTo="selectedYearTo"
                @clear="clearGenreFilters"
                @clearYear="clearYearFilter"
                @exclude="(code) => server?.browse({ field: 'genre', value: code, exclude: true }, true)"
                @toggle="toggleGenreFilter"
                @yearFrom="(v) => (selectedYearFrom = v)"
                @yearTo="(v) => (selectedYearTo = v)"
            >
                <ShelfFilters
                    v-if="server && shelf"
                    :catalog="server"
                    :shelf="shelf"
                />
            </GenreSidebar>

            <div
                ref="results"
                class="card bg-base-100 border-base-300 min-w-0 scroll-mt-3 border p-4 shadow-sm"
                data-test="results-card"
                tabindex="-1"
            >
                <SearchBar
                    v-model="searchTerm"
                    data-test="search-bar"
                    :filtered="totalFilteredBooks"
                    :total="totalBooks"
                    @focusin="server?.beginSearch()"
                />

                <p
                    v-if="error"
                    class="alert alert-error mb-2"
                    data-test="app-error"
                >
                    {{ error }}
                </p>

                <ShelfTools
                    v-if="server && shelf?.profile"
                    :catalog="server"
                    :shelf="shelf"
                />
                <BooksTable
                    :aria-busy="isLoading"
                    :books="filteredBooks"
                    :class="{ 'opacity-60': isLoading }"
                    :currentPage="currentPage"
                    data-test="books-table"
                    :downloadingById="downloadingById"
                    :excludeMode="server?.excludeMode.value && shelf?.profile?.index.ready"
                    :formatGenres="formatBookGenres"
                    :genreLabel="server?.genreLabel"
                    :inert="isLoading"
                    :order="server?.extra.value.order"
                    :shelf="shelf?.profile ? shelf : undefined"
                    :totalPages="totalPages"
                    :totalResults="totalFilteredBooks"
                    :visibleRange="visibleRange"
                    @browse="browse"
                    @download="download"
                    @nextPage="nextPage"
                    @previousPage="previousPage"
                />
            </div>
        </div>

        <div
            v-else
            class="grid grid-cols-1 items-start gap-6 lg:grid-cols-[420px_1fr]"
            data-test="library-skeleton-layout"
        >
            <aside
                class="card bg-base-100 border-base-300 flex flex-col border p-3"
                data-test="sidebar-skeleton"
            >
                <div class="skeleton mb-3 h-6 w-32" />
                <div class="skeleton mb-2 h-4 w-full" />
                <div class="skeleton mb-2 h-4 w-full" />
                <div class="skeleton mb-2 h-4 w-5/6" />
                <div class="border-base-300 mt-3 border-t pt-3">
                    <div class="skeleton mb-2 h-4 w-20" />
                    <div class="skeleton mb-2 h-9 w-full" />
                    <div class="skeleton h-9 w-full" />
                </div>
            </aside>

            <div
                class="card bg-base-100 border-base-300 min-w-0 border p-4 shadow-sm"
                data-test="content-skeleton"
            >
                <div class="skeleton mb-4 h-10 w-full" />
                <div class="skeleton mb-3 h-10 w-full" />
                <div class="skeleton mb-2 h-12 w-full" />
                <div class="skeleton mb-2 h-12 w-full" />
                <div class="skeleton h-12 w-full" />
            </div>
        </div>
    </section>
</template>
