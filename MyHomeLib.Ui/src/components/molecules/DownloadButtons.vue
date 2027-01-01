<script setup lang="ts">
import type { DownloadFormat } from "../../services/apiClient"
import { useI18nState } from "../../services/i18n"

defineProps<{ label?: string; busy?: boolean; compact?: boolean }>()
defineEmits<{ download: [format: DownloadFormat] }>()
const { t } = useI18nState()
const formats = ["fb2", "epub"] as const
</script>

<template>
    <div
        :aria-busy="!!busy"
        :aria-label="label || t('buttons.download')"
        class="inline-flex flex-wrap items-center justify-center gap-1.5"
        role="group"
    >
        <span
            v-if="!compact"
            class="text-sm font-medium"
            >{{ label || t("buttons.download") }}</span
        >
        <div class="join">
            <button
                v-for="format in formats"
                :key="format"
                :aria-label="(label || t('buttons.download')) + ' ' + format.toUpperCase()"
                class="btn join-item btn-outline btn-primary"
                :class="[compact ? 'btn-xs' : 'btn-sm', { 'animate-pulse': busy }]"
                :data-test="compact && format === 'fb2' ? 'books-table-download-btn' : 'download-' + format"
                :disabled="busy"
                type="button"
                @click="$emit('download', format)"
            >
                {{ format.toUpperCase() }}
            </button>
        </div>
    </div>
</template>
