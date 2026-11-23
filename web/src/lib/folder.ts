/**
 * A project folder must look like a path: a drive letter (C:\ or C:/), a UNC
 * share (\\server\share), a leading / or a leading ~. The project is named after
 * its last folder; the full path is kept as the project's folder.
 */
export type FolderResult = { ok: true; path: string; name: string } | { ok: false; error: string };

const PATH_LIKE = /^(?:[A-Za-z]:[\\/]|\\\\|\/|~(?:[\\/]|$))/;

export function parseFolder(input: string): FolderResult {
  const path = input.trim().replace(/[\\/]+$/, '');
  if (!path) return { ok: false, error: 'Enter a folder path, for example ~/code/my-app or C:\\code\\my-app.' };
  if (!PATH_LIKE.test(input.trim())) return { ok: false, error: 'That is not a folder path. Start with a drive letter (C:\\), / or ~, for example ~/code/my-app.' };
  const segments = path.split(/[\\/]+/).filter((s) => s && s !== '~' && !/^[A-Za-z]:$/.test(s));
  const name = segments.at(-1);
  if (!name) return { ok: false, error: 'Choose a project folder inside it, for example ~/code/my-app.' };
  return { ok: true, path, name };
}
