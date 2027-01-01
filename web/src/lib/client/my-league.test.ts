import { describe, expect, it } from 'vitest';
import {
  categoryText,
  divisionLabel,
  familyBlockedText,
  familyIntro,
  familyRequestText,
  notParticipatingText,
  zoneText,
} from './my-league';

const running = { code: '2027', name: 'Liga 2027', status: 'running', current: true };

describe('my league texts', () => {
  it('explains why someone is not in the season', () => {
    expect(notParticipatingText('no_wca_id')).toContain('WCA ID');
    expect(notParticipatingText('opted_out')).toContain('no participar');
    expect(notParticipatingText('participating')).toBe('');
  });

  it('names the division', () => {
    expect(divisionLabel({ track: 'standard', division: 2 })).toBe('División 2');
    expect(divisionLabel({ track: 'family', division: 1 })).toBe('Familiares');
  });

  it('describes the zone while running and the movement once closed', () => {
    expect(zoneText({ track: 'standard', movement: 'up', season: running })).toBe('Ahora mismo estás en zona de ascenso.');
    expect(zoneText({ track: 'standard', movement: 'down', season: { ...running, status: 'closed' } })).toBe('Desciendes de división.');
    expect(zoneText({ track: 'standard', movement: 'stay', season: running })).toBeNull();
    expect(zoneText({ track: 'family', movement: 'up', season: running })).toBeNull();
  });

  it('labels categories', () => {
    expect(categoryText('silver')).toBe('Plata');
  });
});

describe('Familiares texts', () => {
  const date = (iso: string) => iso.slice(0, 10);
  const base = { comment: null, createdAt: '2027-02-01T10:00:00Z', resolvedAt: null, seasonName: null, reason: null };

  it('introduces the division depending on where the member is', () => {
    expect(familyIntro({ inFamily: true })).toContain('hasta que pidas salir');
    expect(familyIntro({ inFamily: false })).toContain('la junta decide');
  });

  it('explains why a request cannot be sent', () => {
    expect(familyBlockedText('no_wca_id')).toContain('WCA ID');
    expect(familyBlockedText('not_a_member')).toContain('cuota al día');
    expect(familyBlockedText('pending')).toBeNull();
    expect(familyBlockedText(null)).toBeNull();
  });

  it('describes each request status', () => {
    expect(familyRequestText({ ...base, kind: 'join', status: 'pending' }, date)).toBe(
      'Pediste entrar en la División Familiares el 2027-02-01. La junta la revisará y te avisaremos por correo.',
    );
    expect(familyRequestText({ ...base, kind: 'join', status: 'approved', seasonName: 'Liga 2027' }, date)).toBe(
      'La junta aprobó tu solicitud para entrar en la División Familiares desde la temporada Liga 2027.',
    );
    expect(familyRequestText({ ...base, kind: 'leave', status: 'rejected', reason: 'Al final de la temporada' }, date)).toBe(
      'La junta no aprobó tu solicitud para salir de la División Familiares. Motivo: Al final de la temporada',
    );
  });
});
