<script setup lang="ts">
import { computed, onUnmounted, ref, watch } from "vue"
import { endpoint, tr } from "../../composables/useShelf"

const { owner } = defineProps<{ owner: string }>()
type Connection = { path: string; login: string; revision: string; busy: boolean; error: string }
const current = ref<Connection>()
const path = ref("")
const credentials = ref(false)
const login = ref("")
const secret = ref("")
const password = ref("")
const pending = ref(false)
const error = ref("")
const network = computed(() => /^(\/\/|\\\\)/.test(path.value.trim()))
let timer: number | undefined
let closed = false

watch(network, (active) => {
    if (!active) credentials.value = false
})
watch(credentials, (active) => {
    if (!active) {
        login.value = ""
        secret.value = ""
    }
})
onUnmounted(() => {
    closed = true
    clearTimeout(timer)
})

async function sync(save = false) {
    const before = current.value
    pending.value = true
    error.value = ""
    try {
        const response = await fetch(endpoint + "library", {
            method: save ? "POST" : "GET",
            headers: { "X-Shelf": owner, "Content-Type": "application/json" },
            cache: "no-store",
            body: save
                ? JSON.stringify({
                      revision: before?.revision,
                      path: path.value,
                      password: password.value,
                      login: network.value && credentials.value ? login.value : "",
                      secret: network.value && credentials.value ? secret.value : "",
                  })
                : undefined,
        })
        if (closed) return
        if (response.status === 401 || response.status === 403 || response.status === 409) {
            error.value = tr(
                "Проверьте вход и пароль администратора.",
                "Check your session and administrator password.",
            )
            return
        }
        if (response.status === 429) {
            error.value = tr("Подождите минуту и попробуйте снова.", "Wait a minute and try again.")
            return
        }
        if (!response.ok) throw new Error()
        const info: Connection = await response.json()
        if (info.error === "busy") {
            error.value = tr(
                "Уже выполняется другое переключение. Ваши изменения не приняты. Откройте профиль заново.",
                "Another switch is in progress. Your changes were not applied. Reopen your profile.",
            )
            return
        }
        if (info.error === "stale") {
            error.value = tr("Настройки изменились. Откройте профиль заново.", "Settings changed. Reopen your profile.")
            return
        }
        if (!before) {
            path.value = info.path
            login.value = info.login
            credentials.value = !!info.login
        }
        current.value = info
        if (info.busy) {
            if (!closed) timer = window.setTimeout(() => sync(), 3000)
        } else if (info.error) {
            error.value = tr(
                "Переключение не удалось. Проверьте путь, доступ, INPX, ZIP и место на диске.",
                "Switch failed. Check path, access, INPX, ZIP files and disk space.",
            )
        } else if (before && (before.busy || before.revision !== info.revision)) {
            window.location.reload()
        }
    } catch {
        if (before?.busy && !closed) timer = window.setTimeout(() => sync(), 3000)
        else error.value = tr("Помощник управления библиотекой недоступен.", "Library manager unavailable.")
    } finally {
        if (save) {
            secret.value = ""
            password.value = ""
        }
        pending.value = false
    }
}
void sync()
</script>

<template>
    <details
        class="border-base-content/15 rounded-xl border p-3"
        data-test="library-settings"
    >
        <summary class="cursor-pointer font-semibold">{{ tr("Подключение библиотеки", "Library connection") }}</summary>
        <p
            v-if="current"
            class="text-base-content/70 mt-2 text-sm wrap-anywhere"
        >
            {{ tr("Сейчас", "Current") }} · {{ current.path }}
        </p>
        <p
            v-if="current?.busy"
            class="mt-3 text-sm"
            role="status"
        >
            {{
                tr(
                    "Проверяем папку и строим индекс. Можно закрыть профиль. При переключении сайт ненадолго перезапустится.",
                    "Checking files and indexing. You can close the profile. The site will restart briefly when switching.",
                )
            }}
        </p>
        <form
            v-else-if="current"
            class="mt-3 grid gap-3"
            @submit.prevent="sync(true)"
        >
            <label
                >{{ tr("Папка на сервере или в сети", "Server folder or SMB share") }}
                <input
                    v-model.trim="path"
                    class="input w-full"
                    maxlength="2048"
                    placeholder="/srv/books или //NAS/Books"
                    required
                />
            </label>
            <template v-if="network">
                <label class="flex items-center gap-2"
                    ><input
                        v-model="credentials"
                        class="checkbox checkbox-sm"
                        type="checkbox"
                    />
                    {{ tr("Использовать логин и пароль SMB", "Use SMB credentials") }}</label
                >
                <template v-if="credentials">
                    <label
                        >{{ tr("Логин SMB", "SMB username") }}
                        <input
                            v-model.trim="login"
                            autocomplete="section-share username"
                            class="input w-full"
                            maxlength="256"
                            pattern="[^,]+"
                            required
                        />
                    </label>
                    <label
                        >{{ tr("Пароль SMB", "SMB password") }}
                        <input
                            v-model="secret"
                            autocomplete="section-share current-password"
                            class="input w-full"
                            maxlength="512"
                            pattern="[^,]+"
                            required
                            type="password"
                        />
                    </label>
                    <p class="text-sm">
                        {{
                            tr(
                                "Введите пароль заново. Запятые не поддерживаются. Администраторы Docker могут видеть пароль в параметрах тома.",
                                "Re-enter the password. Commas are unsupported. Docker administrators can see the password in volume options.",
                            )
                        }}
                    </p>
                </template>
                <p
                    v-else
                    class="text-sm"
                >
                    {{ tr("Гостевой доступ SMB", "Guest SMB access") }}
                </p>
            </template>
            <label
                >{{ tr("Пароль администратора MyHomeLib", "MyHomeLib administrator password") }}
                <input
                    v-model="password"
                    autocomplete="section-admin current-password"
                    class="input w-full"
                    maxlength="128"
                    required
                    type="password"
                />
            </label>
            <p class="text-base-content/75 text-sm">
                {{
                    tr(
                        "Используйте HTTPS или доверенную сеть. Новая папка подключится только для чтения после проверки и индексации.",
                        "Use HTTPS or a trusted network. The new folder will be connected read-only after validation and indexing.",
                    )
                }}
            </p>
            <button
                class="btn btn-primary"
                :disabled="pending"
                type="submit"
            >
                {{ tr("Проверить и подключить", "Check and connect") }}
            </button>
        </form>
        <p
            v-if="error"
            class="text-error mt-2 text-sm"
            role="alert"
        >
            {{ error }}
        </p>
    </details>
</template>
