import { describe, expect, it } from 'vitest';
import { categoryText, divisionLabel, notParticipatingText, zoneText } from './my-league';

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
