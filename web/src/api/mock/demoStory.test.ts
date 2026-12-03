import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import demoProject from './demoProject.json';
import demoStory from './demoStory.json';

/** The mock plays the same demo as the real API and the worker: its copies must equal the contracts. */
describe('the mock\'s demo', () => {
  const contract = (name: string) => JSON.parse(readFileSync(new URL(`../../../../contracts/${name}`, import.meta.url), 'utf-8'));
  it('is contracts/demo-project.json', () => expect(demoProject).toEqual(contract('demo-project.json')));
  it('tells contracts/demo-story.json', () => expect(demoStory).toEqual(contract('demo-story.json')));
});
