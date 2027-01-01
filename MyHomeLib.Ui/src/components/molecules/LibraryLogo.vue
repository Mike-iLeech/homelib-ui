<script setup lang="ts">
import { IS_STANDALONE } from "../../services/endpointStore"
import { useI18nState } from "../../services/i18n"
const { t } = useI18nState()
</script>
<template>
    <h1 class="font-bold tracking-tight">
        <a
            class="inline-flex items-center gap-[0.24em]"
            :href="IS_STANDALONE ? '#' : './'"
        >
            <svg
                aria-hidden="true"
                class="text-primary size-[1.14em]"
                fill="currentColor"
                viewBox="0 0 48 48"
            >
                <path d="M3 9Q13 7 22.5 14V41Q14 35 3 36Z" />
                <path
                    d="M45 9Q35 7 25.5 14V41Q34 35 45 36Z"
                    opacity=".7"
                />
                <path d="M31 7L38 5V24L34.5 21L31 25Z" />
            </svg>
            {{ t("app.title") }}
        </a>
    </h1>
</template>
