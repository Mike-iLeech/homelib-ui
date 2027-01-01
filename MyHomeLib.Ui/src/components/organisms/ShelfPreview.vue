<script setup lang="ts">
import { ref, watch } from "vue"
import type { Book } from "../../composables/useServerLibrary"
import { type Shelf, tr } from "../../composables/useShelf"
import { apiClient } from "../../services/apiClient"
import BookCover from "../molecules/BookCover.vue"

const { shelf, section } = defineProps<{
    shelf: Shelf
    section: "reading" | "favorites" | "want"
    title: string
    hint: string
    icon: string
    color: string
}>()
const preview = ref<{ books: Book[]; total: number }>()
const failed = ref(false)

watch(
    [
        () => shelf.profile?.id,
        () => shelf.profile?.index.ready,
        () =>
            shelf.profile?.marks
                ?.filter((m) => (section === "favorites" ? m.favorite : m.status === section))
                .map((m) => m.uid)
                .join(","),
    ],
    async ([id, ready, marked], _, onCleanup) => {
        failed.value = false
        preview.value = undefined
        if (!id || !marked) {
            preview.value = { books: [], total: 0 }
            return
        }
        if (!ready) return
        const request = new AbortController()
        onCleanup(() => request.abort())
        try {
            const params = new URLSearchParams({ shelf: section, size: "3" })
            const result = await apiClient.search(params, request.signal, true, id)
            if (!request.signal.aborted) preview.value = result
        } catch {
            if (!request.signal.aborted) failed.value = true
        }
    },
    { immediate: true },
)
</script>
<template>
    <section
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
            >
                {{ title }} <span class="text-base-content/60 text-sm">{{ preview?.total }}</span
                ><span
                    aria-hidden="true"
                    class="ml-auto"
                    >→</span
                >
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
                <span class="mt-2 line-clamp-3 text-sm leading-snug font-medium wrap-anywhere">{{ book.title }}</span>
            </button>
        </div>
        <div
            v-else
            class="text-base-content/70 grid flex-1 place-content-center px-2 py-7 text-center text-sm lg:min-h-36"
        >
            <span v-if="failed">{{ tr("Не удалось загрузить книги.", "Could not load books.") }}</span>
            <span
                v-else-if="!preview"
                class="loading loading-spinner"
            />
            <span v-else>{{ hint }}</span>
        </div>
    </section>
</template>
