// Single source of the visible "placeholder" markers. Every provisional text on the public site
// shows one of these banners; the full list of placeholders is in docs/functional/public-site.md.
export type NoticeKind = 'placeholder' | 'draft';

export const NOTICE_TEXT: Record<NoticeKind, string> = {
  placeholder: 'Texto provisional — pendiente de revisión (U-08)',
  draft: 'BORRADOR — pendiente de texto legal (U-11)',
};

export const noticeText = (kind: NoticeKind): string => NOTICE_TEXT[kind];
