// QR code for the 2FA setup (otpauth:// URI), built in the browser with qrcode-generator (MIT, no dependencies).
// Rendered as an inline <svg> path: no data: URL and no innerHTML, so it needs no CSP exception.
import qrcode from 'qrcode-generator';

export interface QrMatrix {
  /** Modules per side, without the quiet zone. */
  size: number;
  /** SVG path ("M x y h1 v1 h-1 z" per dark module), coordinates shifted by the quiet zone. */
  path: string;
  /** Side of the viewBox: size + 2 × quiet zone. */
  viewBox: number;
}

/** Quiet zone of four modules, as the QR standard asks for reliable scanning. */
export const QR_QUIET_ZONE = 4;

/** Encodes `text` with automatic version and error correction M (good for screens). */
export function buildQr(text: string, quietZone: number = QR_QUIET_ZONE): QrMatrix {
  const qr = qrcode(0, 'M');
  qr.addData(text, 'Byte');
  qr.make();
  const size = qr.getModuleCount();
  const parts: string[] = [];
  for (let row = 0; row < size; row++) {
    for (let col = 0; col < size; col++) {
      if (qr.isDark(row, col)) parts.push(`M${col + quietZone} ${row + quietZone}h1v1h-1z`);
    }
  }
  return { size, path: parts.join(''), viewBox: size + quietZone * 2 };
}
