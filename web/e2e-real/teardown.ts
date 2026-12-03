import { execFileSync } from 'node:child_process';

/**
 * After the real-API tests: Playwright stops the API by killing it, so the API cannot remove its own
 * sandbox containers. Every container and network the API made carries its data folder as the label
 * krevu.datadir (docs/sandbox.md): remove the ones of this run's data folder. No container is left behind.
 */
export default function teardown() {
  const dir = process.env.KREVU_E2E_DATA;
  if (!dir || process.env.KREVU_E2E_DOCKER !== '1') return;
  const docker = (args: string[]) => execFileSync('docker', args, { encoding: 'utf8', timeout: 60_000 }).trim();
  try {
    const containers = docker(['ps', '-aq', '--filter', `label=krevu.datadir=${dir}`]).split(/\s+/).filter(Boolean);
    if (containers.length) docker(['rm', '-f', '-v', ...containers]);
    const networks = docker(['network', 'ls', '-q', '--filter', `label=krevu.datadir=${dir}`]).split(/\s+/).filter(Boolean);
    if (networks.length) docker(['network', 'rm', ...networks]);
  } catch (e) {
    console.warn(`Could not remove the test sandboxes: ${(e as Error).message}`);
  }
}
