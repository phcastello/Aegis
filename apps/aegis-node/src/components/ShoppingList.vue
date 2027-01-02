<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import { remindersApi, type Reminder, type ReminderItem } from '../services/domains';
import { applyShopping, flushQueue, loadList, loadQueue, saveList, saveQueue, type ShoppingOp } from '../services/shoppingQueue';
// The shopping list at the top of Lembretes. Ticks are applied at once, kept on the phone and sent later; they go by item text.
// `loaded` is true once the server's answer for the whole screen is in; until then (or when it never comes) the last list kept on the phone is shown.
const props = defineProps<{ list: Reminder | null; loaded: boolean; stale: boolean }>();
const emit = defineEmits<{ changed: [] }>();
const queue = ref<ShoppingOp[]>(loadQueue());
const draft = ref(''); const notice = ref<string | null>(null);
const kept = ref<ReminderItem[]>(loadList());
watch(() => [props.loaded, props.list] as const, ([loaded, list]) => { if (loaded) { kept.value = list?.items ?? []; saveList(kept.value); } }, { immediate: true });
const shown = computed<ReminderItem[]>(() => applyShopping(props.loaded ? props.list?.items ?? [] : kept.value, queue.value));
const pending = computed(() => shown.value.filter(i => !i.done).length);
const hasDone = computed(() => shown.value.some(i => i.done));
const visible = computed(() => shown.value.length > 0 || queue.value.length > 0);
let flushing = false, timer: ReturnType<typeof setInterval> | null = null;
async function flush() {
  if (flushing || !queue.value.length) return; flushing = true; let again = false;
  try {
    const sent = [...queue.value], before = sent.length;
    const left = await flushQueue(sent, op => remindersApi('shopping', { action: op.action, ...(op.item === undefined ? {} : { items: [op.item] }) }));
    queue.value = [...left, ...queue.value.slice(before)]; // ops added while this was sending stay
    saveQueue(queue.value);
    kept.value = applyShopping(kept.value, sent.slice(0, before - left.length)); saveList(kept.value); // what went out is part of the list kept on the phone
    notice.value = left.length ? 'Sem conexão. Os itens ficam no aparelho e sobem quando a internet voltar.' : null;
    if (left.length < before) emit('changed');
    again = left.length === 0 && queue.value.length > 0;
  } finally { flushing = false; }
  if (again) void flush(); // an op added during the send goes now
}
function send(op: ShoppingOp) { queue.value = [...queue.value, op]; saveQueue(queue.value); void flush(); }
function toggle(item: ReminderItem) { send({ action: item.done ? 'untick' : 'tick', item: item.text }); }
function add() { const text = draft.value.trim(); if (!text) return; send({ action: 'add', item: text.slice(0, 80) }); draft.value = ''; }
watch(() => props.list, () => { if (!queue.value.length) notice.value = null; });
onMounted(() => { window.addEventListener('online', flush); void flush(); timer = setInterval(() => void flush(), 15000); });
onUnmounted(() => { window.removeEventListener('online', flush); if (timer !== null) clearInterval(timer); });
</script>
<template>
  <div v-if="visible" class="settings-group shopping-list" data-section="shopping">
    <h3 class="settings-group-title">Lista de compras <span v-if="shown.length">({{ pending }} de {{ shown.length }} faltam)</span></h3>
    <p v-if="notice" class="settings-note" role="status">{{ notice }}</p>
    <p v-else-if="stale" class="settings-note" role="status">Sem conexão. Esta é a última lista guardada no aparelho.</p>
    <label v-for="item in shown" :key="item.text" class="settings-row shopping-item" :class="{ 'is-done': item.done }">
      <input type="checkbox" class="shopping-check" :checked="item.done" :aria-label="item.text" @change="toggle(item)" />
      <span class="settings-row-text">{{ item.text }}</span>
    </label>
    <form class="settings-row shopping-add" @submit.prevent="add">
      <input v-model="draft" type="text" maxlength="80" placeholder="Adicionar item" aria-label="Adicionar item à lista de compras" />
      <button type="submit" class="settings-button" :disabled="!draft.trim()">Adicionar</button>
    </form>
    <div v-if="hasDone" class="settings-row"><button type="button" class="settings-button" @click="send({ action: 'clear_done' })">Limpar comprados</button></div>
  </div>
</template>
<style scoped>
.shopping-check { width: 28px; height: 28px; flex: none; margin-right: 12px; }
.shopping-item { min-height: 52px; align-items: center; }
.shopping-item.is-done .settings-row-text { text-decoration: line-through; opacity: 0.6; }
.shopping-add input { flex: 1; min-height: 44px; margin-right: 8px; }
</style>
