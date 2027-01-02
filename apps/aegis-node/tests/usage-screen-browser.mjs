// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Run explicitly after `npx vite build`. The real built app, served with the real Tauri content security policy, with a fake phone
// and invented numbers: the "Uso de IA" screen at 360 and 1280 px in its server error, empty and filled states, every button clicked.
// AEGIS_SHOTS=<folder> saves a screenshot of each state.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { fileURLToPath, pathToFileURL } from 'node:url';

const require = createRequire(new URL('../package.json', import.meta.url));
const { chromium } = createRequire(new URL('../../../packages/aegis-client/package.json', import.meta.url))('playwright-core');
const { preview } = await import(pathToFileURL(require.resolve('vite')).href);
const csp = JSON.parse(readFileSync(new URL('../src-tauri/tauri.conf.json', import.meta.url))).app.security.csp;
const server = await preview({ root: fileURLToPath(new URL('../', import.meta.url)), preview: { host: '127.0.0.1', port: 5392, strictPort: false, headers: { 'Content-Security-Policy': csp } } });
const origin = `http://127.0.0.1:${server.httpServer.address().port}`;
const browser = await chromium.launch({ executablePath: process.env.CHROME_PATH || undefined, headless: true });
const line = (purpose, calls, tokens, costUsd, extra = {}) => ({ purpose, calls, tokens, cacheReadTokens: 0, outputTokens: 0, webSearches: 0, costUsd, unpricedCalls: 0, failures: 0, ...extra });
const usage = {
  estimate: 'Estimativa pelos preços públicos dos provedores; não inclui impostos nem descontos.',
  periods: [
    { key: 'today', costUsd: 1.84, lines: [line('chat', 12, 410000, 1.2), line('research', 2, 150000, 0.55, { webSearches: 6 }), line('title', 9, 9000, 0.004), line('embedding', 30, 6000, 0, { unpricedCalls: 30 })] },
    { key: 'days7', costUsd: 9.7, lines: [line('chat', 80, 2900000, 6.1), line('voice', 25, 700000, 2.4, { failures: 2 }), line('sentinel_news_selection', 14, 120000, 0.9), line('memory_learning', 1, 3000, 0.31)] },
    { key: 'days30', costUsd: 41.2, lines: [line('chat', 300, 11000000, 25.5), line('voice', 110, 3000000, 9.9), line('research', 20, 1500000, 4.2, { webSearches: 55 }), line('refusal', 1, 900, 0.005)] },
  ],
};
try {
  for (const viewport of [{ width: 360, height: 740 }, { width: 1280, height: 800 }]) {
    const page = await browser.newPage({ viewport }); page.setDefaultTimeout(12000);
    const violations = [];
    // The app's other background fetches to /api are refused by connect-src here (the phone reaches the server through ipc);
    // the screen itself must not break a script, style or image rule.
    page.on('console', message => { if (/Content Security Policy/i.test(message.text()) && !/connect-src|\/api\//.test(message.text())) violations.push(message.text()); });
    await page.addInitScript(() => {
      window.mode = 'error'; window.usageCalls = 0; window.usageData = null;
      window.__TAURI_EVENT_PLUGIN_INTERNALS__ = { unregisterListener() {} };
      let id = 1;
      window.__TAURI_INTERNALS__ = { transformCallback: () => id++, invoke: async command => {
        if (command === 'runtime_info') return { platform: 'android', backendUrl: location.origin, version: '0.10.0-unstable.1' };
        if (command === 'node_status') return { state: 'unpaired', node: null, error: null };
        if (command === 'node_ai_usage') {
          window.usageCalls++;
          if (window.mode === 'error') throw 'O servidor respondeu com erro (500).';
          if (window.mode === 'empty') return { estimate: window.usageData.estimate, periods: window.usageData.periods.map(period => ({ key: period.key, costUsd: 0, lines: [] })) };
          return window.usageData;
        }
        if (command === 'node_list') return [];
        if (command === 'check_backend') return { status: 'unavailable', message: null };
        if (command.startsWith('plugin:event|')) return 0;
        throw new Error(`Unavailable in this test: ${command}`);
      } };
    });
    await page.addInitScript(data => { window.usageData = data; }, usage);
    await page.route('**/api/**', route => route.fulfill({ status: 503, contentType: 'application/json', body: '{}' }));
    await page.goto(origin);
    const settings = page.locator('button', { hasText: 'Configurações' }).first();
    await settings.waitFor({ state: 'attached' }); await settings.evaluate(button => button.click());
    const dialog = page.getByRole('dialog', { name: 'Configurações', exact: true });
    await dialog.getByRole('button', { name: 'Uso de IA', exact: true }).click();
    const shot = async name => { if (process.env.AEGIS_SHOTS) await page.screenshot({ path: `${process.env.AEGIS_SHOTS}/${name}-${viewport.width}.png` }); };
    const covered = () => dialog.locator('button:visible').evaluateAll(buttons => buttons.filter(button => {
      button.scrollIntoView({ block: 'center' });
      const box = button.getBoundingClientRect();
      const hit = document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2);
      return !(hit && button.contains(hit));
    }).map(button => button.textContent.trim() || button.getAttribute('aria-label')));

    // Server error: a plain message, no numbers, and the refresh button works.
    await dialog.getByRole('alert').filter({ hasText: 'O servidor respondeu com erro (500).' }).waitFor();
    assert.equal(await dialog.getByRole('button', { name: 'Hoje' }).count(), 0);
    assert.deepEqual(await covered(), [], `covered buttons (error) at ${viewport.width} px`);
    await shot('uso-erro');
    // Empty: every period says so.
    await page.evaluate(() => { window.mode = 'empty'; });
    await dialog.getByRole('button', { name: 'Atualizar' }).click();
    await dialog.getByText('Nenhuma chamada a um modelo neste período.').waitFor();
    assert.equal(await dialog.getByRole('alert').count(), 0);
    for (const name of ['7 dias', '30 dias', 'Hoje']) {
      await dialog.getByRole('button', { name, exact: true }).click();
      await dialog.getByText('Total estimado: US$ 0,00').waitFor();
    }
    await shot('uso-vazio');
    // Filled: each period, its total and its lines.
    await page.evaluate(() => { window.mode = 'data'; });
    await dialog.getByRole('button', { name: 'Atualizar' }).click();
    await dialog.getByText('Total estimado: US$ 1,84').waitFor();
    await dialog.getByText('Conversa por texto').waitFor();
    await dialog.getByText('30 sem preço conhecido').waitFor();
    assert.deepEqual(await covered(), [], `covered buttons (today) at ${viewport.width} px`);
    await shot('uso-hoje');
    await dialog.getByRole('button', { name: '7 dias', exact: true }).click();
    await dialog.getByText('Total estimado: US$ 9,70').waitFor();
    await dialog.getByText('25 chamadas, 2 falharam').waitFor();
    await shot('uso-7-dias');
    await dialog.getByRole('button', { name: '30 dias', exact: true }).click();
    await dialog.getByText('Total estimado: US$ 41,20').waitFor();
    await dialog.getByText('menos de US$ 0,01').waitFor();
    await dialog.getByText('Saiba mais').click();
    await dialog.getByText('não avisa nem limita nada', { exact: false }).waitFor();
    assert.deepEqual(await covered(), [], `covered buttons (30 days) at ${viewport.width} px`);
    await shot('uso-30-dias');
    assert.equal(await page.evaluate(() => window.usageCalls), 3);
    assert.deepEqual(violations, [], 'content security policy violations');
    await page.close();
  }
  console.log('usage screen OK');
} finally { await browser.close(); await server.close(); }
