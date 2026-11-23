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
import { createMockApi } from './api/mock/index.ts'
import { MOCK_AUTH_DELAY_MS } from './config.ts'

// M1 runs on the in-memory mock backend (saved to localStorage). M2 swaps in a real one here.
const api = createMockApi({ authDelayMs: MOCK_AUTH_DELAY_MS })
// Runs that were moving when the page closed carry on.
api.engine.resumeAll()

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <ApiProvider api={api}>
      <App />
    </ApiProvider>
  </StrictMode>,
)
