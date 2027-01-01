// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { coveragePercent, coverageText, dayText, lateText, nextLookText, subjectDetail, tooBigText } from '../.test-build/services/initiative.js';

const status = (extra = {}) => ({ recent: [], nextRunAt: '2027-01-02T13:10:00+00:00', covered: 230, pool: 1382, problem: null, looks: null, passSince: '2026-12-25', late: false, boundDays: 14, subjects: [], ...extra });

test('a day is shown as day, month, year with no time zone shift', () => {
  assert.equal(dayText('2027-01-05'), '05/01/2027');
  assert.equal(dayText('2027-01-05T00:00:00Z'), '05/01/2027');
});

test('the coverage says how much memory was gone through and since when, and when the pass is complete', () => {
  assert.equal(coverageText(status()), 'Já passei por 230 de 1.382 memórias desde 25/12/2026.');
  assert.equal(coveragePercent(status()), 17);
  assert.equal(coverageText(status({ covered: 1382 })), 'Passei por todas as 1.382 memórias neste ciclo desde 25/12/2026.');
  assert.equal(coverageText(status({ pool: 0, covered: 0 })), 'Ainda não passei pelas suas memórias.');
  assert.equal(coveragePercent(status({ pool: 0, covered: 0 })), 0);
  assert.equal(coverageText(status({ passSince: null })), 'Já passei por 230 de 1.382 memórias.');
});

test('the next look is a limit in the reference zone, never an hour promised', () => {
  assert.match(nextLookText(status()), /no mais tardar, até 02\/01\/2027 às 10:10\./);
  assert.equal(nextLookText(status({ nextRunAt: null })), 'Ainda não há uma próxima olhada marcada.');
});

test('a late pass says so with the bound in days', () => {
  assert.match(lateText(status({ late: true })), /a cada 14 dias/);
});

test('a subject line says when, told or silent, and why', () => {
  assert.equal(subjectDetail({ subject: 'X', question: null, date: '2026-12-25', told: false, why: 'a pesquisa não achou fonte oficial', next: '2027-02-23' }),
    '25/12/2026 · Fiquei em silêncio · a pesquisa não achou fonte oficial');
  assert.equal(subjectDetail({ subject: 'X', question: null, date: '2026-12-25', told: true, why: 'era novidade', next: null }), '25/12/2026 · Avisei · era novidade');
});

test('a notice held for the end of the conversation is not told yet', () => {
  assert.equal(subjectDetail({ subject: 'X', question: null, date: '2026-12-25', told: false, waiting: true, why: 'guardei o aviso: espero a conversa terminar para te contar', next: null }),
    '25/12/2026 · Aviso guardado · guardei o aviso: espero a conversa terminar para te contar');
});

test('a memory too big for the bound says so in thousands of characters, and the late text names that cause', () => {
  const big = status({ late: true, longestWaitDays: 18, tooBig: true, memoryChars: 1_370_000, readableChars: 1_487_000 });
  assert.match(tooBigText(big), /grandes demais para eu passar por todas a cada 14 dias.*1\.370 mil caracteres.*1\.487 mil/);
  assert.match(lateText(big), /há 18 dias sem ser lida/);
  assert.match(lateText(big), /grandes demais/);
  assert.doesNotMatch(lateText(big), /servidor parado/);
  assert.match(lateText(status({ late: true })), /servidor parado/);
});
