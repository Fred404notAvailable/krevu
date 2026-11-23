/** The Ring mark at 28 px and the lowercase wordmark. Always visible, every breakpoint. */
export function Wordmark() {
  return (
    <span className="flex items-center gap-2.5">
      <img src="/krevu-mark.svg" alt="" width={28} height={28} className="h-7 w-7 rounded-[7px]" />
      <span className="font-mono text-[17px] font-medium leading-none tracking-[-0.04em]">krevu</span>
    </span>
  );
}
