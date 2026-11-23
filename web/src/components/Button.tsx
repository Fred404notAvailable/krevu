import { forwardRef, useRef, type ButtonHTMLAttributes, type ReactNode } from 'react';
import { ParticleRim, ParticleIcon, type ParticleHandle } from '../particles/ParticleSurface';
import type { IconName } from '../particles/surfaceShapes';

type Variant = 'primary' | 'secondary' | 'ghost';

export interface ButtonProps extends Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'children'> {
  /** primary: bone with ink text and a particle rim (the one main action). secondary: solid graphite. ghost: text only. */
  variant?: Variant;
  /** md is 32 px tall, sm (compact) is 28 px. */
  size?: 'sm' | 'md';
  icon?: IconName;
  /** Keyboard shortcut shown on the button, e.g. "A" or "Ctrl K". */
  kbd?: string;
  children: ReactNode;
  className?: string;
  /** Full width. */
  block?: boolean;
  /** Override the rim. Only the primary action on a screen should have one (CLAUDE.md rule 1). */
  rim?: boolean;
}

const STYLE: Record<Variant, string> = {
  primary: 'bg-bone text-ink',
  secondary: 'bg-graphite text-bone hover:bg-line',
  ghost: 'bg-transparent text-mute hover:text-bone',
};

/** A button. A rim marks importance: only the primary action gets one, and its click bursts the rim. */
export const Button = forwardRef<HTMLButtonElement, ButtonProps>(function Button(
  { variant = 'secondary', size = 'md', icon, kbd, children, className = '', block = false, rim, onClick, disabled, type = 'button', ...rest },
  ref,
) {
  const rimRef = useRef<ParticleHandle>(null);
  const withRim = rim ?? variant === 'primary';
  const h = size === 'sm' ? 'h-7 px-2.5 text-[13px] gap-1.5' : 'h-8 px-3 text-sm gap-2';
  const radius = 8;
  const button = (
    <button
      ref={ref}
      type={type}
      disabled={disabled}
      onClick={(e) => {
        rimRef.current?.kick(110);
        onClick?.(e);
      }}
      className={`flex items-center justify-center whitespace-nowrap font-medium disabled:cursor-not-allowed disabled:opacity-60 ${block ? 'w-full' : ''} ${h} ${STYLE[variant]} ${variant === 'ghost' ? 'px-1.5' : ''} ${className}`}
      style={{ borderRadius: radius }}
      {...rest}
    >
      {icon && <ParticleIcon name={icon} className={size === 'sm' ? 'h-4 w-4' : 'h-[18px] w-[18px]'} />}
      {children}
      {kbd && <Kbd tone={variant === 'primary' ? 'ink' : 'bone'}>{kbd}</Kbd>}
    </button>
  );
  if (!withRim) return block ? <div className="w-full">{button}</div> : button;
  return (
    <ParticleRim ref={rimRef} radius={radius} dim={disabled} className={block ? 'block w-full' : 'inline-block'}>
      {button}
    </ParticleRim>
  );
});

export function Kbd({ children, tone = 'bone' }: { children: ReactNode; tone?: 'bone' | 'ink' }) {
  return (
    <kbd className={`rounded px-1.5 py-0.5 font-mono text-[10px] leading-none ${tone === 'ink' ? 'bg-ink/10 text-ink' : 'bg-void text-mute'}`}>
      {children}
    </kbd>
  );
}

/** A plain text button for dense places (menus, rows). Underlined, no rim. */
export function TextButton({ children, className = '', ...rest }: ButtonHTMLAttributes<HTMLButtonElement>) {
  return (
    <button type="button" className={`rounded text-sm text-bone underline underline-offset-4 hover:text-mute disabled:text-mute disabled:no-underline ${className}`} {...rest}>
      {children}
    </button>
  );
}
