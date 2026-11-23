import { describe, expect, it } from 'vitest';
import { describeUserAgent, formatDateTime } from './format';

describe('format helpers', () => {
  it('describes common user agents', () => {
    expect(
      describeUserAgent(
        'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36',
      ),
    ).toBe('Chrome en Windows');
    expect(
      describeUserAgent(
        'Mozilla/5.0 (Windows NT 10.0) AppleWebKit/537.36 Chrome/130.0 Safari/537.36 Edg/130.0',
      ),
    ).toBe('Edge en Windows');
    expect(
      describeUserAgent('Mozilla/5.0 (X11; Linux x86_64; rv:130.0) Gecko/20100101 Firefox/130.0'),
    ).toBe('Firefox en Linux');
    expect(describeUserAgent(null)).toBe('Dispositivo desconocido');
    expect(describeUserAgent('curl/8')).toBe('Dispositivo desconocido');
  });

  it('formats in Madrid time and tolerates junk', () => {
    expect(formatDateTime('2026-11-19T09:30:00Z')).toContain('10:30');
    expect(formatDateTime('nope')).toBe('');
  });
});
