import { renderToStaticMarkup } from 'react-dom/server';
import { MemoryRouter } from 'react-router';
import { describe, expect, it } from 'vitest';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { memoryStore } from '../../api/mock/storage';
import { SettingsPage } from './SettingsPage';

describe('Local passcode settings UI (Part D)', () => {
  it('shows local passcode control when backend exposes passcodeStatus', () => {
    const api = createMockApi({ store: memoryStore() });
    api.auth.passcodeStatus = () => ({ enabled: false, authenticated: true });
    const html = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <SettingsPage />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(html).toContain('data-testid="passcode-settings"');
    expect(html).toContain('Local passcode');
    expect(html).toContain('--reset-passcode');
  });
});
