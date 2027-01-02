// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';

const { chatModelSummary, creditNoticeText } = await loadTypeScript('../src/services/chatModelSettings.ts');

const settings = {
  model: 'claude-opus-5-6',
  reasoningEffort: 'high',
  saved: false,
  revision: 'r1',
  models: [{ id: 'claude-opus-5-6', label: 'Opus 5.6' }, { id: 'claude-sonnet-5-6', label: 'Sonnet 5.6' }],
  efforts: [{ id: 'low', label: 'Baixo' }, { id: 'high', label: 'Alto' }]
};

test('summary shows the catalog labels for the effective model and effort', () => {
  assert.equal(chatModelSummary(settings), 'Opus 5.6 · Alto');
  assert.equal(chatModelSummary({ ...settings, model: 'claude-sonnet-5-6', reasoningEffort: 'low' }), 'Sonnet 5.6 · Baixo');
});

test('summary falls back to the raw id when the catalog does not list it', () => {
  assert.equal(chatModelSummary({ ...settings, model: 'claude-x-1', reasoningEffort: 'max' }), 'claude-x-1 · max');
});

test('the credit line names who answers and who has no credit, and is empty with an older server', () => {
  assert.equal(creditNoticeText({ creditNotice: { outOfCredit: 'anthropic', answering: 'openai' } }), 'Respondendo pela OpenAI. A Anthropic está sem crédito.');
  assert.equal(creditNoticeText({ creditNotice: null }), '');
  assert.equal(creditNoticeText(settings), '');
});
