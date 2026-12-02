import { useApi, useSettings } from '../../api';
import { useWorkspace } from './store';

/** Start a run in a new chat, or a follow-up run in an existing one. Blocked starts say why. */
export function useStartRun() {
  const api = useApi();
  const settings = useSettings();
  const setChat = useWorkspace((s) => s.setChat);
  const setBlocked = useWorkspace((s) => s.setBlocked);
  const setDraft = useWorkspace((s) => s.setDraft);

  const startNew = async (prompt: string): Promise<boolean> => {
    const projectId = settings.projectId;
    if (!projectId || !prompt.trim()) return false;
    const chat = await api.chats.create({ projectId, prompt });
    const r = await api.runs.start({ chatId: chat.id, prompt });
    if (!r.ok) {
      // Nothing ran: drop the empty chat and keep the prompt as a draft.
      api.chats.remove(chat.id);
      setBlocked(r.reason);
      setDraft(prompt);
      return false;
    }
    setBlocked(null);
    setDraft('');
    setChat(projectId, chat.id);
    return true;
  };

  const followUp = async (chatId: string, prompt: string): Promise<boolean> => {
    api.chats.append(chatId, { role: 'user', text: prompt });
    const r = await api.runs.start({ chatId, prompt });
    if (!r.ok) { setBlocked(r.reason); return false; }
    setBlocked(null);
    useWorkspace.getState().resetRunUi();
    return true;
  };

  return { startNew, followUp };
}
