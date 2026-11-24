import { createHash } from 'node:crypto';
import type { APIRequestContext } from '@playwright/test';
import { apiCall } from './throttle';

interface Challenge {
  algorithm: string;
  challenge: string;
  maxnumber: number;
  salt: string;
  signature: string;
}

/**
 * Solves an ALTCHA challenge in Node (same format as the browser widget). Only for API-level setup; the specs that
 * test the forms let the real in-browser widget solve it.
 */
export async function solveAltcha(request: APIRequestContext): Promise<string> {
  const res = await apiCall(request, 'get', '/api/altcha/challenge');
  const c = (await res.json()) as Challenge;
  for (let n = 0; n <= c.maxnumber; n++) {
    if (createHash('sha256').update(c.salt + n).digest('hex') === c.challenge) {
      return Buffer.from(
        JSON.stringify({
          algorithm: c.algorithm,
          challenge: c.challenge,
          number: n,
          salt: c.salt,
          signature: c.signature,
        }),
      ).toString('base64');
    }
  }
  throw new Error('ALTCHA challenge has no solution');
}
