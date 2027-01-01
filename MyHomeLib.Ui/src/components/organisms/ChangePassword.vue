<script setup lang="ts">
import { ref } from "vue"
import { type Shelf, tr } from "../../composables/useShelf"

const { shelf } = defineProps<{ shelf: Shelf }>()
const form = ref<HTMLFormElement>()
const error = ref("")
const saved = ref(false)

function clearFeedback() {
    error.value = ""
    saved.value = false
}

function onToggle(event: Event) {
    if ((event.target as HTMLDetailsElement).open) return
    form.value?.reset()
    clearFeedback()
}

async function save() {
    if (!form.value || shelf.busy) return
    const fields = new FormData(form.value)
    const password = fields.get("password")
    const newPassword = fields.get("newPassword")
    saved.value = false
    if (newPassword !== fields.get("confirm")) {
        error.value = tr("Новые пароли не совпадают.", "The new passwords do not match.")
        return
    }
    if (password === newPassword) {
        error.value = tr("Новый пароль должен отличаться от текущего.", "Choose a different password.")
        return
    }
    error.value = ""
    saved.value = await shelf.send("password", { password, newPassword }, error)
    form.value?.reset()
}
</script>

<template>
    <details
        class="border-base-content/15 rounded-xl border p-3"
        data-test="change-password"
        @toggle="onToggle"
    >
        <summary class="cursor-pointer font-semibold">{{ tr("Сменить пароль", "Change password") }}</summary>
        <form
            ref="form"
            class="mt-3 grid gap-3"
            @input="clearFeedback"
            @submit.prevent="save"
        >
            <input
                autocomplete="username"
                name="username"
                type="hidden"
                :value="shelf.profile?.name"
            />
            <label
                v-for="[name, label] in [
                    ['password', tr('Текущий пароль', 'Current password')],
                    ['newPassword', tr('Новый пароль', 'New password')],
                    ['confirm', tr('Повторите новый пароль', 'Confirm new password')],
                ]"
                :key="name"
                >{{ label }}
                <input
                    :autocomplete="name === 'password' ? 'current-password' : 'new-password'"
                    class="input w-full"
                    :disabled="shelf.busy"
                    maxlength="128"
                    minlength="10"
                    :name="name"
                    required
                    type="password"
                />
            </label>
            <p class="text-base-content/75 text-sm">
                {{
                    tr(
                        "От 10 до 128 символов. На других устройствах потребуется войти заново.",
                        "Use 10–128 characters. You will need to sign in again on other devices.",
                    )
                }}
            </p>
            <p
                v-if="error"
                class="text-error text-sm"
                role="alert"
            >
                {{ error }}
            </p>
            <p
                v-if="saved"
                class="text-success text-sm"
                role="status"
            >
                {{ tr("Пароль изменён.", "Password changed.") }}
            </p>
            <button
                class="btn btn-primary"
                :disabled="shelf.busy"
                type="submit"
            >
                {{ tr("Сохранить пароль", "Save password") }}
            </button>
        </form>
    </details>
</template>
