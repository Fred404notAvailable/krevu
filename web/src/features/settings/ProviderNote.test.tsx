import { renderToStaticMarkup } from 'react-dom/server';
import { expect, test } from 'vitest';
import { ProviderNote } from './ProviderNote';

// Phase 7 Step A: Settings says when prompts reach the model through a gateway, and says nothing otherwise.
test('one line naming the gateway from the config', () => {
  const html = renderToStaticMarkup(<ProviderNote gateway="AICredits" />);
  expect(html).toContain('Prompts pass through AICredits before reaching the model.');
  expect(html).toContain('provider-note');
});

test("nothing for the provider's own API or the scripted model", () => {
  expect(renderToStaticMarkup(<ProviderNote />)).toBe('');
  expect(renderToStaticMarkup(<ProviderNote gateway="" />)).toBe('');
});
