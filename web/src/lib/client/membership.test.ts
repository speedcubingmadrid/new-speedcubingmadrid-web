import { describe, expect, it } from 'vitest';
import { showsGuardiansTab, tabFromLocation, wantsMyData } from './account-tabs';
import {
  STATE_LABELS,
  formatDay,
  GUARDIAN_PAYER_NOTICE,
  joinButtonLabel,
  periodLine,
  stateLabel,
  type MembershipInfo,
  type MemberDocument,
  cancelView,
  groupDocuments,
  isSafeLink,
  formatFileSize,
} from './membership';

const info = (over: Partial<MembershipInfo>): MembershipInfo => ({
  state: 'registered',
  isMember: false,
  historicalSince: null,
  currentPeriod: null,
  renewsAutomatically: false,
  canResumePayment: true,
  canManagePayment: false,
  hasSubscription: false,
  cancelAtPeriodEnd: false,
  paymentInGuardianName: false,
  payments: [],
  ...over,
});

describe('membership labels', () => {
  it('maps every state to its Spanish label', () => {
    expect(STATE_LABELS).toEqual({
      registered: 'Sin cuota',
      payment_started: 'Pago iniciado',
      member: 'Socio',
      scheduled_cancellation: 'Socio (baja programada)',
      payment_pending: 'Pago pendiente',
      expired: 'Cuota caducada',
    });
    expect(stateLabel('unknown_state')).toBe('unknown_state');
  });

  it('chooses the join button', () => {
    expect(joinButtonLabel(info({ state: 'registered' }))).toBe('Hacerte socio');
    expect(joinButtonLabel(info({ state: 'expired' }))).toBe('Hacerte socio');
    expect(joinButtonLabel(info({ state: 'payment_started' }))).toBe('Terminar el pago');
    expect(joinButtonLabel(info({ state: 'member', isMember: true }))).toBeNull();
    expect(joinButtonLabel(info({ state: 'payment_pending' }))).toBeNull();
  });

  it('describes the period', () => {
    const currentPeriod = { startsAt: '2026-11-20T10:00:00Z', endsAt: '2027-11-20T10:00:00Z' };
    expect(periodLine(info({ currentPeriod, renewsAutomatically: true, isMember: true }))).toMatch(
      /^Se renueva el .*2027/,
    );
    expect(periodLine(info({ currentPeriod, state: 'scheduled_cancellation' }))).toMatch(
      /^Tu cuota termina el .*2027/,
    );
    expect(periodLine(info({}))).toBeNull();
  });

  it('formats date-only values without shifting the day', () => {
    expect(formatDay('2019-03-01')).toContain('2019');
    expect(formatDay('2019-03-01')).toMatch(/\b1\b/);
    expect(formatDay('nope')).toBe('');
  });
});

describe('tabFromLocation', () => {
  it('prefers the hash, then ?tab=, then the default', () => {
    expect(tabFromLocation('#acceso', '?tab=socio')).toBe('acceso');
    expect(tabFromLocation('', '?tab=socio')).toBe('socio');
    expect(tabFromLocation('', '?tab=nope')).toBe('datos');
    expect(tabFromLocation('', '')).toBe('datos');
    // The old "Mis datos" tab is now part of "Datos".
    expect(tabFromLocation('#mis-datos')).toBe('datos');
    expect(wantsMyData('', '?tab=mis-datos')).toBe(true);
    expect(wantsMyData('#datos')).toBe(false);
  });
});

describe('showsGuardiansTab', () => {
  it('needs "Tengo hijos", a guardian or acting on a child', () => {
    expect(showsGuardiansTab({})).toBe(false);
    expect(showsGuardiansTab({ hasChildren: false, hasGuardians: false })).toBe(false);
    expect(showsGuardiansTab({ hasChildren: true })).toBe(true);
    expect(showsGuardiansTab({ hasGuardians: true })).toBe(true);
    expect(showsGuardiansTab({ actor: { accountId: 'x' } })).toBe(true);
  });
});

describe('guardian payer notice', () => {
  it('tells an adult that payments are still in the guardian name and where to change it', () => {
    expect(GUARDIAN_PAYER_NOTICE).toContain('a nombre de tu tutor');
    expect(GUARDIAN_PAYER_NOTICE).toContain('«Gestionar pago»');
  });
});

describe('cancelView', () => {
  it('shows nothing to non-members', () => {
    expect(cancelView(info({ isMember: false, hasSubscription: true }))).toBe('not_member');
  });
  it('offers to cancel a live subscription', () => {
    expect(cancelView(info({ isMember: true, hasSubscription: true }))).toBe('cancellable');
  });
  it('offers to keep the membership when the cancellation is scheduled', () => {
    expect(
      cancelView(info({ isMember: true, hasSubscription: true, cancelAtPeriodEnd: true })),
    ).toBe('scheduled');
  });
  it('sends manual members (no subscription) to the board', () => {
    expect(cancelView(info({ isMember: true, hasSubscription: false }))).toBe('manual');
  });
});

describe('member documents', () => {
  const doc = (id: string, category: string, date: string): MemberDocument => ({
    id,
    title: id,
    category,
    date,
    size: 1,
    contentType: 'application/pdf',
  });
  it('groups by category in display order, newest first, hiding empty groups', () => {
    const groups = groupDocuments([
      doc('a', 'cuentas', '2025-01-01'),
      doc('b', 'actas', '2024-05-01'),
      doc('c', 'actas', '2025-06-01'),
      doc('d', 'rara', '2020-01-01'),
    ]);
    expect(groups.map((g) => g.id)).toEqual(['actas', 'cuentas', 'otros']);
    expect(groups[0]!.items.map((d) => d.id)).toEqual(['c', 'b']);
    expect(groups[2]!.items.map((d) => d.id)).toEqual(['d']);
    expect(groupDocuments([])).toEqual([]);
  });
  it('adds the Drive links to their group, shows groups with only links and drops unsafe addresses', () => {
    const link = (
      id: string,
      category: string,
      url = 'https://drive.google.com/drive/folders/x',
    ) => ({
      id,
      title: id,
      category,
      url,
    });
    const groups = groupDocuments(
      [doc('a', 'actas', '2025-01-01')],
      [link('l1', 'actas'), link('l2', 'cuentas'), link('l3', 'cuentas', 'javascript:alert(1)')],
    );
    expect(groups.map((g) => g.id)).toEqual(['actas', 'cuentas']);
    expect(groups[0]!.links.map((l) => l.id)).toEqual(['l1']);
    expect(groups[1]!.links.map((l) => l.id)).toEqual(['l2']);
    expect(groups[1]!.items).toEqual([]);
    expect(isSafeLink('http://drive.google.com/x')).toBe(false);
  });
  it('formats sizes', () => {
    expect(formatFileSize(500)).toBe('500 B');
    expect(formatFileSize(340 * 1024)).toBe('340 KB');
    expect(formatFileSize(1.5 * 1024 * 1024)).toBe('1,5 MB');
  });
});
