import { describe, expect, it } from 'vitest';
import {
  encodePayload,
  isAltchaChallenge,
  sha256Hex,
  solveChallenge,
  type AltchaChallenge,
} from './altcha';

async function makeChallenge(number: number, maxnumber = 1000): Promise<AltchaChallenge> {
  const salt = 'abcdef0123456789abcdef01?expires=1999999999';
  return {
    algorithm: 'SHA-256',
    challenge: await sha256Hex(salt + number),
    maxnumber,
    salt,
    signature: 'sig',
  };
}

describe('ALTCHA solver', () => {
  it('hashes like the server (known vector)', async () => {
    expect(await sha256Hex('abc')).toBe(
      'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad',
    );
  });

  it.each([0, 1, 255, 256, 777, 1000])('finds number %i', async (n) => {
    expect(await solveChallenge(await makeChallenge(n))).toBe(n);
  });

  it('returns null when nothing matches', async () => {
    const challenge = await makeChallenge(5000, 100);
    expect(await solveChallenge(challenge)).toBeNull();
  });

  it('stops when aborted', async () => {
    const controller = new AbortController();
    controller.abort();
    expect(await solveChallenge(await makeChallenge(900), sha256Hex, controller.signal)).toBeNull();
  });

  it('encodes the payload as base64 JSON with the five fields', async () => {
    const challenge = await makeChallenge(42);
    const decoded = JSON.parse(atob(encodePayload(challenge, 42))) as Record<string, unknown>;
    expect(decoded).toEqual({
      algorithm: 'SHA-256',
      challenge: challenge.challenge,
      number: 42,
      salt: challenge.salt,
      signature: 'sig',
    });
  });

  it('validates the challenge shape', async () => {
    expect(isAltchaChallenge(await makeChallenge(1))).toBe(true);
    expect(isAltchaChallenge({ algorithm: 'SHA-1' })).toBe(false);
    expect(isAltchaChallenge(null)).toBe(false);
  });
});
