<script setup lang="ts">
import { ref } from "vue"
import { endpoint, tr } from "../../composables/useShelf"
defineProps<{ uid: string }>()
const failed = ref(false)
</script>
<template>
    <div class="bg-base-200 border-base-300 grid aspect-[2/3] place-items-center overflow-hidden rounded-lg border">
        <span
            v-if="failed"
            class="from-primary/15 via-primary/5 to-base-200 text-base-content/60 flex size-full flex-col items-center justify-center gap-2 bg-linear-to-br text-xs tracking-widest"
        >
            <svg
                aria-hidden="true"
                class="size-1/3"
                fill="none"
                stroke="currentColor"
                stroke-linejoin="round"
                stroke-width="1.4"
                viewBox="0 0 24 24"
            >
                <path d="M5 19V5a3 3 0 013-3h11v15H8a2 2 0 100 4h11v-4M9 2v10l3-2 3 2V2" />
            </svg>
            FB2
        </span>
        <img
            v-else
            :alt="tr('Обложка', 'Cover')"
            class="size-full object-contain"
            loading="lazy"
            :src="endpoint + 'cover/' + uid"
            @error="failed = true"
        />
    </div>
</template>
