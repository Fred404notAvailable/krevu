import test from 'node:test';
import assert from 'node:assert/strict';
import { add, remove } from '../src/todo.js';

test('add appends an open item', () => {
  assert.deepEqual(add([], 'milk'), [{ text: 'milk', done: false }]);
});

test('remove drops the item at the index', () => {
  assert.equal(remove(add(add([], 'a'), 'b'), 0)[0].text, 'b');
});
