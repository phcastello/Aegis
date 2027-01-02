// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Run explicitly. The real app and styles with a fake phone: every button of the update screen must receive its own touch.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { fileURLToPath, pathToFileURL } from 'node:url';

const require = createRequire(new URL('../package.json', import.meta.url));
const { chromium } = createRequire(new URL('../../../packages/aegis-client/package.json', import.meta.url))('playwright-core');
const { createServer } = await import(pathToFileURL(require.resolve('vite')).href);
const server = await createServer({ root: fileURLToPath(new URL('../', import.meta.url)), logLevel: 'error', server: { host: '127.0.0.1', port: 5391, strictPort: false } });
await server.listen();
const browser = await chromium.launch({ executablePath: process.env.CHROME_PATH || undefined, headless: true });
try {
  for (const viewport of [{ width: 360, height: 740 }, { width: 1280, height: 800 }]) {
    const page = await browser.newPage({ viewport }); page.setDefaultTimeout(12000);
    await page.addInitScript(() => {
      const calls = window.calls = []; window.copied = [];
      Object.defineProperty(navigator, 'clipboard', { value: { writeText: async text => { window.copied.push(text); } } });
      window.__TAURI_EVENT_PLUGIN_INTERNALS__ = { unregisterListener() {} };
      let id = 1; const t = Date.now() - 5000;
      const trace = [[t, 'handover', ''], [t + 1000, 'apk_opened', ''], [t + 4000, 'process_start', '']];
      window.__TAURI_INTERNALS__ = { transformCallback: () => id++, invoke: async (command, args) => {
        calls.push([command, args]);
        if (command === 'runtime_info') return { platform: 'android', backendUrl: location.origin, version: '0.10.0-unstable.1' };
        if (command === 'node_status') return { state: 'unpaired', node: null, error: null };
        if (command === 'check_android_update') return { version: '0.10.0-unstable.2', sourceCommit: 'a'.repeat(40), publishedAt: '2026-01-01T00:00:00Z', url: 'https://example.com/aegis.apk', kind: 'normal' };
        if (command === 'android_update_control') return { status: 'not_finished', route: 'installer', startedAt: t, committedAt: t, endedAt: 0, code: null, trace: window.onlyStart ? trace.slice(2) : trace };
        if (command === 'install_android_update') return { status: 'installer_opened' };
        if (command === 'node_list') return [];
        if (command === 'check_backend') return { status: 'unavailable', message: null };
        if (command.startsWith('plugin:event|')) return 0;
        throw new Error(`Unavailable in this test: ${command}`);
      } };
    });
    await page.route('**/api/**', route => route.fulfill({ status: 503, contentType: 'application/json', body: '{}' }));
    await page.goto(server.resolvedUrls.local[0]);
    // On a phone the button sits in the closed side menu; opening the settings is not what is tested here.
    const settings = page.locator('button', { hasText: 'Configurações' }).first();
    await settings.waitFor({ state: 'attached' }); await settings.evaluate(button => button.click());
    const dialog = page.getByRole('dialog', { name: 'Configurações', exact: true });
    await dialog.getByRole('button', { name: 'Atualizações', exact: true }).click();
    await dialog.getByRole('button', { name: 'Verificar atualizações' }).click();
    const copy = dialog.getByRole('button', { name: 'Copiar texto' });
    await copy.waitFor();
    // Nothing on the screen may sit on top of a button that is not its own.
    const covered = await dialog.locator('button:visible').evaluateAll(buttons => buttons.filter(button => {
      button.scrollIntoView({ block: 'center' });
      const box = button.getBoundingClientRect();
      const hit = document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2);
      return !(hit && button.contains(hit));
    }).map(button => button.textContent.trim() || button.getAttribute('aria-label')));
    assert.deepEqual(covered, [], `covered buttons at ${viewport.width} px`);
    await dialog.getByRole('button', { name: 'Baixar e instalar' }).click({ timeout: 5000 });
    await page.waitForFunction(() => window.calls.some(([command]) => command === 'install_android_update'));
    assert.deepEqual(await page.evaluate(() => window.copied), []);
    await copy.click();
    assert.equal((await page.evaluate(() => window.copied)).length, 1);
    if (process.env.AEGIS_SHOTS) await page.screenshot({ path: `${process.env.AEGIS_SHOTS}/atualizacoes-${viewport.width}.png` });
    // A record that never reached Android has nothing to tell.
    await page.evaluate(() => { window.onlyStart = true; });
    await dialog.getByRole('button', { name: 'Verificar atualizações' }).click();
    await copy.waitFor({ state: 'detached' });
    await page.close();
  }
  console.log('update screen OK');
} finally { await browser.close(); await server.close(); }
