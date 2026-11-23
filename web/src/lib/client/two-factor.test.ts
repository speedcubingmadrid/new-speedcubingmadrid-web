import { describe, expect, it } from 'vitest';
import {
  formatRecoveryCode,
  formatSecret,
  isLoginResponse,
  isTwoFactorRequired,
  looksLikeRecoveryCode,
  normalizeSecondFactorCode,
  recoveryCodesText,
} from './two-factor';
import type { LoginResponse, TwoFactorRequired } from './types';

const required: TwoFactorRequired = { status: '2fa_required', ticket: 't', expiresInSeconds: 300 };
const session = { me: { id: 'x' }, returnUrl: '/' } as unknown as LoginResponse;

describe('login result', () => {
  it('tells the second step from a finished login', () => {
    expect(isTwoFactorRequired(required)).toBe(true);
    expect(isLoginResponse(required)).toBe(false);
    expect(isTwoFactorRequired(session)).toBe(false);
    expect(isLoginResponse(session)).toBe(true);
  });
});

describe('formatSecret', () => {
  it('groups by four, upper case, ignoring spaces', () => {
    expect(formatSecret('abcdefghijkl')).toBe('ABCD EFGH IJKL');
    expect(formatSecret('ABCD EFGH IJ')).toBe('ABCD EFGH IJ');
    expect(formatSecret('')).toBe('');
  });
});

describe('second factor codes', () => {
  it('strips separators and upper-cases', () => {
    expect(normalizeSecondFactorCode('123 456')).toBe('123456');
    expect(normalizeSecondFactorCode(' abcd-efgh jklm ')).toBe('ABCDEFGHJKLM');
  });

  it('recognises recovery codes by length', () => {
    expect(looksLikeRecoveryCode('abcd-efgh-jklm')).toBe(true);
    expect(looksLikeRecoveryCode('123 456')).toBe(false);
  });

  it('formats recovery codes and leaves other values alone', () => {
    expect(formatRecoveryCode('abcdefghjklm')).toBe('ABCD-EFGH-JKLM');
    expect(formatRecoveryCode('123456')).toBe('123456');
  });

  it('builds the downloadable text', () => {
    const text = recoveryCodesText(['ABCDEFGHJKLM', 'NPQRSTUVWXYZ']);
    expect(text).toContain('ABCD-EFGH-JKLM\nNPQR-STUV-WXYZ');
    expect(text.endsWith('\n')).toBe(true);
  });
});
