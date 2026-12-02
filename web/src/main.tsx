import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
// Self-hosted fonts (no Google Fonts request). Martian Mono uses only 400 and 500.
import '@fontsource-variable/martian-mono/wght.css'
import '@fontsource/instrument-sans/400.css'
import '@fontsource/instrument-sans/500.css'
import '@fontsource/instrument-sans/600.css'
import './index.css'
import { App } from './App.tsx'
import { ApiProvider } from './api/ApiProvider.tsx'
import type { Api } from './api/interfaces.ts'
import { createMockApi } from './api/mock/index.ts'
import { MOCK_AUTH_DELAY_MS } from './config.ts'

// The mock backend (saved to localStorage) is the default. VITE_API=real uses the
// C# API through the dev proxy (docs/architecture.md).
async function makeApi(): Promise<Api> {
  if (import.meta.env.VITE_API === 'real') {
    const { createRealApi } = await import('./api/real/realApi.ts')
    return createRealApi({ authDelayMs: MOCK_AUTH_DELAY_MS })
  }
  const api = createMockApi({ authDelayMs: MOCK_AUTH_DELAY_MS })
  // Runs that were moving when the page closed carry on.
  api.engine.resumeAll()
  return api
}

const root = createRoot(document.getElementById('root')!)
makeApi().then(
  (api) => root.render(
    <StrictMode>
      <ApiProvider api={api}>
        <App />
      </ApiProvider>
    </StrictMode>,
  ),
  (e: unknown) => {
    console.error(e)
    root.render(<p style={{ padding: 24 }}>Krevu could not reach its API. Start it with scripts\dev.ps1 and reload.</p>)
  },
)
