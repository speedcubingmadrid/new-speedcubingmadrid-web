import { useCallback, useEffect, useState } from 'react';
import {
  encodePayload,
  isAltchaChallenge,
  solveChallenge,
  type AltchaChallenge,
} from '../lib/client/altcha';
import { http } from '../lib/client/http';

// ALTCHA (proof-of-work anti-spam, no third parties). Fetches a challenge, solves it in a Web Worker and hands the
// base64 payload to the form. A solution is single use and expires (5 min on the server), so the field re-solves
// when `resetKey` changes (the form bumps it after every submit) and shortly before the solution would expire.

const REFRESH_MS = 4 * 60 * 1000;

type Status = 'solving' | 'done' | 'error';

function solveInWorker(challenge: AltchaChallenge, signal: AbortSignal): Promise<number | null> {
  return new Promise((resolve) => {
    let worker: Worker;
    try {
      worker = new Worker(new URL('../lib/client/altcha.worker.ts', import.meta.url), {
        type: 'module',
      });
    } catch {
      void solveChallenge(challenge, undefined, signal).then(resolve, () => resolve(null));
      return;
    }
    const finish = (value: number | null) => {
      worker.terminate();
      signal.removeEventListener('abort', onAbort);
      resolve(value);
    };
    const onAbort = () => finish(null);
    signal.addEventListener('abort', onAbort);
    worker.onmessage = (event: MessageEvent<{ number: number | null }>) =>
      finish(event.data.number);
    worker.onerror = () => finish(null);
    worker.postMessage(challenge);
  });
}

interface AltchaFieldProps {
  /** Called with the base64 payload when solved, `null` while (re)solving or on error. */
  onChange: (payload: string | null) => void;
  resetKey?: number;
}

export function AltchaField({ onChange, resetKey = 0 }: AltchaFieldProps) {
  const [status, setStatus] = useState<Status>('solving');
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout> | undefined;
    onChange(null);
    setStatus('solving');

    (async () => {
      try {
        if (typeof crypto === 'undefined' || !crypto.subtle) throw new Error('no-webcrypto');
        const challenge = await http.get<unknown>('/api/altcha/challenge', {
          signal: controller.signal,
        });
        if (!isAltchaChallenge(challenge)) throw new Error('bad-challenge');
        const number = await solveInWorker(challenge, controller.signal);
        if (controller.signal.aborted) return;
        if (number === null) throw new Error('unsolved');
        onChange(encodePayload(challenge, number));
        setStatus('done');
        timer = setTimeout(() => setAttempt((n) => n + 1), REFRESH_MS);
      } catch {
        if (!controller.signal.aborted) {
          onChange(null);
          setStatus('error');
        }
      }
    })();

    return () => {
      controller.abort();
      if (timer) clearTimeout(timer);
    };
    // `onChange` is intentionally excluded: callers pass a stable setter.
  }, [resetKey, attempt]);

  const retry = useCallback(() => setAttempt((n) => n + 1), []);

  return (
    <div className="altcha" data-status={status}>
      <p role="status" aria-live="polite">
        {status === 'solving' && 'Verificando que eres humano…'}
        {status === 'done' && 'Verificación completada.'}
        {status === 'error' && 'No hemos podido completar la verificación anti-spam. '}
        {status === 'error' && (
          <button type="button" className="btn-button btn-button--secondary" onClick={retry}>
            Reintentar
          </button>
        )}
      </p>
    </div>
  );
}
