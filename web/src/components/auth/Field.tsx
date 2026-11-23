import { forwardRef, useEffect, useRef, useState, type InputHTMLAttributes, type ReactNode } from 'react';
import { ParticleRim, ParticleIcon, StatusDot, type ParticleHandle } from '../../particles/ParticleSurface';

interface FieldProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'id'> {
  id: string;
  label: string;
  error?: string;
  trailing?: ReactNode;
}

/**
 * Label above (Martian Mono 11 px, uppercase), native input on solid graphite
 * inside a particle rim. Focus turns the rim indigo with a small kick; a field
 * error tints it red and says what is wrong in words.
 */
export const Field = forwardRef<HTMLInputElement, FieldProps>(function Field(
  { id, label, error, trailing, onFocus, onBlur, ...rest },
  ref,
) {
  const rim = useRef<ParticleHandle>(null);
  const focused = useRef(false);
  const errId = `${id}-error`;

  useEffect(() => {
    if (!focused.current) rim.current?.tint(error ? 'fail' : null);
  }, [error]);

  return (
    <div className="flex flex-col gap-2">
      <label htmlFor={id} className="font-mono text-[11px] font-medium uppercase leading-none text-mute">
        {label}
      </label>
      <ParticleRim ref={rim} radius={10} className="flex items-center bg-graphite">
        <input
          ref={ref}
          id={id}
          aria-invalid={error ? true : undefined}
          aria-describedby={error ? errId : undefined}
          onFocus={(e) => {
            focused.current = true;
            rim.current?.tint('signal');
            rim.current?.kick(60);
            onFocus?.(e);
          }}
          onBlur={(e) => {
            focused.current = false;
            rim.current?.tint(error ? 'fail' : null);
            onBlur?.(e);
          }}
          className="h-11 w-full min-w-0 rounded-[10px] bg-transparent px-3.5 text-[15px] text-bone"
          {...rest}
        />
        {trailing}
      </ParticleRim>
      {error && (
        <p id={errId} className="flex items-center gap-2 text-[13px] text-bone">
          <StatusDot tone="fail" />
          {error}
        </p>
      )}
    </div>
  );
});

type PasswordFieldProps = Omit<FieldProps, 'type' | 'trailing'>;

export const PasswordField = forwardRef<HTMLInputElement, PasswordFieldProps>(function PasswordField(props, ref) {
  const [show, setShow] = useState(false);
  return (
    <Field
      ref={ref}
      {...props}
      type={show ? 'text' : 'password'}
      trailing={
        <button
          type="button"
          onClick={() => setShow((v) => !v)}
          aria-label={show ? 'Hide password' : 'Show password'}
          aria-pressed={show}
          className="mr-1.5 grid h-8 w-8 shrink-0 cursor-pointer place-items-center rounded-md"
        >
          <ParticleIcon name={show ? 'eyeOff' : 'eye'} />
        </button>
      }
    />
  );
});
