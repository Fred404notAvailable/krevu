import test from 'node:test';
import assert from 'node:assert/strict';
import { value } from '../src/value.js';

test('the value is one and two at once', () => {
  assert.equal(value, 1);
  assert.equal(value, 2);
});
