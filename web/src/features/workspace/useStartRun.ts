import { useApi, useSettings } from '../../api';
import { useWorkspace } from './store';

export interface StartPromptExtras {
  mentions?: string[];
  attachments?: string[];
  testFirst?: boolean;
  secondOpinion?: boolean;
  generateDocs?: boolean;
}

/** Start a run in a new chat, or a follow-up run in an existing one. Blocked starts say why. */
export function useStartRun() {
  const api = useApi();
  const settings = useSettings();
  const setChat = useWorkspace((s) => s.setChat);
  const setBlocked = useWorkspace((s) => s.setBlocked);
  const setDraft = useWorkspace((s) => s.setDraft);

  const startNew = async (prompt: string, extras?: StartPromptExtras): Promise<boolean> => {
    const projectId = settings.projectId;
    if (!projectId || !prompt.trim()) return false;
    const chat = await api.chats.create({ projectId, prompt });
    try {
      const r = await api.runs.start({
        chatId: chat.id,
        prompt,
        ...(extras?.mentions?.length ? { mentions: extras.mentions } : {}),
        ...(extras?.attachments?.length ? { attachments: extras.attachments } : {}),
        ...(extras?.testFirst ? { testFirst: true } : {}),
        ...(extras?.secondOpinion ? { secondOpinion: true } : {}),
        ...(extras?.generateDocs ? { generateDocs: true } : {}),
      });
      if (!r.ok) {
        // Nothing ran: drop the empty chat and keep the prompt as a draft.
        api.chats.remove(chat.id);
        setBlocked(r.reason);
        setDraft(prompt);
        return false;
      }
    } catch (e) {
      api.chats.remove(chat.id);
      throw e;
    }
    setBlocked(null);
    setDraft('');
    setChat(projectId, chat.id);
    return true;
  };

  const followUp = async (chatId: string, prompt: string, extras?: StartPromptExtras): Promise<boolean> => {
    const r = await api.runs.start({
      chatId,
      prompt,
      ...(extras?.mentions?.length ? { mentions: extras.mentions } : {}),
      ...(extras?.attachments?.length ? { attachments: extras.attachments } : {}),
      ...(extras?.testFirst ? { testFirst: true } : {}),
      ...(extras?.secondOpinion ? { secondOpinion: true } : {}),
      ...(extras?.generateDocs ? { generateDocs: true } : {}),
    });
    if (!r.ok) { setBlocked(r.reason); return false; }
    api.chats.append(chatId, { role: 'user', text: prompt });
    setBlocked(null);
    useWorkspace.getState().resetRunUi();
    return true;
  };

  return { startNew, followUp };
}
