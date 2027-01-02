<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import ConversationMenu from './ConversationMenu.vue';
import ConversationTitle from './ConversationTitle.vue';
import type { ConversationSummary } from '../types/chat';
import AegisIdentityCard from './AegisIdentityCard.vue';
import AegisMark from './AegisMark.vue';
import { searchConversations } from '../services/aegisApi';
import { createSearchRunner, hitTitle, minSearchLength, snippetParts, type SearchState } from '../services/conversationSearch';

const props = defineProps<{
  conversations: ConversationSummary[];
  appVersion?: string;
  activeConversationId?: string | null;
  primaryConversationId?: string | null;
  primaryConversationUnread?: boolean;
  generatingConversationIds?: readonly string[];
  disabled?: boolean;
  open?: boolean;
  hasMore?: boolean;
  isLoadingMore?: boolean;
  historyError?: string | null;
}>();

const emit = defineEmits<{
  close: [];
  newConversation: [];
  openConversation: [conversationId: string];
  renameConversation: [conversation: ConversationSummary];
  infoConversation: [conversation: ConversationSummary];
  requestDeleteConversation: [conversation: ConversationSummary];
  loadMore: [];
  retryHistory: [];
  openMemoryMap: [];
  openHit: [conversationId: string, messageId?: string];
}>();

const query = ref('');
const search = ref<SearchState>({ status: 'idle', hits: [], message: null });
const runner = createSearchRunner(searchConversations, state => { search.value = state; });
watch(query, value => runner.input(value));
onBeforeUnmount(() => runner.dispose());
const searching = computed(() => query.value.trim().length >= minSearchLength);
const searchStatus = computed(() => search.value.status === 'loading' || search.value.status === 'idle' ? 'Buscando…'
  : search.value.message ?? (search.value.hits.length === 1 ? '1 achado' : `${search.value.hits.length} achados`));
function hitDate(value: string): string {
  return new Date(value).toLocaleDateString('pt-BR', { day: '2-digit', month: '2-digit' });
}

const loadMoreSentinel = ref<HTMLElement | null>(null);
let observer: IntersectionObserver | null = null;

const history = computed(() => props.conversations.filter(row => row.id !== props.primaryConversationId));
const historyCountLabel = computed(() => {
  if (history.value.length === 0) {
    return 'Vazio';
  }

  return props.hasMore ? 'Recentes' : `${history.value.length}`;
});

function getTitle(conversation: ConversationSummary): string {
  return conversation.title?.trim() || 'Nova conversa';
}

function configureObserver(): void {
  observer?.disconnect();
  observer = null;

  if (!loadMoreSentinel.value) {
    return;
  }

  observer = new IntersectionObserver(
    (entries) => {
      if (entries.some((entry) => entry.isIntersecting) && props.hasMore && !props.isLoadingMore) {
        emit('loadMore');
      }
    },
    { root: null, rootMargin: '120px' }
  );
  observer.observe(loadMoreSentinel.value);
}

watch(
  () => [props.hasMore, props.isLoadingMore, history.value.length, props.open],
  () => {
    void nextTick(configureObserver);
  }
);

onMounted(() => {
  configureObserver();
});

onBeforeUnmount(() => {
  observer?.disconnect();
});
</script>

<template>
  <div class="sidebar-backdrop" :class="{ 'sidebar-backdrop--visible': open }" @click="emit('close')"></div>

  <aside id="conversation-sidebar" class="conversation-sidebar" :class="{ 'conversation-sidebar--open': open }" :inert="!open" :aria-hidden="!open">
    <div class="sidebar-header">
      <AegisIdentityCard :version="appVersion" />
      <button
        id="sidebar-collapse-button"
        type="button"
        class="sidebar-toggle"
        aria-label="Fechar histórico"
        title="Recolher barra lateral"
        aria-controls="conversation-sidebar"
        :aria-expanded="true"
        @click="emit('close')"
      >
        <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4" width="18" height="16" rx="3" /><path d="M9 4v16" /></svg>
      </button>
    </div>

    <button
      v-if="primaryConversationId"
      type="button"
      class="history-item primary-conversation-button"
      :class="{ 'history-item--active': primaryConversationId === activeConversationId }"
      :aria-current="primaryConversationId === activeConversationId ? 'page' : undefined"
      :disabled="disabled"
      @click="emit('openConversation', primaryConversationId)"
    >
      <AegisMark class="primary-conversation-mark" />
      <strong>Aegis</strong>
      <span v-if="generatingConversationIds?.includes(primaryConversationId)" class="history-generating-dot" role="img" aria-label="Aegis está respondendo"></span>
      <span v-if="primaryConversationUnread" class="unread-dot" role="img" aria-label="Mensagem da Aegis não lida"></span>
    </button>

    <button
      type="button"
      class="new-conversation-button"
      :disabled="disabled"
      @click="emit('newConversation')"
    >
      <span>Nova conversa</span>
      <svg viewBox="0 0 20 20" aria-hidden="true">
        <path d="M10 4v12M4 10h12" />
      </svg>
    </button>

    <button
      type="button"
      class="new-conversation-button memory-map-button"
      :disabled="disabled"
      @click="emit('openMemoryMap')"
    >
      <span>Mapa da memória</span>
      <svg viewBox="0 0 20 20" aria-hidden="true">
        <circle cx="5" cy="6" r="1.5" /><circle cx="14" cy="5" r="1.5" /><circle cx="10" cy="14" r="1.5" /><path d="M6.3 6.8 8.9 12.4M12.8 6.2 10.9 12.6M6.5 5.4 12.6 5" />
      </svg>
    </button>

    <input v-model="query" type="search" class="conversation-search" aria-label="Buscar nas conversas" placeholder="Buscar" maxlength="200" autocomplete="off" :disabled="disabled" />

    <section v-if="searching" class="history-panel" aria-label="Resultados da busca">
      <p class="history-loading" role="status">{{ searchStatus }}</p>
      <div class="history-list">
        <button v-for="(hit, position) in search.hits" :key="`${hit.conversationId}:${hit.messageId ?? position}`" type="button" class="history-item search-hit" :disabled="disabled"
          @click="emit('openHit', hit.conversationId, hit.messageId ?? undefined)">
          <strong>{{ hitTitle(hit) }} <small>{{ hitDate(hit.createdAt) }}</small></strong>
          <span v-if="hit.messageId" class="search-hit__snippet"><template v-for="(part, index) in snippetParts(hit.snippet, hit.marks)" :key="index"><mark v-if="part.mark">{{ part.text }}</mark><template v-else>{{ part.text }}</template></template></span>
        </button>
      </div>
    </section>

    <section v-else class="history-panel" aria-label="Histórico de conversas">
      <header class="history-panel__header">
        <div>
          <span>Histórico</span>
          <h2>Conversas</h2>
        </div>
        <span class="history-count">{{ historyCountLabel }}</span>
      </header>

      <div v-if="history.length > 0 || hasMore" class="history-list">
        <div
          v-for="conversation in history"
          :key="conversation.id"
          class="history-item"
          :class="{ 'history-item--active': conversation.id === activeConversationId }"
        >
          <button type="button" class="history-item__main" :aria-label="getTitle(conversation)" :disabled="disabled" @click="emit('openConversation', conversation.id)">
            <ConversationTitle :title="getTitle(conversation)" :source="conversation.titleSource" />
            <span v-if="generatingConversationIds?.includes(conversation.id)" class="history-generating-dot" role="img" aria-label="Aegis está respondendo"></span>
            <span v-if="conversation.hasUnreadProactive" class="unread-dot" role="img" aria-label="Mensagem da Aegis não lida"></span>
          </button>
          <ConversationMenu :title="getTitle(conversation)" :disabled="disabled" @info="emit('infoConversation', conversation)" @rename="emit('renameConversation', conversation)" @delete="emit('requestDeleteConversation', conversation)" />
        </div>

        <div ref="loadMoreSentinel" class="history-sentinel" aria-hidden="true"></div>

        <button v-if="historyError" type="button" class="history-retry" @click="emit('retryHistory')">
          Tentar novamente
        </button>
        <span v-else-if="isLoadingMore" class="history-loading">Carregando...</span>
      </div>

      <div v-else class="history-empty">
        <span class="history-empty__line"></span>
        <p>{{ historyError || 'Suas conversas começam por aqui.' }}</p>
        <button v-if="historyError" type="button" class="history-retry" @click="emit('retryHistory')">
          Tentar novamente
        </button>
      </div>
    </section>

    <nav v-if="$slots['global-navigation']" class="sidebar-global-navigation" aria-label="Aegis"><slot name="global-navigation" /></nav>
  </aside>
</template>
