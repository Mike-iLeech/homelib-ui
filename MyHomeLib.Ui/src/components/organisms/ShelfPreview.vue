<script setup lang="ts">
import { type Shelf, tr } from "../../composables/useShelf"
import { type ShelfSection, useShelfPreview } from "../../composables/useShelfPreview"
import BookCover from "../molecules/BookCover.vue"

const { shelf, section } = defineProps<{
    shelf: Shelf
    section: ShelfSection
    title: string
    hint: string
    icon: string
    color: string
}>()
const { preview, loading, failedPage, load } = useShelfPreview(shelf, section)
</script>
<template>
    <section
        :aria-busy="loading"
        :aria-label="title"
        class="card bg-base-100 border-base-300 min-w-0 border p-5 shadow-sm"
        :data-shelf="section"
    >
        <h2 class="flex items-center gap-2 font-semibold">
            <span
                class="grid size-9 place-items-center rounded-xl"
                :class="color"
            >
                <svg
                    aria-hidden="true"
                    class="size-5"
                    fill="none"
                    stroke="currentColor"
                    stroke-linejoin="round"
                    stroke-width="1.8"
                    viewBox="0 0 24 24"
                >
                    <path :d="icon" />
                </svg>
            </span>
            <a
                v-if="shelf.profile?.id"
                class="hover:text-primary flex flex-1 items-center gap-2"
                :href="'?shelf=' + section"
                :title="tr('Открыть полку в каталоге', 'Open shelf in catalog')"
            >
                {{ title }}
                <span class="text-base-content/60 text-sm">{{ preview?.total }}</span>
                <svg
                    aria-hidden="true"
                    class="ml-auto size-4 shrink-0"
                    fill="none"
                    stroke="currentColor"
                    stroke-width="2"
                    viewBox="0 0 24 24"
                >
                    <path d="M5 19 19 5M6 5h13v13" />
                </svg>
            </a>
            <template v-else>{{ title }}</template>
        </h2>
        <div
            v-if="preview?.books.length"
            class="mt-5 grid grid-cols-3 items-start gap-3"
        >
            <button
                v-for="book in preview.books"
                :key="book.uid"
                class="hover:text-primary min-w-0 cursor-pointer text-left"
                :title="book.title"
                @click="shelf.showCard(book)"
            >
                <BookCover
                    class="shadow-sm transition-transform hover:-translate-y-1"
                    :uid="book.uid"
                />
                <span class="mt-2 line-clamp-3 min-h-15 text-sm leading-snug font-medium wrap-anywhere">{{
                    book.title
                }}</span>
            </button>
        </div>
        <div
            v-else-if="!failedPage"
            class="text-base-content/70 grid flex-1 place-content-center px-2 py-7 text-center text-sm lg:min-h-36"
        >
            <span
                v-if="!preview"
                class="loading loading-spinner"
            />
            <span v-else>{{ hint }}</span>
        </div>
        <div
            v-if="failedPage"
            class="mt-4 text-center text-sm"
            role="alert"
        >
            {{ tr("Не удалось загрузить книги.", "Could not load books.") }}
            <button
                class="link"
                @click="load(failedPage)"
            >
                {{ tr("Повторить", "Retry") }}
            </button>
        </div>
        <div
            v-if="preview && preview.totalPages > 1"
            class="mt-auto flex items-center justify-center gap-3 pt-4"
        >
            <button
                :aria-label="tr('Предыдущие книги', 'Previous books')"
                class="btn btn-circle btn-sm text-lg"
                :disabled="loading || preview.page <= 1"
                @click="load(preview.page - 1)"
            >
                ←
            </button>
            <span
                aria-live="polite"
                class="text-base-content/75 min-w-14 text-center text-sm tabular-nums"
            >
                <span
                    v-if="loading"
                    class="loading loading-spinner loading-xs"
                />
                <template v-else>{{ preview.page }} / {{ preview.totalPages }}</template>
            </span>
            <button
                :aria-label="tr('Следующие книги', 'Next books')"
                class="btn btn-circle btn-sm text-lg"
                :disabled="loading || preview.page >= preview.totalPages"
                @click="load(preview.page + 1)"
            >
                →
            </button>
        </div>
    </section>
</template>
