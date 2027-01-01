<script setup lang="ts">
import { useI18nState } from "../../services/i18n"

defineProps<{
    genres: Array<{ genre: string; label: string; count: number }>
    selectedGenres: string[]
    canExclude?: boolean
    hasExcludedGenres?: boolean
}>()

defineEmits<{
    (e: "toggle", genre: string): void
    (e: "exclude", genre: string): void
    (e: "clear"): void
}>()

const { t } = useI18nState()
</script>

<template>
    <div
        class="flex max-h-120 min-h-40 flex-1 flex-col"
        data-test="genre-list-root"
    >
        <header class="mb-2 flex shrink-0 items-center justify-between gap-2">
            <h2
                class="m-0 text-base font-semibold"
                data-test="genre-list-title"
            >
                {{ t("genres.title") }}
            </h2>
            <button
                class="btn btn-outline btn-primary btn-xs"
                data-test="genre-list-reset-btn"
                :disabled="!selectedGenres.length && !hasExcludedGenres"
                @click="$emit('clear')"
            >
                {{ t("genres.reset") }}
            </button>
        </header>

        <p
            class="text-base-content/70 mb-2 shrink-0 text-sm"
            data-test="genre-list-count"
        >
            {{ genres.length ? t("genres.total", { count: genres.length }) : t("genres.notFound") }}
        </p>

        <div
            class="min-h-0 flex-1 overflow-y-auto"
            data-catalog-genres
            data-test="genre-list-scroll"
        >
            <ul
                v-if="genres.length"
                class="m-0 grid list-none gap-1 p-0"
                data-test="genre-list-items"
            >
                <li
                    v-for="item in genres"
                    :key="item.genre"
                    data-test="genre-list-item"
                >
                    <div
                        class="grid cursor-pointer items-center gap-2 text-sm"
                        :class="
                            canExclude
                                ? 'grid-cols-[auto_minmax(0,1fr)_auto_auto]'
                                : 'grid-cols-[auto_minmax(0,1fr)_auto]'
                        "
                        data-test="genre-list-item-toggle"
                        @click="$emit('toggle', item.genre)"
                    >
                        <input
                            :checked="selectedGenres.some((code) => code.toLowerCase() === item.genre.toLowerCase())"
                            class="checkbox checkbox-sm"
                            data-test="genre-list-item-checkbox"
                            type="checkbox"
                            @click.stop="$emit('toggle', item.genre)"
                        />
                        <span
                            class="truncate"
                            :title="item.label || item.genre"
                            >{{ item.label || item.genre }}</span
                        >
                        <span class="text-base-content/70 tabular-nums">{{ item.count }}</span>
                        <button
                            v-if="canExclude"
                            :aria-label="t('search.exclude') + ' · ' + (item.label || item.genre)"
                            class="btn btn-xs btn-square border-error/30 hover:bg-error/15 text-base"
                            data-test="exclude-genre"
                            :title="t('search.exclude')"
                            type="button"
                            @click.stop="$emit('exclude', item.genre)"
                        >
                            −
                        </button>
                    </div>
                </li>
            </ul>
        </div>
    </div>
</template>
