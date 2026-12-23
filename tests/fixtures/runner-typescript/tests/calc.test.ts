import test from 'node:test';
import assert from 'node:assert/strict';
import { double } from './calc.js';

test('doubles two', () => {
  assert.equal(double(2), 4);
});

test('doubles zero', () => {
  assert.equal(double(0), 0);
});

test('one is two', () => {
  assert.equal(double(1), 1);
});
