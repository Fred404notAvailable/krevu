import { expect, test } from 'vitest';
import { fuzzyFilter, fuzzyScore, searchFiles } from './fuzzy';

test('fuzzy matching is a subsequence match that prefers tight, file-name matches', () => {
  expect(fuzzyScore('usts', 'tests/users.test.ts')).toBeGreaterThanOrEqual(0);
  expect(fuzzyScore('xyz', 'src/users.ts')).toBe(-1);
  expect(fuzzyFilter(['src/auth.ts', 'src/users.ts', 'README.md'], 'auth', (s) => s)[0]).toBe('src/auth.ts');
  expect(fuzzyFilter(['Open recent chat', 'Open IDE', 'Pause'], 'chat', (s) => s)).toEqual(['Open recent chat']);
});

test('search across files returns path, line and text', () => {
  const r = searchFiles([{ path: 'a.ts', content: 'one\nrequireAuth()\nthree' }, { path: 'b.ts', content: 'none' }], 'requireauth');
  expect(r).toEqual([{ path: 'a.ts', line: 2, text: 'requireAuth()' }]);
});
