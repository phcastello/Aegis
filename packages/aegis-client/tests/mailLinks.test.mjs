// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import test from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';

const { prepareMailLinks } = await loadTypeScript('../src/services/mailLinks.ts');
const thread = id => `https://mail.google.com/mail/#all/${id}`;

test('a single notice keeps its sentence and gives one link', () => {
  const result = prepareMailLinks(`O prazo da entrega mudou para sexta.\n\n[Abrir no Gmail](${thread('a1')})`);
  assert.equal(result.content, 'O prazo da entrega mudou para sexta.');
  assert.deepEqual(result.links, [{ url: thread('a1'), label: 'Abrir no Gmail' }]);
});

test('a merged notice keeps one sentence and the label of each e-mail', () => {
  const result = prepareMailLinks('Você foi convidado para colaborar nos repositórios abempet/docker e abempet/site.\n' +
    `[abempet/docker](<${thread('a1')}>) · [abempet/site](<${thread('a2')}>)\n\nA fatura de dezembro venceu.\n[Abrir no Gmail](<${thread('a3')}>)`);
  assert.equal(result.content,
    'Você foi convidado para colaborar nos repositórios abempet/docker e abempet/site.\n\nA fatura de dezembro venceu.');
  assert.deepEqual(result.links.map(link => link.label), ['abempet/docker', 'abempet/site', 'Abrir no Gmail']);
});

test('older digests lose the repeated link text and get numbered links', () => {
  const result = prepareMailLinks(`**Gmail: 2 atualizações**\n\n- Primeiro aviso. [Abrir no Gmail](<${thread('a1')}>)\n` +
    `- Segundo aviso. [Abrir no Gmail](<${thread('a2')}>)`);
  assert.equal(result.content, '**Gmail: 2 atualizações**\n\n- Primeiro aviso.\n- Segundo aviso.');
  assert.deepEqual(result.links.map(link => link.label), ['E-mail 1', 'E-mail 2']);
});

test('other links and plain text are left alone', () => {
  const content = 'Veja [a página](https://example.com/mail/) e https://mail.google.com/mail/#all/a1 no texto.';
  assert.deepEqual(prepareMailLinks(content), { content, links: [] });
  assert.equal(prepareMailLinks(`[x](${thread('a1')}) [x](${thread('a1')})`).links.length, 1);
});

test('a link in the middle of a sentence stays in the sentence', () => {
  const content = `Veja [o e-mail da loja](${thread('a1')}) antes de pagar.`;
  assert.deepEqual(prepareMailLinks(content), { content, links: [] });
  const mixed = prepareMailLinks(`${content}\n[Abrir no Gmail](<${thread('a2')}>)`);
  assert.equal(mixed.content, content);
  assert.deepEqual(mixed.links, [{ url: thread('a2'), label: 'Abrir no Gmail' }]);
});
