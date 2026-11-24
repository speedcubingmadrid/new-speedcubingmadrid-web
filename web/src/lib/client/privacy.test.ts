import { describe, expect, it } from 'vitest';
import { REASON_MAX, cleanReason, openRequestNotice } from './privacy';

describe('openRequestNotice', () => {
  it('is empty without an open request', () => {
    expect(openRequestNotice(null)).toBeNull();
    expect(openRequestNotice({ status: 'none', id: null, requestedAt: null })).toBeNull();
    expect(openRequestNotice({ status: 'handled', id: 'x', requestedAt: null })).toBeNull();
  });

  it('mentions the request date when known', () => {
    const text = openRequestNotice({
      status: 'open',
      id: 'x',
      requestedAt: '2026-11-21T10:00:00Z',
    });
    expect(text).toContain('21 nov 2026');
    expect(text).toContain('pendiente');
  });

  it('still answers without a date', () => {
    expect(openRequestNotice({ status: 'open', id: 'x', requestedAt: null })).toContain(
      'pendiente',
    );
  });
});

describe('cleanReason', () => {
  it('trims and drops an empty reason', () => {
    expect(cleanReason('  quiero irme  ')).toBe('quiero irme');
    expect(cleanReason('   ')).toBeUndefined();
  });

  it('refuses a reason over the limit', () => {
    expect(cleanReason('x'.repeat(REASON_MAX))).toHaveLength(REASON_MAX);
    expect(cleanReason('x'.repeat(REASON_MAX + 1))).toBeNull();
  });
});
