<script setup lang="ts">
import DownloadButtons from "../molecules/DownloadButtons.vue"
import { computed } from "vue"
import { type Shelf, type Catalog, tr } from "../../composables/useShelf"
import { useI18nState } from "../../services/i18n"
const { shelf, catalog } = defineProps<{ shelf: Shelf; catalog: Catalog }>()
const { t } = useI18nState()
const extra = catalog.extra
const excludeMode = catalog.excludeMode
const index = computed(() => shelf.profile?.index)
const series = computed(() => catalog.activeFilters.value.find((f) => f.field === "series" && !f.exclude)?.value)
const columns = ["title", "authors", "series", "genres", "lang", "added"]
</script>
<template>
    <div class="mb-3 space-y-3">
        <div class="flex flex-wrap items-center gap-2">
            <button
                class="btn btn-sm"
                @click="catalog.resetAll"
            >
                {{ tr("Весь каталог", "Catalog") }}
            </button>
            <button
                v-if="excludeMode && index?.ready"
                class="btn btn-sm border-error/50 bg-error/10"
                @click="excludeMode = false"
            >
                {{ tr("Исключение по клику", "Click to exclude") }} ×
            </button>
            <DownloadButtons
                v-if="series"
                :busy="shelf.bundleBusy"
                :label="tr('Скачать серию', 'Download series')"
                @download="shelf.bundle(series, 1, $event)"
            />
            <div class="ml-auto flex flex-wrap gap-2">
                <select
                    :aria-label="tr('Сортировка', 'Sort')"
                    class="select select-sm w-auto"
                    :disabled="!index?.ready"
                    :value="extra.order || ''"
                    @change="catalog.update({ order: ($event.target as HTMLSelectElement).value })"
                >
                    <option value="">{{ tr("По умолчанию", "Default order") }}</option>
                    <template
                        v-for="key in columns"
                        :key="key"
                    >
                        <option
                            v-for="d in ['', '-']"
                            :key="d"
                            :value="d + key"
                        >
                            {{ t("table." + (key === "added" ? "date" : key)) }} {{ d ? "↓" : "↑" }}
                        </option>
                    </template>
                </select>
                <button
                    class="btn btn-sm"
                    @click="shelf.toggleGrid"
                >
                    {{ shelf.grid ? tr("☰ Таблица", "☰ Table") : tr("▦ Обложки", "▦ Covers") }}
                </button>
            </div>
        </div>
        <div
            v-if="shelf.selected.length || shelf.bundleBusy || shelf.more"
            class="flex flex-wrap items-center gap-2"
        >
            <template v-if="shelf.selected.length">
                <DownloadButtons
                    :busy="shelf.bundleBusy"
                    :label="tr('Скачать ZIP', 'Download ZIP') + ' · ' + shelf.selected.length"
                    @download="shelf.bundle(undefined, 1, $event)"
                />
                <button
                    class="btn btn-sm"
                    @click="shelf.select([])"
                >
                    {{ tr("Снять выделение", "Clear selection") }}
                </button>
            </template>
            <button
                v-if="shelf.more"
                class="btn btn-sm"
                :disabled="shelf.bundleBusy"
                @click="shelf.bundle(shelf.more.series, shelf.more.part, shelf.more.format)"
            >
                {{ shelf.more.series }} · {{ tr("Скачать часть", "Download part") }} {{ shelf.more.part }} /
                {{ shelf.more.parts }} · {{ shelf.more.format.toUpperCase() }}
            </button>
            <span
                v-if="shelf.bundleBusy"
                class="loading loading-spinner"
            />
        </div>
        <p
            v-if="!index?.ready"
            class="text-sm"
        >
            {{ tr("Сервер готовит расширенные фильтры", "Preparing advanced search") }}
        </p>
        <p
            v-if="shelf.error && !shelf.account && !shelf.card"
            class="text-error text-sm"
        >
            {{ shelf.error }}
        </p>
    </div>
</template>
