<script setup lang="ts">
import { computed, ref, watch } from "vue"
import { type Shelf, type Catalog, tr } from "../../composables/useShelf"
import { useI18nState } from "../../services/i18n"
const { shelf, catalog } = defineProps<{ shelf: Shelf; catalog: Catalog }>()
const { t } = useI18nState()
const extra = catalog.extra
const index = computed(() => shelf.profile?.index)
const profile = computed(() => shelf.profile)
const series = computed(() => catalog.activeFilters.value.find((f) => f.field === "series" && !f.exclude)?.value)
const dialog = ref<HTMLDialogElement>()
const login = ref("")
const password = ref("")
const register = ref(false)
const preset = ref("")
const filters = ref(false)
const fields = ["annotation", "publisher", "translator"] as const
const labels = computed(() => ({
    annotation: tr("Аннотация", "Annotation"),
    publisher: tr("Издательство", "Publisher"),
    translator: tr("Переводчик", "Translator"),
}))
const draft = ref<Record<string, string>>({})
const columns = ["title", "authors", "series", "genres", "lang", "added"]
watch(
    extra,
    () => {
        draft.value = Object.fromEntries(fields.map((k) => [k, extra.value[k] || ""]))
        if (fields.some((k) => extra.value[k])) filters.value = true
    },
    { immediate: true },
)
watch(
    () => shelf.account,
    (active) => {
        if (active) {
            dialog.value?.showModal()
        }
    },
)
async function signIn() {
    if (await shelf.send("login", { name: login.value, password: password.value, register: register.value })) {
        dialog.value?.close()
        if (extra.value.shelf) void catalog.reload()
    }
}
async function save() {
    if (await shelf.send("preset", { name: preset.value.trim(), query: catalog.query() })) preset.value = ""
}
function closeAccount() {
    password.value = ""
    shelf.showAccount(false)
}
function toggleMode() {
    register.value = !register.value
    shelf.showAccount()
}
function section(value: string) {
    void catalog.openQuery(value ? "shelf=" + encodeURIComponent(value) : "")
}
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
            <select
                :aria-label="tr('Новинки', 'New arrivals')"
                class="select select-sm w-auto"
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
                    class="select select-sm w-auto max-w-52"
                    :disabled="!index?.ready"
                    :value="extra.shelf || ''"
                    @change="section(($event.target as HTMLSelectElement).value)"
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
                    @click="section('feed')"
                >
                    {{ tr("Подписки", "Following") }} · {{ profile.follows?.length }}
                </button>
            </template>
            <button
                class="btn btn-sm ml-auto"
                :class="profile?.id ? 'btn-ghost' : 'btn-primary'"
                @click="shelf.showAccount()"
            >
                {{ profile?.name || tr("Вход и регистрация", "Sign in / Register") }}
            </button>
        </div>
        <div class="flex flex-wrap items-center gap-2">
            <button
                :aria-expanded="filters"
                class="btn btn-sm"
                :class="{ 'btn-active': filters }"
                @click="filters = !filters"
            >
                {{ tr("Ещё фильтры", "More filters") }} {{ filters ? "▴" : "▾" }}
            </button>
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
                v-if="extra.work"
                class="btn btn-sm"
                @click="catalog.update({ work: '' })"
            >
                {{ tr("Издания", "Editions") }} ×
            </button>
            <button
                v-if="series"
                class="btn btn-outline btn-primary btn-sm"
                :disabled="shelf.bundleBusy"
                @click="shelf.bundle(series)"
            >
                {{ tr("Скачать серию", "Download series") }}
            </button>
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
                {{ t("search.addFilter") }}.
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
                        class="join"
                    >
                        <button
                            class="btn btn-sm join-item"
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
        <div
            v-if="!filters"
            class="flex flex-wrap gap-1"
        >
            <template
                v-for="k in fields"
                :key="k"
            >
                <button
                    v-if="extra[k]"
                    class="btn btn-xs"
                    @click="catalog.update({ [k]: '' })"
                >
                    {{ labels[k] }} · {{ extra[k] }} ×
                </button>
            </template>
        </div>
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
        <div
            v-if="shelf.selected.length || shelf.bundleBusy || shelf.more"
            class="flex flex-wrap items-center gap-2"
        >
            <template v-if="shelf.selected.length">
                <button
                    class="btn btn-sm btn-primary"
                    :disabled="shelf.bundleBusy"
                    @click="shelf.bundle()"
                >
                    {{ tr("Скачать ZIP", "Download ZIP") }} · {{ shelf.selected.length }}
                </button>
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
                @click="shelf.bundle(shelf.more.series, shelf.more.part)"
            >
                {{ shelf.more.series }} · {{ tr("Скачать часть", "Download part") }} {{ shelf.more.part }} /
                {{ shelf.more.parts }}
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
        <dialog
            ref="dialog"
            class="modal"
            @close="closeAccount"
        >
            <article class="modal-box max-w-sm">
                <button
                    :aria-label="tr('Закрыть', 'Close')"
                    class="btn btn-ghost btn-circle btn-sm absolute top-3 right-3"
                    @click="dialog?.close()"
                >
                    ✕
                </button>
                <template v-if="profile?.id">
                    <h2 class="mb-4 text-xl font-bold">{{ profile.name }}</h2>
                    <button
                        class="btn btn-outline"
                        @click="
                            shelf.send('logout', {}).then((ok) => {
                                if (ok) dialog?.close()
                            })
                        "
                    >
                        {{ tr("Выйти", "Sign out") }}
                    </button>
                </template>
                <form
                    v-else
                    class="grid gap-3"
                    @submit.prevent="signIn"
                >
                    <h2 class="text-xl font-bold">
                        {{ register ? tr("Регистрация", "Register") : tr("Вход", "Sign in") }}
                    </h2>
                    <label
                        >{{ tr("Логин", "Username")
                        }}<input
                            v-model.trim="login"
                            autocomplete="username"
                            class="input w-full"
                            maxlength="32"
                            minlength="3"
                            required
                    /></label>
                    <label
                        >{{ tr("Пароль", "Password")
                        }}<input
                            v-model="password"
                            :autocomplete="register ? 'new-password' : 'current-password'"
                            class="input w-full"
                            maxlength="128"
                            minlength="10"
                            required
                            type="password"
                    /></label>
                    <p class="text-base-content/70 text-xs">
                        {{
                            tr(
                                "Логин от 3 символов без пробелов. Пароль от 10 символов. В локальной сети по HTTP используйте отдельный пароль.",
                                "Use 3–32 letters, digits or . _ - and a separate password of at least 10 characters on local HTTP.",
                            )
                        }}
                    </p>
                    <button
                        class="btn btn-primary"
                        :disabled="shelf.busy"
                    >
                        {{ register ? tr("Создать учётную запись", "Create account") : tr("Войти", "Sign in") }}
                    </button>
                    <button
                        class="btn btn-ghost"
                        type="button"
                        @click="toggleMode"
                    >
                        {{
                            register
                                ? tr("Уже есть аккаунт", "Already registered")
                                : tr("Зарегистрироваться", "Register")
                        }}
                    </button>
                </form>
                <p
                    v-if="shelf.error"
                    class="text-error mt-2"
                >
                    {{ shelf.error }}
                </p>
            </article>
            <form
                class="modal-backdrop"
                method="dialog"
            >
                <button>{{ tr("Закрыть", "Close") }}</button>
            </form>
        </dialog>
    </div>
</template>
