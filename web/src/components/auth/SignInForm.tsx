import { useEffect, useRef, useState, type FormEvent, type ReactNode, type RefObject } from 'react';
import { Field, PasswordField } from './Field';
import { ParticleRim, ParticleIcon, ParticleLoader, StatusDot, type ParticleHandle } from '../../particles/ParticleSurface';
import type { Tone } from '../../particles/surfaceEngine';
import type { IconName } from '../../particles/surfaceShapes';
import { useApi, type SignInResult } from '../../api';
import { MAX_FAILED_ATTEMPTS, LOCKOUT_SECONDS } from '../../config';

export type SignInStatus = 'idle' | 'submitting' | 'success' | 'wrong' | 'network' | 'locked';

interface Props {
  emailRef: RefObject<HTMLInputElement | null>;
  /** Every status change, so the page can drive the scene and the panel rim. */
  onStatus: (s: SignInStatus, user?: SignInResult['user']) => void;
}

const EMAIL_RE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

/** A button inside a particle rim. Click bursts the rim; disabled dims it. */
function RimButton({
  variant, disabled, onClick, type = 'button', children,
}: {
  variant: 'primary' | 'secondary';
  disabled?: boolean;
  onClick?: () => void;
  type?: 'button' | 'submit';
  children: ReactNode;
}) {
  const rim = useRef<ParticleHandle>(null);
  const cls = variant === 'primary' ? 'bg-bone text-ink' : 'bg-graphite text-bone';
  return (
    <ParticleRim ref={rim} radius={10} dim={disabled} className="block">
      <button
        type={type}
        disabled={disabled}
        onClick={() => {
          rim.current?.kick(130);
          onClick?.();
        }}
        className={`flex h-11 w-full items-center justify-center gap-2.5 rounded-[10px] px-4 text-[15px] font-medium disabled:cursor-not-allowed ${cls}`}
      >
        {children}
      </button>
    </ParticleRim>
  );
}

function Notice({ tone, role, children, action }: { tone: Tone; role: 'alert' | 'status'; children: ReactNode; action?: ReactNode }) {
  return (
    <div role={role} className="flex items-center gap-3 rounded-[10px] bg-graphite px-3.5 py-3 text-sm text-bone">
      <StatusDot tone={tone} />
      <div className="min-w-0 flex-1">{children}</div>
      {action}
    </div>
  );
}

function OAuthButton({ label, icon, disabled, onClick }: { label: string; icon: IconName; disabled: boolean; onClick: () => void }) {
  return (
    <RimButton variant="secondary" disabled={disabled} onClick={onClick}>
      <ParticleIcon name={icon} />
      {label}
    </RimButton>
  );
}

export function SignInForm({ emailRef, onStatus }: Props) {
  const [mode, setMode] = useState<'signin' | 'signup'>('signin');
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [remember, setRemember] = useState(false);
  const [errors, setErrors] = useState<{ email?: string; password?: string }>({});
  const [status, setStatusState] = useState<SignInStatus>('idle');
  const [errorMsg, setErrorMsg] = useState('Email or password is incorrect.');
  const [fails, setFails] = useState(0);
  const [lockLeft, setLockLeft] = useState(0);
  const pwRef = useRef<HTMLInputElement>(null);
  const onStatusRef = useRef(onStatus);

  useEffect(() => {
    onStatusRef.current = onStatus;
  }, [onStatus]);

  const { auth } = useApi();
  const [oauthNote, setOauthNote] = useState<string | null>(null);
  const oauth = (provider: 'github' | 'google', name: string) => {
    auth.oauthRedirect(provider);
    setOauthNote(`${name} sign-in isn't available in this preview. Use your email and password.`);
  };

  const setStatus = (s: SignInStatus, user?: SignInResult['user']) => {
    setStatusState(s);
    onStatusRef.current(s, user);
  };

  // Lockout countdown.
  useEffect(() => {
    if (status !== 'locked') return;
    const t = window.setTimeout(() => {
      if (lockLeft > 1) {
        setLockLeft(lockLeft - 1);
        return;
      }
      setFails(0);
      setStatusState('idle');
      onStatusRef.current('idle');
    }, 1000);
    return () => clearTimeout(t);
  }, [status, lockLeft]);

  const submitting = status === 'submitting';
  const locked = status === 'locked';
  const busy = submitting || locked || status === 'success';

  const validate = () => {
    const e: { email?: string; password?: string } = {};
    if (!email.trim()) e.email = 'Enter your email address.';
    else if (!EMAIL_RE.test(email.trim())) e.email = 'Enter a valid email address.';
    if (!password) e.password = 'Enter your password.';
    setErrors(e);
    if (e.email) emailRef.current?.focus();
    else if (e.password) pwRef.current?.focus();
    return !e.email && !e.password;
  };

  const submit = async () => {
    if (busy || !validate()) return;
    setStatus('submitting');
    let res: SignInResult;
    try {
      if (typeof navigator !== 'undefined' && navigator.onLine === false) throw new Error('offline');
      if (mode === 'signup' && auth.signUp) {
        res = await auth.signUp({ name: name.trim(), email: email.trim(), password, remember });
      } else {
        res = await auth.signIn({ email: email.trim(), password, remember });
      }
    } catch {
      setStatus('network');
      return;
    }
    if (res.ok) {
      setFails(0);
      setStatus('success', res.user);
      return;
    }
    setErrorMsg(res.error ?? 'Email or password is incorrect.');
    const next = fails + 1;
    setFails(next);
    if (next >= MAX_FAILED_ATTEMPTS) {
      setLockLeft(LOCKOUT_SECONDS);
      setStatus('locked');
    } else {
      setStatus('wrong');
    }
  };

  const onSubmit = (e: FormEvent) => {
    e.preventDefault();
    void submit();
  };

  return (
    <form noValidate onSubmit={onSubmit} className="flex flex-col gap-5" aria-busy={submitting || undefined}>
      <div>
        <h1 id="signin-title" className="text-2xl leading-tight">{mode === 'signup' ? 'Create a Krevu account' : 'Sign in to Krevu'}</h1>
        <p className="mt-2 text-[15px] text-mute">{mode === 'signup' ? 'Set up another login for this workspace.' : 'Your crew is waiting.'}</p>
      </div>

      {status === 'wrong' && (
        <Notice tone="fail" role="alert">{errorMsg}</Notice>
      )}
      {status === 'network' && (
        <Notice
          tone="caution"
          role="alert"
          action={
            <button type="button" onClick={() => void submit()} className="shrink-0 rounded-md px-2 py-1 text-sm font-medium text-bone underline underline-offset-4">
              Retry
            </button>
          }
        >
          Can't reach Krevu. Check your connection.
        </Notice>
      )}
      {locked && (
        <Notice tone="caution" role="alert">
          <span className="sr-only">Too many attempts. Try again in {LOCKOUT_SECONDS} seconds.</span>
          <span aria-hidden="true">Too many attempts. Try again in {lockLeft} s.</span>
        </Notice>
      )}
      {status === 'success' && (
        <Notice tone="pass" role="status">Welcome back.</Notice>
      )}

      {mode === 'signup' && (
        <Field
          id="name"
          label="Name"
          type="text"
          name="name"
          autoComplete="name"
          placeholder="Your name"
          value={name}
          onChange={(e) => setName(e.target.value)}
        />
      )}

      <Field
        ref={emailRef}
        id="email"
        label="Email"
        type="email"
        name="username"
        autoComplete="username"
        inputMode="email"
        placeholder="you@company.com"
        value={email}
        onChange={(e) => { setEmail(e.target.value); if (errors.email) setErrors((x) => ({ ...x, email: undefined })); }}
        error={errors.email}
      />
      <PasswordField
        ref={pwRef}
        id="password"
        label="Password"
        name="password"
        autoComplete="current-password"
        placeholder="Your password"
        value={password}
        onChange={(e) => { setPassword(e.target.value); if (errors.password) setErrors((x) => ({ ...x, password: undefined })); }}
        error={errors.password}
      />

      <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-2 text-sm">
        <label className="flex cursor-pointer items-center gap-2.5 text-bone">
          <input
            type="checkbox"
            checked={remember}
            onChange={(e) => setRemember(e.target.checked)}
            className="h-4 w-4 accent-bone"
          />
          Remember me
        </label>
        <a href="#forgot-password" className="text-bone underline underline-offset-4 hover:text-mute">
          Forgot password?
        </a>
      </div>

      <RimButton variant="primary" type="submit" disabled={busy}>
        {submitting ? (
          <>
            <ParticleLoader base="ink" />
            {mode === 'signup' ? 'Creating account…' : 'Signing in…'}
          </>
        ) : (
          mode === 'signup' ? 'Create account' : 'Sign in'
        )}
      </RimButton>

      <div className="flex flex-col gap-3">
        <OAuthButton icon="github" label="Continue with GitHub" disabled={busy} onClick={() => oauth('github', 'GitHub')} />
        <OAuthButton icon="google" label="Continue with Google" disabled={busy} onClick={() => oauth('google', 'Google')} />
        {oauthNote && <Notice tone="caution" role="status">{oauthNote}</Notice>}
      </div>

      <p className="text-center text-sm text-mute">
        {mode === 'signup' ? 'Already have an account? ' : "Don't have an account? "}
        <button
          type="button"
          onClick={() => {
            setMode(mode === 'signup' ? 'signin' : 'signup');
            setErrors({});
            setStatus('idle');
          }}
          className="font-medium text-bone underline underline-offset-4 hover:text-mute"
        >
          {mode === 'signup' ? 'Sign in' : 'Create one'}
        </button>
      </p>

      <p className="text-center text-xs leading-relaxed text-mute">
        By continuing you agree to the{' '}
        <a href="#terms" className="text-bone underline underline-offset-4 hover:text-mute">Terms</a>
        {' '}and{' '}
        <a href="#privacy" className="text-bone underline underline-offset-4 hover:text-mute">Privacy Policy</a>.
      </p>
    </form>
  );
}
