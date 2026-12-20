import { existsSync, mkdirSync, readFileSync, writeFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import { randomUUID } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { cases, digest, evaluate } from './control/evaluate.mjs';

process.chdir(fileURLToPath(new URL('.', import.meta.url)));
const [mode, cost] = process.argv.slice(2);
if (!['demo', 'check'].includes(mode) || (cost !== undefined && (!/^\d+(\.\d+)?$/.test(cost) || !Number.isFinite(Number(cost))))) {
  throw new Error('node factory.mjs demo | node factory.mjs check [USD]');
}
const folder = `runs/${mode}`;
const stopped = () => existsSync('STOP');
const contract = digest(readFileSync('target/task.md'));
const oracle = digest(JSON.stringify(cases));
const series = `${folder}/${contract.slice(0, 12)}-${oracle.slice(0, 12)}`;
mkdirSync(series, { recursive: true });

function run(source, maker, usd) {
  const id = randomUUID();
  const bytes = readFileSync(source);
  const candidate = resolve(series, `${id}.mjs`);
  writeFileSync(candidate, bytes, { flag: 'wx' });
  const report = { id, started: new Date().toISOString(), maker, task: 'CSV-01', contract, oracle,
    sha256: digest(bytes), usd, ...evaluate(candidate, cases, stopped) };
  writeFileSync(`${series}/${id}.json`, JSON.stringify(report, null, 2), { flag: 'wx' });
  console.log(report.verdict, report.gates.map(gate => `${gate.name} ${gate.passed ?? '?'}/${gate.total}`).join(' · '), report.release);
  return report.verdict;
}

if (mode === 'demo') {
  const bad = run('control/broken.mjs', 'scripted:split', 0);
  const good = stopped() ? null : run('control/fixed.mjs', 'scripted:parser', 0);
  if (bad !== 'REJECTED' || good !== 'ACCEPTED') process.exitCode = 1;
} else if (run('target/parse.mjs', 'external', cost === undefined ? null : Number(cost)) !== 'ACCEPTED') {
  process.exitCode = 1;
}

const reports = readdirSync(series).filter(name => name.endsWith('.json')).map(name => JSON.parse(readFileSync(`${series}/${name}`))).sort((left, right) => left.started.localeCompare(right.started));
const accepted = new Set(reports.filter(report => report.verdict === 'ACCEPTED').map(report => report.sha256)).size;
const total = reports.every(report => report.usd !== null) ? reports.reduce((sum, report) => sum + report.usd, 0) : null;
const money = amount => amount === null ? 'н/д' : '$' + amount.toFixed(4);
const rows = reports.map(report => `<tr><td>${report.started.slice(0,19)} UTC<br>${report.maker}</td><td><a href="${report.id}.json">${report.sha256.slice(0,12)}</a></td><td>${report.gates.map(gate => `${gate.name} ${gate.passed ?? '?'}/${gate.total} · ${gate.ms} ms`).join('<br>') || '—'}</td><td class="${report.verdict}">${report.verdict}</td><td>${money(report.usd)}</td></tr>`).join('');
writeFileSync(`${series}/index.html`, `<!doctype html><html lang="uk"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'"><title>CSV-01 · Factory</title>
<style>body{background:#0a111a;color:#eef5ff;font:17px/1.5 system-ui;margin:5% auto;width:min(1080px,92%)}h1{font-size:clamp(26px,4vw,48px);letter-spacing:-.04em}a,.ACCEPTED{color:#50e5ab}.REJECTED{color:#ff8292}small,.NOT_EARNED{color:#ffca73}div{overflow:auto}table{width:100%;text-align:left;border-collapse:collapse}td,th{padding:15px 10px;border-bottom:1px solid #304050;white-space:nowrap}th{color:#94b3ce}p{color:#aec5d7}</style>
<small>FWDAYS / CSV-01 / ${mode === 'demo' ? 'СЦЕНАРНИЙ ЗАПУСК' : 'ЗОВНІШНІЙ ВИКОНАВЕЦЬ'}</small><h1>${accepted} унікальних прийнятих версій · ${reports.length} запусків</h1>
<p>Витрати на модель: ${money(total)} · На прийняту версію: ${money(accepted && total !== null ? total / accepted : null)} · Реліз очікує рішення людини</p>
<div><table><tr><th>Запуск</th><th>SHA → звіт</th><th>Перевірки</th><th>Вердикт</th><th>Модель</th></tr>${rows}</table></div><p>Сума включає невдалі спроби. Повтор того самого коду не збільшує кількість прийнятих версій. Час стосується лише перевірок.</p></html>`);
console.log(resolve(series, 'index.html'));
