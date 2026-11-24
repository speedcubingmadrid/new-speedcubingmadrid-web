import { describe, expect, it } from 'vitest';
import { NOTICE_TEXT, noticeText } from './placeholders';

describe('placeholder notices', () => {
  it('uses the agreed marker wording', () => {
    expect(noticeText('placeholder')).toBe('Texto provisional — pendiente de revisión (U-08)');
    expect(noticeText('draft')).toBe('BORRADOR — pendiente de texto legal (U-11)');
  });
  it('has one text per kind', () => {
    expect(Object.keys(NOTICE_TEXT).sort()).toEqual(['draft', 'placeholder']);
  });
});
