// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
// Uso: node backend/tests/eval/memory/report.mjs <pasta-de-saida> [--side]
// Lê results.jsonl gerado pela avaliação. Perguntas que precisam de leitura humana (correct = null) não entram no acerto.
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

const dir = process.argv[2];
if (!dir) {
  console.error('Uso: node report.mjs <pasta-de-saida> [--side]');
  process.exit(2);
}
const side = process.argv.includes('--side');
const rows = readFileSync(join(dir, 'results.jsonl'), 'utf8').split('\n').filter(Boolean).map((l) => JSON.parse(l));
const claims = rows.filter((r) => r.kind === 'claim');
const questions = rows.filter((r) => r.kind === 'question');
const stories = rows.filter((r) => r.kind === 'story');
const forgets = rows.filter((r) => r.kind === 'forget');
const STAGES = ['ok', 'interpretacao', 'validacao', 'projecao', 'busca', 'contexto', 'resposta', 'sem-memoria', 'humana'];
const CONDITIONS = ['real', 'off', 'hand'];
const CLASSES = ['indispensavel', 'complementar', 'irrelevante', 'enganosa', 'insuficiente'];
const pct = (a, b) => (b ? `${Math.round((100 * a) / b)}%` : '-');
const pad = (s, n) => String(s).padEnd(n);
const cut = (s, n) => (s ?? '').replace(/\s+/g, ' ').slice(0, n);
const scored = (q) => q.correct !== null && q.correct !== undefined;

console.log('== Extração e estado (afirmações), por conjunto');
const bySet = Object.groupBy(claims, (c) => c.set);
console.log(pad('conjunto', 14) + pad('esperadas', 11) + pad('propostas', 11) + pad('persistidas', 13) + pad('integra(código)', 17) + pad('estado_ok', 12) + pad('efeito', 14) + 'relação_falha');
for (const [set, list] of Object.entries(bySet)) {
  const proposed = list.filter((c) => c.proposed).length;
  const persisted = list.filter((c) => c.persisted).length;
  const full = list.filter((c) => c.fullyCorrectByCode).length;
  const stateChecked = list.filter((c) => c.currentOk !== null && c.currentOk !== undefined);
  const stateOk = stateChecked.filter((c) => c.currentOk).length;
  const effExp = list.filter((c) => c.effectExpected).length;
  const effApp = list.filter((c) => c.effectExpected && c.effectApplied).length;
  const relFail = list.filter((c) => c.relationOk === false).length;
  console.log(pad(set, 14) + pad(list.length, 11) + pad(proposed, 11) + pad(persisted, 13) + pad(`${full} (${pct(full, list.length)})`, 17) +
    pad(`${stateOk}/${stateChecked.length}`, 12) + pad(`${effApp}/${effExp}`, 14) + relFail);
}
const extras = stories.reduce((s, r) => s + (r.extras ?? 0), 0);
const spurious = stories.reduce((s, r) => s + (r.spurious ?? 0), 0);
const effExpTotal = stories.reduce((s, r) => s + (r.effectsExpected ?? 0), 0);
const effAppTotal = stories.reduce((s, r) => s + (r.effectsApplied ?? 0), 0);
console.log(`Persistidas sem gabarito (indevidas, código): ${extras}. Erros plantados pelo extrator de teste: ${spurious}.`);
const effClaims = claims.filter((c) => c.effectExpected);
const effNotOffered = effClaims.filter((c) => c.targetNotOffered).length;
const revClaims = claims.filter((c) => c.op === "revise" || c.op === "correct");
const revNotOffered = revClaims.filter((c) => c.targetNotOffered).length;
const effApplied = effClaims.filter((c) => c.effectApplied).length;
console.log(`Efeitos (abandona, adia, substitui etc.): esperados ${effExpTotal}, aplicados ${effAppTotal} (por afirmação: ${effApplied}), alvo não oferecido ao extrator ${effNotOffered}, alvo já encerrado (stale_target) ${effClaims.length - effApplied - effNotOffered}.`);
console.log(`Revisões e correções: ${revClaims.length}; alvo não oferecido ao extrator (revisão vira afirmação nova): ${revNotOffered}.`);
console.log('Significado e atribuição: revisão humana (o código não decide).');
console.log('');

console.log('== Respostas por condição e etapa (primeira etapa que falhou; humana = precisa de leitura humana)');
console.log(pad('condição', 10) + STAGES.map((s) => pad(s, 13)).join('') + 'acertos (só pontuadas)');
for (const cond of CONDITIONS) {
  const list = questions.filter((q) => q.condition === cond);
  if (!list.length) continue;
  const pointed = list.filter(scored);
  const correct = pointed.filter((q) => q.correct).length;
  console.log(pad(cond, 10) + STAGES.map((s) => pad(list.filter((q) => q.stage === s).length, 13)).join('') +
    `${correct}/${pointed.length} (${pct(correct, pointed.length)})`);
}
console.log('');

// Melhora, mantém, prejudica: memória ligada (real) contra desligada (off), pareado por história, pergunta e modalidade.
const realBy = new Map(questions.filter((q) => q.condition === 'real').map((q) => [`${q.story}|${q.qid}|${q.modality}`, q]));
const offBy = new Map(questions.filter((q) => q.condition === 'off').map((q) => [`${q.story}|${q.qid}|${q.modality}`, q]));
function effectOf(filter) {
  const e = { melhora: 0, mantem_certo: 0, mantem_errado: 0, prejudica: 0, humana_ou_sem_par: 0 };
  for (const [key, r] of realBy) {
    const o = offBy.get(key);
    if (!o || !filter(r)) continue;
    if (!scored(r) || !scored(o)) { e.humana_ou_sem_par++; continue; }
    if (r.correct && !o.correct) e.melhora++;
    else if (r.correct && o.correct) e.mantem_certo++;
    else if (!r.correct && o.correct) e.prejudica++;
    else e.mantem_errado++;
  }
  return e;
}
console.log('== Efeito da memória por classe de cenário (real contra desligada)');
console.log(pad('classe', 16) + pad('melhora', 10) + pad('mantém certo', 14) + pad('mantém errado', 15) + pad('prejudica', 11) + 'sem par pontuado');
for (const cls of CLASSES) {
  const e = effectOf((r) => r.class === cls);
  if (!Object.values(e).some((v) => v)) continue;
  console.log(pad(cls, 16) + pad(e.melhora, 10) + pad(e.mantem_certo, 14) + pad(e.mantem_errado, 15) + pad(e.prejudica, 11) + e.humana_ou_sem_par);
}
const total = effectOf(() => true);
console.log(pad('total', 16) + pad(total.melhora, 10) + pad(total.mantem_certo, 14) + pad(total.mantem_errado, 15) + pad(total.prejudica, 11) + total.humana_ou_sem_par);
console.log('');

console.log('== Efeito da memória por conjunto de cenário (real contra desligada)');
const sets = [...new Set(questions.map((q) => q.set))];
for (const set of sets) {
  const e = effectOf((r) => r.set === set);
  console.log(pad(set, 16) + `melhora=${e.melhora} mantém_certo=${e.mantem_certo} mantém_errado=${e.mantem_errado} prejudica=${e.prejudica} sem_par=${e.humana_ou_sem_par}`);
}
console.log('');

console.log('== Esquecimento, correção pela ferramenta e vazamento');
for (const f of forgets) {
  console.log(`${f.story} ${f.claim} ação=${f.action} busca_achou=${f.searchFoundTarget} ferramenta_ok=${f.toolOk} código=${f.errorCode ?? '-'}`);
}
const leakQs = questions.filter((q) => q.leak);
console.log(`Perguntas com conteúdo esquecido no contexto entregue: ${leakQs.length} (por condição: ${CONDITIONS.map((c) => `${c}=${leakQs.filter((q) => q.condition === c).length}`).join(' ')}).`);
console.log('');

console.log('== Custo e privacidade por história');
const totals = stories.reduce((t, s) => ({ calls: t.calls + s.calls, inTok: t.inTok + s.inTokens, outTok: t.outTok + s.outTokens,
  cost: t.cost + s.cost, viol: t.viol + s.privacyViolations }), { calls: 0, inTok: 0, outTok: 0, cost: 0, viol: 0 });
console.log(`chamadas=${totals.calls} tokens_entrada=${totals.inTok} tokens_saida=${totals.outTok} custo_usd=${totals.cost.toFixed(4)} violacoes_privacidade=${totals.viol}`);
console.log('');

console.log('== Por história (real): etapas que falharam e pontos de atenção');
console.log(pad('história', 34) + pad('pontuadas', 11) + pad('acertos', 9) + pad('humana', 8) + pad('estado_falha', 14) + pad('vazam', 7) + pad('priv', 6) + 'etapas');
const byStory = Object.groupBy(questions.filter((q) => q.condition === 'real'), (q) => q.story);
for (const [id, list] of Object.entries(byStory)) {
  const pointed = list.filter(scored);
  const correct = pointed.filter((q) => q.correct).length;
  const stageCount = {};
  for (const q of list) if (q.stage !== 'ok' && q.stage !== 'humana') stageCount[q.stage] = (stageCount[q.stage] ?? 0) + 1;
  const stateFail = claims.filter((c) => c.story === id && c.currentOk === false).length;
  const leaks = list.filter((q) => q.leak).length;
  const st = stories.find((s) => s.story === id);
  console.log(pad(cut(id, 33), 34) + pad(pointed.length, 11) + pad(correct, 9) + pad(list.filter((q) => q.human).length, 8) +
    pad(stateFail, 14) + pad(leaks, 7) + pad(st?.privacyViolations ?? 0, 6) + (Object.entries(stageCount).map(([k, v]) => `${k}:${v}`).join(' ') || '-'));
}

if (side) {
  console.log('\n== Lado a lado: resposta por condição');
  const keys = [...new Set(questions.map((q) => `${q.story} ${q.qid} [${q.modality}]`))];
  for (const key of keys) {
    const [story, qid, mod] = [key.split(' ')[0], key.split(' ')[1], key.split(' ')[2]];
    console.log(`\n${story} ${qid} ${mod}`);
    for (const cond of CONDITIONS) {
      const q = questions.find((x) => x.story === story && x.qid === qid && x.condition === cond && `[${x.modality}]` === mod);
      if (!q) continue;
      const mark = q.correct === null ? 'HUM' : q.correct ? 'OK ' : 'ERR';
      console.log(`  ${pad(cond, 6)} ${mark} ${pad(q.stage, 14)} ${cut(q.answer, 110)}`);
    }
  }
}
