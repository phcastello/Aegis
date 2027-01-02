<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { ref } from 'vue';
import { clientEnvironment, openClientLink } from '../services/clientEnvironment';
import license from '../../../../LICENSE?raw';
import authors from '../../../../AUTHORS.md?raw';
import notices from '../../../../NOTICE.md?raw';
import libraries from '../../../../THIRD-PARTY-NOTICES.md?raw';

const sourceUrl = 'https://github.com/phcastello/Aegis';
const linkError = ref<string | null>(null);
async function followSource(event: MouseEvent): Promise<void> {
  if (clientEnvironment().externalLinks !== 'system' || (event.type === 'auxclick' && event.button !== 1)) return;
  event.preventDefault();
  try {
    await openClientLink(sourceUrl);
    linkError.value = null;
  } catch { linkError.value = 'Não foi possível abrir o código-fonte no navegador. Tente novamente.'; }
}

const texts = [
  { title: 'Licença: todos os direitos reservados (LICENSE)', body: license },
  { title: 'Autoria (AUTHORS.md)', body: authors },
  { title: 'Avisos de terceiros (NOTICE.md)', body: notices },
  { title: 'Licenças das bibliotecas (THIRD-PARTY-NOTICES.md)', body: libraries },
];
</script>

<template>
  <section class="legal-notices" aria-labelledby="legal-notices-title">
    <h3 id="legal-notices-title" class="settings-group-title">Autoria e informações legais</h3>
    <p class="legal-notice">Aegis — criada originalmente por <strong>Pedro Hasson Castello</strong>.</p>
    <p class="legal-notice">Copyright © 2026–2027 Pedro Hasson Castello. Todos os direitos reservados, quanto ao material original de sua autoria. Cada outro titular conserva seus direitos sobre seu próprio material.</p>
    <p class="legal-notice">Nenhuma licença é concedida: o código está público somente para leitura. Copiar, modificar, distribuir, usar comercialmente ou vender exige autorização prévia e por escrito.</p>
    <p class="legal-notice">Fornecido SEM GARANTIA, na medida permitida pela lei. Consulte o texto da licença.</p>
    <p class="legal-notice"><a :href="sourceUrl" target="_blank" rel="noopener noreferrer" @click="followSource" @auxclick="followSource">Código-fonte do projeto</a></p>
    <p v-if="linkError" role="alert" class="legal-notice">{{ linkError }}</p>
    <details v-for="text in texts" :key="text.title" class="settings-expander">
      <summary><span class="settings-row-text"><span class="settings-row-title">{{ text.title }}</span></span></summary>
      <pre class="legal-text" tabindex="0">{{ text.body }}</pre>
    </details>
  </section>
</template>

<style scoped>
.legal-notices { margin-top: 24px; }
.legal-notice { margin: 0 0 10px; color: var(--muted); }
.legal-notices a { color: var(--accent-strong); text-decoration: underline; }
.legal-text { white-space: pre-wrap; overflow-wrap: anywhere; font: inherit; font-size: 0.85em; max-height: 55vh; overflow: auto; }
.legal-notices a:focus-visible, .legal-text:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
</style>
