import { useState } from 'react';
import { useApi } from '../../api';
import { Button } from '../../components/Button';
import { Dialog } from '../../components/Dialog';
import { Field } from '../../components/auth/Field';
import { parseFolder } from '../../lib/folder';

/** Open an existing folder as a project, or locate a missing one. Only a path is accepted. */
export function OpenFolderDialog({ open, onClose, locateId }: { open: boolean; onClose: () => void; locateId?: string }) {
  const api = useApi();
  const [folder, setFolder] = useState('');
  const [err, setErr] = useState<string | undefined>();
  const parsed = folder.trim() ? parseFolder(folder) : null;

  const done = () => { setFolder(''); setErr(undefined); onClose(); };
  const submit = async () => {
    const r = parseFolder(folder);
    if (!r.ok) { setErr(r.error); return; }
    if (locateId) api.projects.locate(locateId, r.path);
    else {
      try {
        api.settings.update({ projectId: (await api.projects.add(r.path)).id });
      } catch (e) {
        setErr(e instanceof Error ? e.message : 'That folder could not be opened.');
        return;
      }
    }
    done();
  };

  return (
    <Dialog open={open} onClose={onClose} title={locateId ? 'Locate folder' : 'Open an existing folder'}>
      <h2 className="m-0 text-[16px] font-semibold leading-6">{locateId ? 'Locate folder' : 'Open an existing folder'}</h2>
      <p className="mt-1 text-[13px] leading-5 text-mute">{locateId ? 'Where is this project now? The chat becomes editable again.' : 'Krevu reads the folder on this machine. Nothing leaves it.'}</p>
      <form className="mt-4" onSubmit={(e) => { e.preventDefault(); void submit(); }} noValidate>
        <Field id="open-folder" label="Folder path" placeholder="~/code/my-app" value={folder} error={err} spellCheck={false} autoComplete="off" onChange={(e) => { setFolder(e.target.value); setErr(undefined); }} />
        <p className="m-0 mt-2 min-h-5 text-[12px] leading-4 text-mute" aria-live="polite">
          {parsed?.ok ? <>Project <span className="text-bone">{parsed.name}</span> · <span className="font-mono">{parsed.path}</span></> : 'A drive letter (C:\\), / or ~ at the start.'}
        </p>
        <div className="mt-5 flex flex-wrap justify-end gap-2">
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
          {locateId ? (
            <Button variant="primary" type="submit">Use this folder</Button>
          ) : (
            <>
              <Button type="submit">Open folder</Button>
              <Button variant="primary" onClick={() => { void api.projects.addDemo().then((p) => { api.settings.update({ projectId: p.id }); done(); }); }}>Use demo project</Button>
            </>
          )}
        </div>
      </form>
    </Dialog>
  );
}
