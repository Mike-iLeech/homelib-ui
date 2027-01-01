<script setup lang="ts">
import { computed, ref, watch } from "vue"
import { type Shelf, type Catalog, tr } from "../../composables/useShelf"
import { type BookFilter, splitSearchTerm } from "../../composables/useServerLibrary"
import { useI18nState } from "../../services/i18n"
const { shelf, catalog } = defineProps<{ shelf: Shelf; catalog: Catalog }>()
const { t } = useI18nState()
const extra = catalog.extra
const excludeMode = catalog.excludeMode
const index = computed(() => shelf.profile?.index)
const profile = computed(() => shelf.profile)
const preset = ref("")
const filters = ref(false)
const fields = ["annotation", "publisher", "translator"] as const
const labels = computed(() => ({
    annotation: tr("Аннотация", "Annotation"),
    publisher: tr("Издательство", "Publisher"),
    translator: tr("Переводчик", "Translator"),
}))
const draft = ref<Record<string, string>>({})
watch(
    extra,
    () => {
        draft.value = Object.fromEntries(fields.map((k) => [k, extra.value[k] || ""]))
        if (fields.some((k) => extra.value[k])) filters.value = true
    },
    { immediate: true },
)
async function save() {
    if (await shelf.send("preset", { name: preset.value.trim(), query: catalog.query() })) preset.value = ""
}

const chips = computed(() => {
    const { searchTerm, selectedYearFrom: from, selectedYearTo: to } = catalog
    const result: { label: string; remove: () => void; filter?: BookFilter }[] = catalog.activeFilters.value.map(
        (f) => ({
            label:
                (f.exclude ? "− " : "") +
                t("search." + f.field) +
                " · " +
                (f.field === "genre" ? catalog.genreLabel(f.value) : f.value),
            filter: f,
            remove: () => catalog.removeFilter(f),
        }),
    )
    function add(label: string, remove: () => void, filter?: BookFilter) {
        result.push({ label, remove, filter })
    }
    const { text, lang } = splitSearchTerm(searchTerm.value)
    function replaceTerm(value: string) {
        catalog.beginSearch()
        searchTerm.value = value
    }
    if (text) add(tr("Поиск", "Search") + " · " + text, () => replaceTerm(lang ? "lang:" + lang : ""))
    if (lang) add(t("search.lang") + " · " + lang, () => replaceTerm(text), { field: "lang", value: lang })
    if (from.value || to.value)
        add(t("yearRange.title") + " · " + (from.value || "…") + "–" + (to.value || "…"), catalog.clearYearFilter)
    const { days, shelf: section, work, unique } = extra.value
    if (days) add(tr("Новинки за " + days + " дн.", "Last " + days + " days"), () => catalog.update({ days: "" }))
    if (section)
        add(tr("Полка", "Shelf") + " · " + (shelf.options[section as keyof typeof shelf.options] || section), () =>
            catalog.update({ shelf: "" }),
        )
    if (unique) add(tr("Скрыть дубли", "Hide duplicates"), () => catalog.update({ unique: "" }))
    if (work) add(tr("Издания", "Editions") + " · " + work, () => catalog.update({ work: "" }))
    for (const key of fields)
        if (extra.value[key]) add(labels.value[key] + " · " + extra.value[key], () => catalog.update({ [key]: "" }))
    return result
})
</script>
<template>
    <div class="border-base-300 mb-3 grid min-w-0 gap-3 border-b pb-3">
        <div
            v-if="chips.length"
            class="flex min-w-0 flex-wrap gap-1.5"
        >
            <div
                v-for="(chip, i) in chips"
                :key="i"
                class="join max-w-full"
            >
                <button
                    v-if="chip.filter && index?.ready"
                    :aria-label="t(chip.filter.exclude ? 'search.include' : 'search.exclude') + ' · ' + chip.label"
                    class="btn btn-sm join-item border-base-300 h-auto shrink-0 px-2 text-base"
                    :class="chip.filter.exclude ? 'hover:bg-primary/10' : 'hover:bg-error/10'"
                    data-test="invert-filter"
                    :title="t(chip.filter.exclude ? 'search.include' : 'search.exclude')"
                    @click="catalog.browse({ ...chip.filter, exclude: !chip.filter.exclude }, true)"
                >
                    {{ chip.filter.exclude ? "+" : "−" }}
                </button>
                <button
                    class="btn btn-sm join-item border-primary/30 bg-primary/10 hover:bg-primary/20 text-base-content h-auto min-w-0 py-1 text-left whitespace-normal"
                    :class="{ '!border-error !bg-error/10': chip.filter?.exclude }"
                    data-test="active-filter"
                    :title="t('search.removeFilter')"
                    @click="chip.remove"
                >
                    <span class="min-w-0 wrap-anywhere"
                        ><span class="sr-only">{{ t("search.removeFilter") }} </span>{{ chip.label }}</span
                    >
                    <span aria-hidden="true">×</span>
                </button>
            </div>
        </div>
        <button
            class="btn btn-sm border-primary/40 bg-primary/10 text-base-content hover:bg-primary/20"
            data-test="reset-filters"
            :disabled="!chips.length && !excludeMode"
            @click="catalog.resetFilters"
        >
            {{ tr("Сбросить фильтры", "Reset filters") }}
        </button>
        <button
            v-if="index?.ready"
            :aria-pressed="excludeMode"
            class="btn btn-sm"
            :class="{ 'border-error/50 bg-error/10': excludeMode }"
            data-test="exclude-mode"
            @click="excludeMode = !excludeMode"
        >
            <span aria-hidden="true">{{ excludeMode ? "✓" : "−" }}</span>
            {{ tr("Исключать по клику", "Click to exclude") }}
        </button>
        <div
            class="bg-base-200 rounded-xl p-3 text-xs"
            data-test="filter-shortcuts"
        >
            <p class="mb-2 font-semibold">
                {{ tr("Клик по автору, серии, жанру или языку", "Click an author, series, genre or language") }}
            </p>
            <dl class="grid grid-cols-[auto_1fr] items-center gap-x-3 gap-y-1.5">
                <dt>{{ tr("Клик", "Click") }}</dt>
                <dd>
                    {{
                        excludeMode && index?.ready
                            ? tr("Исключить значение", "Exclude this value")
                            : tr("Только этот фильтр", "Use only this filter")
                    }}
                </dd>
                <dt><kbd class="kbd kbd-xs">Shift</kbd> + {{ tr("клик", "click") }}</dt>
                <dd>{{ tr("Добавить фильтр", "Add a filter") }}</dd>
                <template v-if="index?.ready">
                    <dt><kbd class="kbd kbd-xs">Alt</kbd> + {{ tr("клик", "click") }}</dt>
                    <dd>{{ tr("Исключить значение", "Exclude this value") }}</dd>
                </template>
                <dt>
                    <kbd class="kbd kbd-xs">Ctrl</kbd> + {{ tr("клик", "click") }}<br />{{
                        tr("или средняя кнопка", "or middle click")
                    }}
                </dt>
                <dd>{{ tr("Открыть в новой вкладке", "Open in a new tab") }}</dd>
            </dl>
        </div>
        <div
            v-if="profile"
            class="grid min-w-0 gap-2"
        >
            <select
                :aria-label="tr('Новинки', 'New arrivals')"
                class="select select-sm w-full"
                :disabled="!index?.ready"
                :value="extra.days || ''"
                @change="catalog.update({ days: ($event.target as HTMLSelectElement).value })"
            >
                <option value="">{{ tr("Новинки · всё время", "Added · all time") }}</option>
                <option value="1">{{ tr("За сутки", "Last 24 hours") }}</option>
                <option value="7">{{ tr("За неделю", "Last 7 days") }}</option>
                <option value="30">{{ tr("За 30 дней", "Last 30 days") }}</option>
            </select>
            <template v-if="profile?.id">
                <select
                    :aria-label="tr('Моя полка', 'My shelf')"
                    class="select select-sm w-full"
                    :disabled="!index?.ready"
                    :value="extra.shelf || ''"
                    @change="catalog.update({ shelf: ($event.target as HTMLSelectElement).value })"
                >
                    <option value="">{{ tr("Моя полка", "My shelf") }}</option>
                    <option
                        v-for="(label, key) in shelf.options"
                        :key="key"
                        :value="key"
                    >
                        {{ label }}
                    </option>
                </select>
                <button
                    class="btn btn-sm"
                    :class="{ 'btn-primary': extra.shelf === 'feed' }"
                    :disabled="!index?.ready"
                    @click="catalog.openQuery('shelf=feed')"
                >
                    {{ tr("Подписки", "Following") }} · {{ profile.follows?.length }}
                </button>
            </template>
            <div
                v-if="extra.shelf === 'feed' && profile?.id"
                class="flex flex-wrap gap-2 text-sm"
            >
                <p class="w-full">
                    {{
                        tr(
                            "Здесь появятся книги, добавленные после подписки. Подписаться на автора можно в карточке книги.",
                            "New books appear here after you follow an author on a book card.",
                        )
                    }}
                </p>
                <button
                    v-for="name in profile.follows"
                    :key="name"
                    class="btn btn-xs"
                    :title="tr('Отписаться', 'Unfollow')"
                    @click="shelf.follow(name)"
                >
                    {{ name }} ×
                </button>
            </div>
            <label class="inline-flex items-center gap-2 text-sm"
                ><input
                    :checked="extra.unique === '1'"
                    class="checkbox checkbox-sm"
                    :disabled="!index?.ready"
                    type="checkbox"
                    @change="catalog.update({ unique: extra.unique ? '' : '1' })"
                />{{ tr("Скрыть дубли", "Hide duplicates") }}</label
            >
            <button
                :aria-expanded="filters"
                class="btn btn-sm"
                :class="{ 'btn-active': filters }"
                @click="filters = !filters"
            >
                {{ tr("Ещё фильтры", "More filters") }} {{ filters ? "▴" : "▾" }}
            </button>
            <div
                v-if="filters"
                class="bg-base-200 space-y-3 rounded-xl p-3"
            >
                <form
                    class="flex flex-wrap gap-2"
                    @submit.prevent="catalog.update({ ...draft })"
                >
                    <input
                        v-for="key in fields"
                        :key="key"
                        v-model="draft[key]"
                        :aria-label="labels[key]"
                        class="input input-sm min-w-36 flex-1"
                        maxlength="150"
                        :placeholder="labels[key]"
                    />
                    <button
                        class="btn btn-primary btn-sm"
                        :disabled="!index?.ready"
                    >
                        {{ tr("Применить", "Apply") }}
                    </button>
                </form>
                <p
                    v-if="index"
                    class="text-base-content/70 text-xs"
                >
                    {{ tr("Проверено описаний FB2", "FB2 descriptions checked") }} · {{ index.checked }} /
                    {{ index.total }} · {{ tr("без данных", "unavailable") }} {{ index.skipped }}
                </p>
                <p class="text-base-content/70 text-xs">
                    {{ tr("Адрес страницы сохраняет условия поиска.", "The address includes your search filters.") }}
                </p>
                <template v-if="profile?.id">
                    <form
                        class="flex flex-wrap gap-2"
                        @submit.prevent="save"
                    >
                        <input
                            v-model="preset"
                            class="input input-sm min-w-32 flex-1"
                            maxlength="200"
                            :placeholder="tr('Название запроса', 'Search name')"
                            required
                        />
                        <button
                            class="btn btn-outline btn-sm"
                            :disabled="shelf.busy || !preset.trim()"
                        >
                            {{ tr("Сохранить поиск", "Save search") }}
                        </button>
                    </form>
                    <div class="flex flex-wrap gap-2">
                        <div
                            v-for="p in profile.presets"
                            :key="p.name"
                            class="join max-w-full"
                        >
                            <button
                                class="btn btn-sm join-item h-auto min-w-0 py-1 wrap-anywhere whitespace-normal"
                                @click="catalog.openQuery(p.query)"
                            >
                                {{ p.name }}
                            </button>
                            <button
                                :aria-label="tr('Удалить ', 'Delete ') + p.name"
                                class="btn btn-sm join-item"
                                @click="shelf.send('preset', { name: p.name, remove: true })"
                            >
                                ×
                            </button>
                        </div>
                    </div>
                </template>
            </div>
        </div>
    </div>
</template>
