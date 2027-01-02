<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { ref } from 'vue';
import { snoozeOptions, whenLabel, type SnoozeOption } from '../services/reminderSnooze';
import { localInput } from '../services/domains';
defineProps<{ disabled?: boolean; places?: { id: string; name: string }[] }>();
const emit = defineEmits<{ pick: [option: Pick<SnoozeOption, 'minutes' | 'when'>]; place: [name: string] }>();
// The menu is created when it opens, so "hoje à noite" is judged at that moment.
const opened = new Date(); const options = snoozeOptions(opened);
const picking = ref(false); const atPlace = ref(false); const chosen = ref('');
const min = localInput(new Date(Date.now() + 60000).toISOString()); const max = localInput(new Date(Date.now() + 365 * 86400000).toISOString());
function choose() { const when = new Date(chosen.value); if (chosen.value && when.getTime() > Date.now()) emit('pick', { when }); }
</script>
<template>
  <div class="reminder-snooze" role="group" aria-label="Adiar para">
    <button v-for="option in options" :key="option.key" type="button" :disabled="disabled" @click="emit('pick', option)"><span>{{ option.label }}</span><small>{{ whenLabel(option.when, opened) }}</small></button>
    <button type="button" :aria-expanded="picking ? 'true' : 'false'" @click="picking = !picking"><span>Escolher hora</span></button>
    <button v-if="places?.length" type="button" :aria-expanded="atPlace ? 'true' : 'false'" @click="atPlace = !atPlace"><span>Quando eu chegar</span></button>
    <div v-if="atPlace" class="reminder-snooze-pick"><button v-for="place in places" :key="place.id" type="button" :disabled="disabled" @click="emit('place', place.name)"><span>{{ place.name }}</span></button></div>
    <form v-if="picking" class="reminder-snooze-pick" @submit.prevent="choose"><label>Adiar até<input v-model="chosen" type="datetime-local" required :min="min" :max="max" /></label><button type="submit" class="settings-primary" :disabled="disabled">Adiar</button></form>
  </div>
</template>
<style scoped>
.reminder-snooze { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 10px; }
.reminder-snooze > button { flex-direction: column; gap: 0; min-width: 96px; }
.reminder-snooze small { color: var(--muted); font-size: .75rem; }
.reminder-snooze-pick { display: flex; flex-basis: 100%; flex-wrap: wrap; align-items: flex-end; gap: 8px; }
.reminder-snooze-pick label { flex: 1 1 200px; min-width: 0; }
</style>
