<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import license from '../../../../LICENSE?raw';
import attribution from '../../../../ADDITIONAL_TERMS.md?raw';
import authors from '../../../../AUTHORS.md?raw';
import notices from '../../../../NOTICE.md?raw';

const texts = [
  { title: 'Licença AGPL-3.0-only (LICENSE)', body: license },
  { title: 'Termos adicionais (ADDITIONAL_TERMS.md)', body: attribution },
  { title: 'Autoria (AUTHORS.md)', body: authors },
  { title: 'Avisos de terceiros (NOTICE.md)', body: notices },
];
</script>

<template>
  <div class="legal-notices">
    <p class="settings-muted">Licença: AGPL-3.0-only. Criada originalmente por Pedro Hasson Castello.</p>
    <details v-for="text in texts" :key="text.title" class="settings-expander">
      <summary><span class="settings-row-text"><span class="settings-row-title">{{ text.title }}</span></span></summary>
      <pre class="legal-text">{{ text.body }}</pre>
    </details>
  </div>
</template>

<style scoped>
.legal-text { white-space: pre-wrap; overflow-wrap: anywhere; font: inherit; font-size: 0.85em; }
</style>
