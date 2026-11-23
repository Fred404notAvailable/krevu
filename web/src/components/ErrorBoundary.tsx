import { Component, type ErrorInfo, type ReactNode } from 'react';

interface Props {
  children: ReactNode;
  /** Shown in the message, e.g. "the editor". */
  area?: string;
  /** Changing this key clears the error (e.g. the route). */
  resetKey?: string;
}

interface State {
  error: Error | null;
  key?: string;
}

/** A plain message and a Retry button. Never a raw stack trace. */
export class ErrorBoundary extends Component<Props, State> {
  state: State = { error: null, key: this.props.resetKey };

  static getDerivedStateFromError(error: Error): Partial<State> {
    return { error };
  }

  static getDerivedStateFromProps(p: Props, s: State): Partial<State> | null {
    return p.resetKey !== s.key ? { error: null, key: p.resetKey } : null;
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    // Local first: the error stays on this machine, in the console only.
    console.warn('Krevu caught an error', error, info.componentStack);
  }

  render() {
    if (!this.state.error) return this.props.children;
    return (
      <div role="alert" className="flex h-full min-h-40 flex-col items-center justify-center gap-3 p-6 text-center">
        <p className="m-0 text-bone">Something went wrong in {this.props.area ?? 'this screen'}.</p>
        <p className="m-0 max-w-md text-sm text-mute">Your chats and files are safe. Try again, and if it keeps happening, reload the page.</p>
        <button type="button" onClick={() => this.setState({ error: null })} className="h-10 rounded-[10px] bg-bone px-4 text-sm font-medium text-ink">
          Retry
        </button>
      </div>
    );
  }
}
