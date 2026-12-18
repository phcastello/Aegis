// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

const source = readFileSync(new URL('../src/components/LegalNotices.vue', import.meta.url), 'utf8');
const readme = readFileSync(new URL('../../../README.md', import.meta.url), 'utf8');
const template = source.slice(source.indexOf('<template>'), source.indexOf('</template>'));
const notices = template.slice(0, template.indexOf('<details'));

test('About shows copyright, no-warranty and source link visibly before the expanders', () => {
  assert.ok(notices.includes('Copyright (C) 2026 Pedro Hasson Castello'), 'copyright line missing');
  assert.ok(notices.includes('Aegis — criada originalmente por'), 'original-author line missing');
  assert.ok(notices.includes('SEM GARANTIA') && notices.includes('seções 15 a 17 da licença'), 'no-warranty line missing');
  assert.ok(notices.includes('AGPL-3.0-only') && notices.includes('redistribuir'), 'permission line missing');
  assert.ok(notices.includes('Código-fonte do projeto') && notices.includes(':href="sourceUrl"'), 'source link missing');
  assert.ok(notices.includes('@click="followSource"') && notices.includes('@auxclick="followSource"'), 'source link must use the system browser');
  assert.ok(source.includes("const sourceUrl = 'https://github.com/phcastello/Aegis';"), 'source URL changed');
  assert.ok(readme.includes('https://github.com/phcastello/Aegis'), 'project repository URL missing from README');
});

test('the four full legal texts remain as expanders', () => {
  assert.equal((template.match(/<details/g) ?? []).length, 1);
  assert.equal((source.match(/\{ title: '/g) ?? []).length, 4);
  for (const file of ['LICENSE', 'ADDITIONAL_TERMS.md', 'AUTHORS.md', 'NOTICE.md'])
    assert.ok(source.includes(`'../../../../${file}?raw'`), `${file} not imported`);
});
