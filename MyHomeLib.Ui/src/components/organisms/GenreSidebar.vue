<script setup lang="ts">
import { useLocalStorage } from "@vueuse/core"
import { tr } from "../../composables/useShelf"

import GenreList from "../molecules/GenreList.vue"
import YearRangeFilter from "../molecules/YearRangeFilter.vue"

const mobile = window.matchMedia("(max-width: 1023px)").matches
const isCollapsed = useLocalStorage(mobile ? "homelib.filters.mobile" : "homelib.filters.collapsed", mobile)

defineProps<{
    genres: Array<{ genre: string; label: string; count: number }>
    selectedGenres: string[]
    canExclude?: boolean
    hasExcludedGenres?: boolean
    yearFrom: number | null
    yearTo: number | null
    availableYearRange: { min: number; max: number } | null
}>()

defineEmits<{
    (e: "toggle", genre: string): void
    (e: "exclude", genre: string): void
    (e: "clear"): void
    (e: "yearFrom", value: number | null): void
    (e: "yearTo", value: number | null): void
    (e: "clearYear"): void
}>()

function toggleCollapse() {
    isCollapsed.value = !isCollapsed.value
}
</script>

<template>
    <aside
        class="card bg-base-100 border-base-300 flex flex-col border p-2 lg:sticky lg:top-3 lg:max-h-[calc(100dvh-1.5rem)]"
        :class="isCollapsed ? 'lg:w-14' : 'lg:w-84'"
        data-test="genre-sidebar-root"
    >
        <button
            aria-controls="library-filters"
            :aria-expanded="!isCollapsed"
            class="btn btn-ghost justify-between px-2"
            data-test="genre-sidebar-toggle-btn"
            :title="isCollapsed ? tr('Показать фильтры', 'Show filters') : tr('Свернуть фильтры', 'Collapse filters')"
            @click="toggleCollapse"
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
                <path d="M3 7h3m5 0h10M3 17h10m5 0h3" />
                <circle
                    cx="8.5"
                    cy="7"
                    r="2.5"
                />
                <circle
                    cx="15.5"
                    cy="17"
                    r="2.5"
                />
            </svg>
            <span
                class="mr-auto text-base font-semibold"
                :class="{ 'lg:sr-only': isCollapsed }"
                >{{ tr("Фильтры", "Filters") }}</span
            >
            <span
                aria-hidden="true"
                :class="{ 'lg:hidden': isCollapsed }"
                >{{ isCollapsed ? "+" : "−" }}</span
            >
        </button>
        <div
            v-show="!isCollapsed"
            id="library-filters"
            class="overflow-y-auto p-2"
            data-catalog-sidebar
            data-test="genre-sidebar-content"
        >
            <slot />
            <div
                v-if="availableYearRange"
                class="border-base-300 mb-3 shrink-0 border-b pb-3"
                data-test="year-filter-section"
            >
                <YearRangeFilter
                    :availableRange="availableYearRange"
                    data-test="year-range-filter"
                    :yearFrom="yearFrom"
                    :yearTo="yearTo"
                    @clear="$emit('clearYear')"
                    @yearFrom="(v) => $emit('yearFrom', v)"
                    @yearTo="(v) => $emit('yearTo', v)"
                />
            </div>
            <GenreList
                :canExclude="canExclude"
                data-test="genre-list"
                :genres="genres"
                :hasExcludedGenres="hasExcludedGenres"
                :selectedGenres="selectedGenres"
                @clear="$emit('clear')"
                @exclude="(g) => $emit('exclude', g)"
                @toggle="(g) => $emit('toggle', g)"
            />
        </div>
    </aside>
</template>
