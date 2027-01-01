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
            class="text-base-content/50 text-sm"
            >FB2</span
        >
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
