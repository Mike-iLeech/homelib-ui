<script setup lang="ts">
import { computed, ref } from "vue"
import { endpoint, tr } from "../../composables/useShelf"
import LibrarySettings from "./LibrarySettings.vue"

type User = { id: string; name: string; blocked: boolean }
const { owner, registrationOpen } = defineProps<{ owner: string; registrationOpen: boolean }>()
const emit = defineEmits<{ changed: [] }>()
const users = ref<User[]>()
const actions = computed(() => ({
    create: tr("Добавить читателя", "Add reader"),
    password: tr("Сменить пароль", "Change password"),
    block: tr("Заблокировать", "Block"),
    unblock: tr("Разблокировать", "Unblock"),
    open: tr("Открыть регистрацию", "Open registration"),
    close: tr("Закрыть регистрацию", "Close registration"),
}))
type Action = keyof typeof actions.value
const action = ref<Action>("create")
const target = ref<User>()
const dialog = ref<HTMLDialogElement>()
const login = ref("")
const password = ref("")
const newPassword = ref("")
const pending = ref(false)
const error = ref("")
const message = ref("")
const headers = { "X-Shelf": owner, "Content-Type": "application/json" }

async function load() {
    try {
        const response = await fetch(endpoint + "users", { headers, cache: "no-store" })
        if (!response.ok) throw new Error()
        users.value = await response.json()
    } catch {
        users.value = undefined
        message.value = tr(
            "Не удалось загрузить пользователей. Откройте профиль заново.",
            "Could not load users. Reopen the profile.",
        )
    }
}
void load()

function clearSecrets() {
    password.value = ""
    newPassword.value = ""
}
function edit(next: Action, user?: User) {
    action.value = next
    target.value = user
    login.value = ""
    error.value = ""
    message.value = ""
    clearSecrets()
    dialog.value?.showModal()
}
async function save() {
    if (pending.value) return
    pending.value = true
    error.value = ""
    try {
        const response = await fetch(endpoint + "users", {
            method: "POST",
            headers,
            body: JSON.stringify({
                action: action.value,
                id: target.value?.id,
                name: login.value,
                password: password.value,
                newPassword: newPassword.value,
            }),
        })
        if (response.status === 401)
            error.value = tr(
                "Проверьте вход и пароль администратора.",
                "Check your session and administrator password.",
            )
        else if (response.status === 409 && action.value === "create")
            error.value = tr(
                "Логин занят или изменился текущий пользователь.",
                "Name already taken or session changed.",
            )
        else if (response.status === 429)
            error.value = tr("Подождите минуту и попробуйте снова.", "Wait a minute and try again.")
        else if (!response.ok) throw new Error()
        else {
            dialog.value?.close()
            emit("changed")
            message.value = tr("Изменения сохранены.", "Changes saved.")
            await load()
        }
    } catch {
        error.value = tr(
            "Не удалось сохранить. Проверьте данные и права доступа.",
            "Could not save. Check the details and your permissions.",
        )
    } finally {
        pending.value = false
        clearSecrets()
    }
}
</script>
<template>
    <div
        class="grid min-w-0 gap-5"
        data-test="admin-panel"
    >
        <section class="grid min-w-0 gap-3">
            <h2 class="text-lg font-bold">{{ tr("Настройки приложения", "Application settings") }}</h2>
            <LibrarySettings :owner="owner" />
            <div class="flex flex-wrap items-center justify-between gap-2">
                <span class="text-sm">{{
                    registrationOpen
                        ? tr("Регистрация открыта", "Registration is open")
                        : tr("Регистрация закрыта", "Registration is closed")
                }}</span>
                <button
                    class="btn btn-sm"
                    :disabled="pending"
                    @click="edit(registrationOpen ? 'close' : 'open')"
                >
                    {{ registrationOpen ? actions.close : actions.open }}
                </button>
            </div>
        </section>
        <section class="border-base-content/15 min-w-0 border-t pt-4">
            <div class="mb-2 flex flex-wrap items-center justify-between gap-2">
                <h2 class="text-lg font-bold">
                    {{ tr("Управление пользователями", "User management") }}
                    <span class="text-base-content/60 text-sm">{{ users?.length }}</span>
                </h2>
                <button
                    class="btn btn-sm btn-primary"
                    :disabled="pending"
                    @click="edit('create')"
                >
                    {{ actions.create }}
                </button>
            </div>
            <p
                class="text-sm"
                role="status"
            >
                {{ message }}
            </p>
            <ul class="divide-base-content/10 divide-y">
                <li
                    v-for="user in users"
                    :key="user.id"
                    class="flex flex-wrap items-center justify-between gap-2 py-3"
                >
                    <div class="min-w-0">
                        <p class="font-semibold wrap-anywhere">{{ user.name }}</p>
                        <p
                            class="text-xs"
                            :class="user.blocked ? 'text-error' : 'text-base-content/70'"
                        >
                            {{
                                user.id === owner
                                    ? tr("Администратор · вы", "Administrator · you")
                                    : user.blocked
                                      ? tr("Заблокирован", "Blocked")
                                      : tr("Читатель", "Reader")
                            }}
                        </p>
                    </div>
                    <div
                        v-if="user.id !== owner"
                        class="flex flex-wrap gap-2"
                    >
                        <button
                            class="btn btn-sm"
                            :disabled="pending"
                            @click="edit('password', user)"
                        >
                            {{ actions.password }}
                        </button>
                        <button
                            class="btn btn-sm btn-outline"
                            :disabled="pending"
                            @click="edit(user.blocked ? 'unblock' : 'block', user)"
                        >
                            {{ user.blocked ? actions.unblock : actions.block }}
                        </button>
                    </div>
                </li>
            </ul>
        </section>
        <dialog
            ref="dialog"
            aria-labelledby="admin-action"
            class="modal"
            @cancel="pending && $event.preventDefault()"
            @close="clearSecrets"
        >
            <form
                class="modal-box grid max-w-sm gap-3 p-5"
                @submit.prevent="save"
            >
                <h3
                    id="admin-action"
                    class="text-lg font-bold wrap-anywhere"
                >
                    {{ actions[action] }}<template v-if="target"> · {{ target.name }}</template>
                </h3>
                <label v-if="action === 'create'"
                    >{{ tr("Логин читателя", "Reader username") }}
                    <input
                        v-model.trim="login"
                        autocomplete="section-reader username"
                        class="input w-full"
                        maxlength="32"
                        minlength="3"
                        required
                    />
                    <span class="text-xs">{{
                        tr(
                            "3–32 символа. Буквы, цифры, точка, дефис или подчёркивание.",
                            "3–32 letters, digits or . _ -",
                        )
                    }}</span>
                </label>
                <label v-if="action === 'create' || action === 'password'"
                    >{{ tr("Пароль читателя (от 10 символов)", "Reader password (10 characters minimum)") }}
                    <input
                        v-model="newPassword"
                        autocomplete="section-reader new-password"
                        class="input w-full"
                        maxlength="128"
                        minlength="10"
                        required
                        type="password"
                    />
                </label>
                <p
                    v-if="action === 'block' || action === 'password'"
                    class="text-sm"
                >
                    {{
                        tr(
                            "Все сеансы читателя завершатся. Личные данные сохранятся.",
                            "All reader sessions will end. Personal data will be preserved.",
                        )
                    }}
                </p>
                <p
                    v-if="action === 'close'"
                    class="text-sm"
                >
                    {{
                        tr(
                            "Новых читателей сможет добавлять только администратор. Каталог останется общедоступным.",
                            "Only the administrator will be able to add readers. The catalog will remain public.",
                        )
                    }}
                </p>
                <label
                    >{{ tr("Ваш пароль администратора", "Your administrator password") }}
                    <input
                        v-model="password"
                        autocomplete="section-owner current-password"
                        class="input w-full"
                        maxlength="128"
                        minlength="10"
                        required
                        type="password"
                    />
                </label>
                <p
                    v-if="error"
                    class="text-error text-sm"
                    role="alert"
                >
                    {{ error }}
                </p>
                <div class="flex flex-wrap justify-end gap-2">
                    <button
                        class="btn"
                        :disabled="pending"
                        type="button"
                        @click="dialog?.close()"
                    >
                        {{ tr("Отмена", "Cancel") }}
                    </button>
                    <button
                        class="btn btn-primary"
                        :disabled="pending"
                    >
                        {{ actions[action] }}
                    </button>
                </div>
            </form>
        </dialog>
    </div>
</template>
