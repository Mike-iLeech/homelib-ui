<script setup lang="ts">
import { computed, ref, watch } from "vue"
import { type Shelf, type Catalog, tr } from "../../composables/useShelf"
import ProfileCard from "./ProfileCard.vue"
import AdminPanel from "./AdminPanel.vue"
const { shelf, catalog } = defineProps<{ shelf: Shelf; catalog: Catalog }>()
const extra = catalog.extra
const profile = computed(() => shelf.profile)
const dialog = ref<HTMLDialogElement>()
const login = ref("")
const password = ref("")
const register = ref(false)
const admin = ref(false)
watch(
    () => profile.value?.id,
    () => {
        admin.value = false
    },
)
watch(
    () => profile.value?.registrationOpen,
    (open) => {
        if (open === false) register.value = false
    },
)
function switchTab(event: KeyboardEvent) {
    if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return
    event.preventDefault()
    admin.value = event.key === "End" || (event.key !== "Home" && !admin.value)
    const tabs = (event.currentTarget as HTMLElement).querySelectorAll("button")
    tabs[Number(admin.value)]?.focus()
}
watch(
    () => shelf.account && dialog.value,
    (active) => {
        if (active) {
            active.showModal()
            if (profile.value?.id) void shelf.refresh()
        }
    },
)
async function signIn() {
    if (await shelf.send("login", { name: login.value, password: password.value, register: register.value })) {
        dialog.value?.close()
        if (extra.value.shelf) void catalog.reload()
    }
}
function closeAccount() {
    password.value = ""
    admin.value = false
    shelf.showAccount(false)
}
function toggleMode() {
    register.value = !register.value
    shelf.showAccount()
}
</script>
<template>
    <button
        class="btn btn-sm border-primary/25 bg-primary/10 text-base-content rounded-full px-2"
        data-test="account-button"
        :title="profile?.name || tr('Вход и регистрация', 'Sign in / Register')"
        @click="shelf.showAccount()"
    >
        <svg
            aria-hidden="true"
            class="size-5"
            fill="none"
            stroke="currentColor"
            stroke-width="1.8"
            viewBox="0 0 24 24"
        >
            <circle
                cx="12"
                cy="8"
                r="4"
            />
            <path d="M4 21a8 7 0 0 1 16 0" />
        </svg>
        <span class="max-w-32 truncate">{{ profile?.name || tr("Войти", "Sign in") }}</span>
    </button>
    <dialog
        ref="dialog"
        :aria-label="profile?.id ? tr('Профиль', 'Profile') : tr('Вход и регистрация', 'Sign in / Register')"
        class="modal"
        @close="closeAccount"
    >
        <article
            class="modal-box p-4 sm:p-6"
            :class="profile?.id ? 'max-w-xl' : 'max-w-sm'"
        >
            <button
                :aria-label="tr('Закрыть', 'Close')"
                class="btn btn-ghost btn-circle btn-sm absolute top-3 right-3"
                @click="dialog?.close()"
            >
                ✕
            </button>
            <template v-if="profile?.id">
                <template v-if="shelf.account">
                    <div
                        v-if="profile.registeredUsers != null"
                        :aria-label="tr('Профиль', 'Profile')"
                        class="tabs tabs-border mr-7 mb-4"
                        role="tablist"
                        @keydown="switchTab"
                    >
                        <button
                            v-for="(label, i) in [
                                tr('Мой профиль', 'My profile'),
                                tr('Администрирование', 'Administration'),
                            ]"
                            :id="'account-tab-' + i"
                            :key="i"
                            aria-controls="account-panel"
                            :aria-selected="admin === !!i"
                            class="tab px-2 font-semibold"
                            :class="{ 'tab-active': admin === !!i }"
                            role="tab"
                            :tabindex="admin === !!i ? 0 : -1"
                            @click="admin = !!i"
                        >
                            {{ label }}
                        </button>
                    </div>
                    <div
                        id="account-panel"
                        :aria-labelledby="profile.registeredUsers != null ? 'account-tab-' + Number(admin) : undefined"
                        :role="profile.registeredUsers != null ? 'tabpanel' : undefined"
                    >
                        <AdminPanel
                            v-if="admin && profile.registeredUsers != null"
                            :key="profile.id"
                            :owner="profile.id"
                            :registrationOpen="profile.registrationOpen !== false"
                            @changed="shelf.refresh()"
                        />
                        <ProfileCard
                            v-else
                            :key="profile.id"
                            :shelf="shelf"
                        />
                    </div>
                </template>
                <button
                    class="btn btn-outline btn-sm mt-5"
                    :disabled="shelf.busy"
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
                    v-if="profile?.registrationOpen !== false"
                    class="btn btn-ghost"
                    type="button"
                    @click="toggleMode"
                >
                    {{ register ? tr("Уже есть аккаунт", "Already registered") : tr("Зарегистрироваться", "Register") }}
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
</template>
