// Web Worker: solves an ALTCHA challenge off the main thread.
import { solveChallenge, type AltchaChallenge } from './altcha';

self.onmessage = (event: MessageEvent<AltchaChallenge>) => {
  solveChallenge(event.data)
    .then((number) => self.postMessage({ number }))
    .catch(() => self.postMessage({ number: null }));
};
