import { useNavigate } from 'react-router';
import { useApi } from '../../api';
import { useWorkspace } from '../workspace/store';

/** Open a chat in the Workspace: switch project if needed, restore its run, close the drawer. */
export function useOpenChat() {
  const api = useApi();
  const navigate = useNavigate();
  const setChat = useWorkspace((s) => s.setChat);
  return (chatId: string) => {
    const c = api.chats.get(chatId);
    if (!c) return;
    if (api.settings.get().projectId !== c.projectId) api.settings.update({ projectId: c.projectId });
    setChat(c.projectId, c.id);
    navigate('/');
  };
}
