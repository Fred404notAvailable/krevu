/** Show a secret as its first and last four characters. */
export const mask = (key: string) => (key.length <= 8 ? '••••' : `${key.slice(0, 4)}••••${key.slice(-4)}`);

export const money = (usd: number) => `$${usd.toFixed(2)}`;

export const moneyWithInr = (usd: number, inrRate?: number) =>
  inrRate && inrRate > 0 ? `${money(usd)} (₹${(usd * inrRate).toFixed(2)})` : money(usd);

export function duration(ms: number): string {
  const s = Math.round(ms / 1000);
  return s < 60 ? `${s} s` : `${Math.floor(s / 60)} min ${s % 60} s`;
}

/** "14:05", "Yesterday", "3 Nov". */
export function when(at: number, now = Date.now()): string {
  const d = new Date(at), n = new Date(now);
  if (d.toDateString() === n.toDateString()) return d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  if (d.toDateString() === new Date(now - 86_400_000).toDateString()) return 'Yesterday';
  return d.toLocaleDateString([], { day: 'numeric', month: 'short' });
}
