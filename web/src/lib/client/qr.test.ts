import { describe, expect, it } from 'vitest';
import { buildQr, QR_QUIET_ZONE } from './qr';

const URI =
  'otpauth://totp/AMS:ana%40example.com?secret=JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP&issuer=AMS&algorithm=SHA1&digits=6&period=30';

describe('buildQr', () => {
  it('encodes an otpauth URI in a valid QR size (21 + 4n modules)', () => {
    const qr = buildQr(URI);
    expect((qr.size - 21) % 4).toBe(0);
    expect(qr.size).toBeGreaterThanOrEqual(21);
    expect(qr.viewBox).toBe(qr.size + 2 * QR_QUIET_ZONE);
  });

  it('draws the three finder patterns (top-left module is dark, inside the quiet zone)', () => {
    const qr = buildQr(URI);
    const q = QR_QUIET_ZONE;
    expect(qr.path.startsWith(`M${q} ${q}h1v1h-1z`)).toBe(true);
    expect(qr.path).toContain(`M${q + qr.size - 1} ${q}h1v1h-1z`); // top-right finder
    expect(qr.path).toContain(`M${q} ${q + qr.size - 1}h1v1h-1z`); // bottom-left finder
  });

  it('is deterministic and changes with the content', () => {
    expect(buildQr(URI).path).toBe(buildQr(URI).path);
    expect(buildQr(URI).path).not.toBe(buildQr(URI.replace('ana', 'luis')).path);
  });

  it('honours a custom quiet zone', () => {
    const qr = buildQr('x', 0);
    expect(qr.viewBox).toBe(qr.size);
    expect(qr.path.startsWith('M0 0h1v1h-1z')).toBe(true);
  });
});
