// ALTCHA v1 proof of work (format of `AltchaService` in Ams.SharedKernel/Security/Altcha.cs):
//   challenge = hex(SHA-256(salt + number)), 0 <= number <= maxnumber
// The form posts base64(JSON { algorithm, challenge, number, salt, signature }).

export interface AltchaChallenge {
  algorithm: string;
  challenge: string;
  maxnumber: number;
  salt: string;
  signature: string;
}

export type Digest = (input: string) => Promise<string>;

export function isAltchaChallenge(value: unknown): value is AltchaChallenge {
  if (typeof value !== 'object' || value === null) return false;
  const v = value as Record<string, unknown>;
  return (
    v.algorithm === 'SHA-256' &&
    typeof v.challenge === 'string' &&
    typeof v.salt === 'string' &&
    typeof v.signature === 'string' &&
    typeof v.maxnumber === 'number' &&
    Number.isInteger(v.maxnumber) &&
    v.maxnumber >= 0
  );
}

/** Lower-case hex SHA-256 of a UTF-8 string, via Web Crypto (secure contexts, workers, Node). */
export const sha256Hex: Digest = async (input) => {
  const bytes = new TextEncoder().encode(input);
  const digest = await crypto.subtle.digest('SHA-256', bytes);
  return Array.from(new Uint8Array(digest), (b) => b.toString(16).padStart(2, '0')).join('');
};

const BATCH = 256;

/** Brute-forces the secret number. Returns `null` when none matches (corrupt challenge). */
export async function solveChallenge(
  challenge: AltchaChallenge,
  digest: Digest = sha256Hex,
  signal?: AbortSignal,
): Promise<number | null> {
  for (let start = 0; start <= challenge.maxnumber; start += BATCH) {
    if (signal?.aborted) return null;
    const end = Math.min(start + BATCH - 1, challenge.maxnumber);
    const numbers = Array.from({ length: end - start + 1 }, (_, i) => start + i);
    const hashes = await Promise.all(numbers.map((n) => digest(challenge.salt + n)));
    const index = hashes.indexOf(challenge.challenge);
    if (index >= 0) return numbers[index] ?? null;
  }
  return null;
}

/** Serialises a solution the way the API expects it (`altcha` field). */
export function encodePayload(challenge: AltchaChallenge, number: number): string {
  const json = JSON.stringify({
    algorithm: challenge.algorithm,
    challenge: challenge.challenge,
    number,
    salt: challenge.salt,
    signature: challenge.signature,
  });
  // The payload is plain ASCII (hex + salt + digits), so btoa is safe.
  return btoa(json);
}
