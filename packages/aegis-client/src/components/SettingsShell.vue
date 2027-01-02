<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue';
import { dismissKeyboard } from '../services/navigation';
import { autoSpeak, setAutoSpeakPreference } from '../services/voicePreference';
import SettingsIcon, { type SettingsIconName } from './SettingsIcon.vue';
import VoiceInputSettings from './VoiceInputSettings.vue';
export type SettingsSection = 'devices' | 'reminders' | 'trips' | 'places' | 'updates' | 'audio' | 'personality' | 'usage' | 'initiative' | 'about';
const props = withDefaults(defineProps<{
  section: SettingsSection | null; dirty?: boolean;
  // Phone only: 'menu' opens on the navigation list, 'detail' (deep links) on the section.
  entry?: 'menu' | 'detail';
  navValues?: Partial<Record<SettingsSection, string>>;
}>(), { entry: 'detail' });
const emit = defineEmits<{ close: []; navigate: [section: SettingsSection]; discard: [] }>();
const dialog = ref<HTMLDialogElement | null>(null);
const pending = ref<SettingsSection | 'close' | 'menu' | { proceed: () => void; cancel: () => void } | null>(null);
const groups: { title: string; items: { id: SettingsSection; label: string; icon: SettingsIconName }[] }[] = [
  { title: 'Geral', items: [{ id: 'devices', label: 'Dispositivos', icon: 'devices' }, { id: 'reminders', label: 'Lembretes', icon: 'bell' }, { id: 'trips', label: 'Viagem', icon: 'calendar' }, { id: 'places', label: 'Lugares', icon: 'map-pin' }] },
  { title: 'Assistente', items: [{ id: 'audio', label: 'Áudio e voz', icon: 'mic' }, { id: 'personality', label: 'Personalidade', icon: 'sparkles' }, { id: 'usage', label: 'Uso de IA', icon: 'activity' }, { id: 'initiative', label: 'Iniciativa', icon: 'search' }] },
  { title: 'Aplicativo', items: [{ id: 'updates', label: 'Atualizações', icon: 'download' }, { id: 'about', label: 'Sobre', icon: 'info' }] },
];
const sectionLabel = computed(() => groups.flatMap(group => group.items).find(item => item.id === props.section)?.label ?? '');
// List-detail on the phone; CSS ignores `view` on wider screens, where both panes show.
const view = ref<'menu' | 'detail'>('detail');
const phoneQuery = window.matchMedia('(max-width: 620px)');
const phone = ref(phoneQuery.matches);
const syncPhone = () => { phone.value = phoneQuery.matches; };
phoneQuery.addEventListener('change', syncPhone);
let cameFromMenu = false;
async function showDetail() {
  if (view.value === 'detail') return;
  view.value = 'detail';
  await nextTick();
  if (phone.value) dialog.value?.querySelector<HTMLElement>('.settings-content')?.focus({ preventScroll: true });
}
function requestMenu() {
  if (props.dirty) pending.value = 'menu'; else void showMenu();
}
async function showMenu() {
  view.value = 'menu';
  await nextTick();
  dialog.value?.querySelector<HTMLElement>('.settings-navigation [aria-current=page]')?.focus({ preventScroll: true });
}
// Native Back: returns to the menu only when the user came from it; deep links close instead.
function requestBack(): boolean {
  if (!phone.value || view.value !== 'detail' || !cameFromMenu) return false;
  requestMenu();
  return true;
}
let previousFocus: HTMLElement | null = null;
let confirmationFocus: HTMLElement | null = null;
function navigate(section: SettingsSection) {
  if (section !== props.section && props.dirty) { pending.value = section; return; }
  if (view.value === 'menu') cameFromMenu = true;
  void showDetail();
  if (section !== props.section) emit('navigate', section);
}
function cancelPending() {
  const destination = pending.value;
  pending.value = null;
  if (typeof destination === 'object') destination?.cancel();
}
// Native destinations share the existing discard dialog and retain their action
// until the user decides. Cancelling settles the request without navigating.
function requestNavigation(action: () => void): Promise<boolean> {
  if (!props.dirty) { action(); return Promise.resolve(true); }
  cancelPending();
  return new Promise(resolve => {
    pending.value = { proceed: () => { action(); resolve(true); }, cancel: () => resolve(false) };
  });
}
function requestClose() {
  if (pending.value) { cancelPending(); return; }
  if (props.dirty) { pending.value = 'close'; return; }
  emit('close');
}
function dismissPending(): boolean { if (!pending.value) return false; cancelPending(); return true; }
function discard() {
  const destination = pending.value;
  pending.value = null;
  emit('discard');
  if (typeof destination === 'object') destination?.proceed();
  else if (destination === 'close') emit('close');
  else if (destination === 'menu') void showMenu();
  else if (destination) { void showDetail(); emit('navigate', destination); }
}
function keepFocus(event: KeyboardEvent) {
  if (event.key !== 'Tab' || !dialog.value?.open) return;
  const controls = Array.from(dialog.value.querySelectorAll<HTMLElement>('button:not([disabled]), a[href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])'))
    .filter(element => !element.closest('[inert]') && element.getClientRects().length > 0);
  const first = controls[0], last = controls.at(-1);
  if (!first || !last) { event.preventDefault(); dialog.value.focus(); return; }
  if (event.shiftKey && (document.activeElement === first || !controls.includes(document.activeElement as HTMLElement))) { event.preventDefault(); last.focus(); }
  else if (!event.shiftKey && (document.activeElement === last || !controls.includes(document.activeElement as HTMLElement))) { event.preventDefault(); first.focus(); }
}
function backdrop(event: MouseEvent) {
  const element = dialog.value;
  if (!element || event.target !== element) return;
  const bounds = element.getBoundingClientRect();
  if (event.clientX < bounds.left || event.clientX > bounds.right || event.clientY < bounds.top || event.clientY > bounds.bottom) requestClose();
}
watch(pending, async (value, before) => {
  if (value && !before) { confirmationFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null; await nextTick(); dialog.value?.querySelector<HTMLButtonElement>('.settings-confirm button')?.focus(); }
  else if (!value && before) { await nextTick(); confirmationFocus?.focus({preventScroll:true}); }
});
watch(() => props.section, async (section, before) => {
  if (section && !before) { view.value = props.entry; cameFromMenu = props.entry === 'menu'; }
  else if (section && section !== before) view.value = 'detail';
  await nextTick();
  if (section && !before) {
    previousFocus = document.activeElement instanceof HTMLElement && !document.activeElement.matches('textarea, input') ? document.activeElement : null;
    dismissKeyboard();
    dialog.value?.showModal();
  } else if (!section && before) {
    dialog.value?.close();
    window.dispatchEvent(new Event('aegis-chat-visible'));
    previousFocus?.focus({ preventScroll: true });
    cancelPending();
  }
}, { immediate: true });
onBeforeUnmount(() => { phoneQuery.removeEventListener('change', syncPhone); cancelPending(); dialog.value?.close(); previousFocus?.focus({ preventScroll: true }); });
defineExpose({ requestClose, requestBack, showDetail, navigate, dismissPending, requestNavigation });
</script>
<template>
  <dialog ref="dialog" class="settings-dialog" :data-view="view" aria-labelledby="settings-title" @cancel.prevent="requestClose" @click="backdrop" @keydown="keepFocus">
    <header class="settings-header" :inert="pending !== null">
      <button class="settings-icon-button settings-back" type="button" aria-label="Voltar" title="Voltar" @click="requestMenu"><SettingsIcon name="arrow-left" /></button>
      <div class="settings-header-title"><span class="settings-eyebrow">Aegis</span><h1 id="settings-title">Configurações</h1><p class="settings-header-section" aria-hidden="true">{{ sectionLabel }}</p></div>
      <button class="settings-icon-button" type="button" aria-label="Fechar configurações" title="Fechar configurações" @click="requestClose"><SettingsIcon name="x" /></button>
    </header>
    <div class="settings-layout" :inert="pending !== null">
      <nav class="settings-navigation" aria-label="Seções de configurações">
        <div v-for="(group, index) in groups" :key="group.title" class="settings-nav-group" role="group" :aria-labelledby="`settings-nav-group-${index}`">
          <p :id="`settings-nav-group-${index}`" class="settings-nav-title">{{ group.title }}</p>
          <div v-for="item in group.items" :key="item.id" class="settings-nav-item" :class="{ 'settings-nav-item--current': section === item.id }">
            <button type="button" :aria-current="section === item.id ? 'page' : undefined" @click="navigate(item.id)"><SettingsIcon :name="item.icon" />{{ item.label }}</button>
            <span v-if="navValues?.[item.id]" class="settings-nav-value" :title="navValues[item.id]">{{ navValues[item.id] }}</span>
            <SettingsIcon name="chevron-right" class="settings-nav-chevron" />
          </div>
        </div>
      </nav>
      <div class="settings-content" tabindex="-1">
        <!-- The section is not mounted under the phone menu: leaving a section discards its editor. -->
        <template v-if="!phone || view === 'detail'">
          <section v-if="section === 'audio'">
            <h2>Áudio e voz</h2>
            <div class="settings-group" role="group" aria-labelledby="audio-answers-title">
              <h3 id="audio-answers-title" class="settings-group-title">Respostas</h3>
              <div class="settings-row">
                <span class="settings-row-icon"><SettingsIcon name="speaker" /></span>
                <div class="settings-row-text"><label class="settings-row-title" for="auto-speak">Reproduzir respostas automaticamente</label><span id="auto-speak-hint" class="settings-row-subtitle">Você também pode reproduzir cada resposta pelo chat.</span></div>
                <input id="auto-speak" type="checkbox" class="settings-switch" aria-describedby="auto-speak-hint" :checked="autoSpeak" @change="setAutoSpeakPreference(($event.target as HTMLInputElement).checked)" />
              </div>
            </div>
            <VoiceInputSettings />
            <slot name="native-audio" />
          </section>
          <slot v-else />
        </template>
      </div>
    </div>
    <div v-if="pending" class="settings-confirm-backdrop">
      <section class="settings-confirm" role="alertdialog" aria-modal="true" aria-labelledby="discard-title"><h2 id="discard-title">Descartar alterações?</h2><p>Há um formulário que ainda não foi salvo.</p><div class="settings-actions"><button type="button" autofocus @click="cancelPending">Continuar editando</button><button type="button" class="settings-danger" @click="discard">Descartar alterações</button></div></section>
    </div>
  </dialog>
</template>
