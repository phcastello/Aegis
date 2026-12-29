<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';
import type { useUpdates } from '../composables/useUpdates';
defineProps<{ updates: ReturnType<typeof useUpdates>; workActive?: boolean }>();
</script>
<template>
  <aside v-if="updates.visible.value" class="update-notice" :class="{ 'update-notice--recovery': updates.update.value?.distributionKind === 'rollback' }" aria-label="Atualização da Aegis" role="status">
    <span class="settings-row-icon"><SettingsIcon name="download" /></span>
    <div class="update-notice-content">
      <template v-if="updates.update.value">
        <strong class="update-title-desktop">{{ updates.update.value.distributionKind === 'rollback' ? 'Atualização de recuperação disponível' : `Aegis ${updates.update.value.version} disponível` }}</strong>
        <strong class="update-title-mobile">{{ updates.update.value.distributionKind === 'rollback' ? 'Atualização de recuperação disponível' : 'Atualização disponível' }}</strong>
        <span class="update-version">Versão {{ updates.update.value.version }}</span>
        <span v-if="updates.update.value.distributionKind === 'rollback'" class="update-recovery">Esta distribuição restaura o código da {{ updates.update.value.restoresVersion }} após problemas encontrados na {{ updates.update.value.rollbackOf }}.</span>
      </template>
      <span v-if="updates.state.value === 'installing' && updates.update.value?.kind === 'rpm' && updates.readyToInstall.value">Instalando a atualização. Confirme a autorização do Fedora se for solicitada.</span>
      <span v-else-if="updates.state.value === 'installing'">{{ updates.update.value?.kind === 'apk' ? updates.step.value === 'verifying' ? 'Conferindo o arquivo…' : updates.step.value === 'downloading' ? 'Baixando…' : 'Preparando instalador…' : 'Baixando atualização…' }} {{ updates.progress.value !== null ? `${updates.progress.value}%` : '' }}</span>
      <span v-else-if="updates.state.value === 'ready'">Download concluído. Instale quando terminar seu trabalho. A Aegis será reiniciada.</span>
      <span v-else-if="updates.state.value === 'permissionRequired'">Autorize a instalação pela Aegis nas configurações do Android e toque em Continuar instalação.</span>
      <span v-else-if="updates.state.value === 'opened' && updates.step.value === 'installing'">Instalando a atualização. O Android pode levar alguns instantes e o app pode fechar sozinho. Abra de novo depois.</span>
      <span v-else-if="updates.state.value === 'opened' && updates.step.value === 'handed_off'">O instalador do Android foi aberto. Confirme lá e, se o Google perguntar se quer verificar o app, responda também. Se ficar instalando por mais de um minuto sem perguntar nada, volte para a Aegis e tente de novo.</span>
      <span v-else-if="updates.state.value === 'opened'">Esperando sua confirmação na janela do Android.</span>
      <span v-else-if="updates.state.value === 'stalled'">{{ updates.error.value }}</span>
      <span v-else-if="updates.state.value === 'restarting'">Atualização instalada. Reiniciando a Aegis…</span>
      <span v-else>{{ updates.error.value ?? (workActive ? 'Finalize a gravação ou a resposta antes de atualizar.' : updates.update.value?.kind === 'apk' ? 'A instalação abre o instalador do Android, e a escuta para até ela terminar.' : 'Baixe agora e confirme a instalação quando estiver pronto.') }}</span>
      <small v-if="updates.browserUrl.value">Se nada funcionar, você também pode baixar a atualização pelo navegador: <a :href="updates.browserUrl.value" target="_blank" rel="noopener noreferrer">baixar o APK</a>.</small>
      <small v-if="updates.diagnostic.value">Código: {{ updates.diagnostic.value.code }}</small>
    </div>
    <div class="update-notice-actions">
      <button v-if="updates.state.value === 'available' || updates.state.value === 'error' || updates.state.value === 'permissionRequired' || updates.state.value === 'ready'" :disabled="workActive" @click="updates.install()">{{ updates.state.value === 'permissionRequired' ? 'Continuar instalação' : updates.update.value?.kind === 'apk' ? 'Baixar e instalar' : updates.readyToInstall.value ? 'Instalar e reiniciar' : 'Baixar atualização' }}</button>
      <button v-if="updates.retryOffered.value" :disabled="workActive" @click="updates.install('installer')">Tentar de novo</button>
      <button v-if="updates.state.value === 'stalled'" @click="updates.restartApp">Fechar e tentar de novo</button>
      <button v-if="updates.installerOffered.value" :disabled="workActive" @click="updates.install(updates.otherRoute.value)">Tentar de outro jeito</button>
      <button v-if="updates.state.value !== 'installing' && updates.state.value !== 'restarting'" class="update-dismiss" @click="updates.dismiss">Agora não</button>
    </div>
  </aside>
</template>
