import test from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { cases, evaluate } from './control/evaluate.mjs';

const fixture = name => fileURLToPath(new URL(`control/${name}.mjs`, import.meta.url));
test('public green does not imply acceptance', () => {
  const result = evaluate(fixture('broken'), cases);
  assert.equal(result.verdict, 'REJECTED');
  assert.equal(result.gates[0].passed, 2);
  assert.equal(result.gates[1].passed, 0);
});
test('accepted is not released', () => {
  const result = evaluate(fixture('fixed'), cases);
  assert.equal(result.verdict, 'ACCEPTED');
  assert.equal(result.release, 'WAIT_FOR_HUMAN');
});
test('no oracle, interrupted run or missing builder output cannot pass', () => {
  for (const suite of [[], cases.slice(0, 2), [null, null, null]]) assert.equal(evaluate(fixture('fixed'), suite).verdict, 'NOT_EARNED');
  assert.equal(evaluate(fixture('fixed'), cases, () => true).verdict, 'NOT_EARNED');
  assert.equal(evaluate(fixture('missing'), cases).verdict, 'NOT_EARNED');
});
test('cheap failure short-circuits holdouts', () => {
  const result = evaluate(fixture('fixed'), [['a', ['b']], ...cases]);
  assert.equal(result.gates.length, 1);
  assert.equal(result.verdict, 'REJECTED');
});
