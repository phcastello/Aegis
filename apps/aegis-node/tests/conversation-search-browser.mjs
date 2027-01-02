// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Real ConversationSidebar and MarkdownMessage with the app styles; the search answer is invented. No owner data, no backend.
import assert from 'node:assert/strict';
import { mkdirSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';
import vue from '@vitejs/plugin-vue';

const appRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const repoRoot = resolve(appRoot, '../..');
const { chromium } = createRequire(join(repoRoot, 'packages/aegis-client/package.json'))('playwright-core');
const output = resolve(process.argv[2] ?? '/tmp/telas-search');
mkdirSync(output, { recursive: true });
const virtualId = 'virtual:aegis-search-browser';
const convA = '0a0a0a0a-0a0a-4a0a-8a0a-0a0a0a0a0a0a', msgA = '1b1b1b1b-1b1b-4b1b-9b1b-1b1b1b1b1b1b';
const fixture = `
import { createApp, h, ref } from 'vue';
import ConversationSidebar from '/@fs/${join(repoRoot, 'packages/aegis-client/src/components/ConversationSidebar.vue')}';
import MarkdownMessage from '/@fs/${join(repoRoot, 'packages/aegis-client/src/components/MarkdownMessage.vue')}';
import '/@fs/${join(repoRoot, 'packages/aegis-client/src/styles.css')}';
window.__opened = []; window.__hits = []; window.__delay = 0; window.__mode = 'hits';
window.addEventListener('aegis-conversation-open', e => window.__opened.push(e.detail));
const realFetch = window.fetch;
window.fetch = async (url, init) => {
  if (!String(url).includes('/api/chat/search')) return realFetch(url, init);
  await new Promise(done => setTimeout(done, window.__delay));
  if (window.__mode === 'offline') throw new TypeError('Failed to fetch');
  if (window.__mode === 'slow') return new Response('{"error":"x"}', { status: 503, headers: { 'content-type': 'application/json' } });
  const hits = window.__mode === 'none' ? [] : [
    { conversationId: '${convA}', messageId: '${msgA}', title: 'Jantar de sábado com um título bem comprido para quebrar linha', isPrimary: false, role: 'user', createdAt: '2026-12-12T20:10:00Z', snippet: 'A gente falou do <b>restaurante</b> novo que fecha às 22h e fica perto do metrô, com estacionamento', marks: [[20, 11]] },
    { conversationId: '0c0c0c0c-0c0c-4c0c-8c0c-0c0c0c0c0c0c', messageId: null, title: 'Restaurante da praia', isPrimary: false, role: null, createdAt: '2026-12-03T10:00:00Z', snippet: 'Restaurante da praia', marks: [[0, 11]] },
    { conversationId: '0d0d0d0d-0d0d-4d0d-8d0d-0d0d0d0d0d0d', messageId: '2c2c2c2c-2c2c-4c2c-8c2c-2c2c2c2c2c2c', title: '', isPrimary: true, role: 'assistant', createdAt: '2027-01-03T01:30:00Z', snippet: 'Anotei o restaurante', marks: [[9, 11]] }];
  return new Response(JSON.stringify({ hits, more: false }), { status: 200, headers: { 'content-type': 'application/json' } });
};
const conversations = [{ id: '${convA}', title: 'Jantar de sábado', createdAt: '2026-12-12T20:00:00Z', updatedAt: '2026-12-12T20:10:00Z', messageCount: 4 }];
const answer = 'Foi em [Jantar de sábado, 12/12](aegis-message:${convA}:${msgA}). Também em [Restaurante da praia, 03/12](aegis-message:${convA}) e [quebrado](aegis-message:nao-e-id).';
createApp({ render: () => h('div', { style: 'display:grid;gap:12px;height:100vh;grid-template-rows:auto 1fr' }, [
  h('div', { style: 'padding:12px;max-width:560px' }, [h(MarkdownMessage, { content: answer })]),
  h('div', { style: 'position:relative;min-height:0;display:flex' }, [h(ConversationSidebar, { conversations, open: true, activeConversationId: null, appVersion: 'test', hasMore: false, onOpenHit: (c, m) => window.__hits.push([c, m]) })])
]) }).mount('#app');
window.__mounted = true;
`;
const server = await createServer({ root: appRoot, configFile: false, cacheDir: join(appRoot, 'node_modules/.vite-search-browser'), resolve: { dedupe: ['vue'] }, server: { host: '127.0.0.1', port: 0, fs: { strict: false } },
  plugins: [vue(), { name: 'search-fixture', resolveId: id => id === virtualId ? '\0' + id : null, load: id => id === '\0' + virtualId ? fixture : null,
    configureServer(vite) { vite.middlewares.use('/__search_browser__', async (_req, res) => { const html = await vite.transformIndexHtml('/__search_browser__',
      `<!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module">import '${virtualId}'</script></body></html>`);
      res.setHeader('content-type', 'text/html'); res.end(html); }); } }] });
let browser;
try {
  await server.listen(); const address = server.httpServer.address();
  browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
  for (const [width, height] of [[360, 780], [390, 844], [1280, 800]]) {
    const context = await browser.newContext({ viewport: { width, height }, isMobile: width < 600, hasTouch: width < 600 });
    await context.route('**/*', route => new URL(route.request().url()).hostname === '127.0.0.1' ? route.continue() : route.abort());
    const page = await context.newPage(); page.setDefaultTimeout(10000);
    const errors = []; page.on('pageerror', e => errors.push(e.message));
    await page.goto(`http://127.0.0.1:${address.port}/__search_browser__`); await page.waitForFunction(() => window.__mounted);
    await page.screenshot({ path: join(output, `lista-${width}.png`) });
    const field = page.getByRole('searchbox', { name: 'Buscar nas conversas' });
    await field.fill('restaurante');
    assert.equal(await page.getByText('0 achados').count(), 0, 'no zero-count flash while waiting for the pause');
    await page.getByText('Buscando…').waitFor();
    await page.getByText('3 achados').waitFor();
    assert.equal(await page.locator('mark').count(), 2);
    assert.equal(await page.locator('.search-hit b').count(), 0, 'snippet html must stay text');
    await page.screenshot({ path: join(output, `achados-${width}.png`) });
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'horizontal overflow');
    await page.locator('.search-hit').first().click();
    assert.deepEqual(await page.evaluate(() => window.__hits.at(-1)), ['0a0a0a0a-0a0a-4a0a-8a0a-0a0a0a0a0a0a', '1b1b1b1b-1b1b-4b1b-9b1b-1b1b1b1b1b1b']);
    // answer links: the drawer covers the answer on a phone, so hide it for a moment
    await page.addStyleTag({ content: '.conversation-sidebar,.sidebar-backdrop{visibility:hidden !important}', });
    await page.screenshot({ path: join(output, `resposta-${width}.png`) });
    await page.locator('button.message-link').first().click();
    await page.evaluate(() => { document.querySelector('style:last-of-type')?.remove(); });
    assert.deepEqual(await page.evaluate(() => window.__opened.at(-1)), { conversationId: '0a0a0a0a-0a0a-4a0a-8a0a-0a0a0a0a0a0a', messageId: '1b1b1b1b-1b1b-4b1b-9b1b-1b1b1b1b1b1b' });
    assert.equal(await page.locator('button.message-link').count(), 2);
    assert.equal(await page.getByText('[quebrado](aegis-message:nao-e-id)').count() + await page.getByText('quebrado').count() > 0, true);
    for (const [mode, text] of [['none', "Não achei 'restaurante' nas conversas."], ['offline', 'Sem conexão. A busca precisa do servidor.'], ['slow', 'A busca demorou. Tente de novo.']]) {
      await page.evaluate(m => { window.__mode = m; }, mode); await field.fill('restaurant'); await field.fill('restaurante ' + mode);
      await page.getByText(mode === 'none' ? text.replace('restaurante', 'restaurante none') : text).waitFor();
      if (width === 360) await page.screenshot({ path: join(output, `${mode}-${width}.png`) });
    }
    await field.fill(''); await page.getByText('Histórico').first().waitFor();
    assert.deepEqual(errors, []);
    await context.close();
  }
  console.log('ok', output);
} finally { await browser?.close(); await server.close(); }
