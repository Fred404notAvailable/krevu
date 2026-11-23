import { expect, test } from 'vitest';
import { parseFolder } from './folder';

test('accepts path-like folders and names the project after the last segment', () => {
  expect(parseFolder('~/code/my-app')).toEqual({ ok: true, path: '~/code/my-app', name: 'my-app' });
  expect(parseFolder('/home/ada/api/')).toEqual({ ok: true, path: '/home/ada/api', name: 'api' });
  expect(parseFolder('C:\\Users\\ada\\shop')).toEqual({ ok: true, path: 'C:\\Users\\ada\\shop', name: 'shop' });
  expect(parseFolder('D:/work/krevu-demo')).toEqual({ ok: true, path: 'D:/work/krevu-demo', name: 'krevu-demo' });
  expect(parseFolder('\\\\server\\share\\repo')).toMatchObject({ ok: true, name: 'repo' });
});

test('rejects text that is not a path, and bare roots', () => {
  for (const bad of ['jiopipjpj[', 'my-app', 'code/my-app', '', '   ', '~', '/', 'C:\\']) {
    expect(parseFolder(bad).ok, bad).toBe(false);
  }
});
