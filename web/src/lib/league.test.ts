import { describe, expect, it } from 'vitest';
import { categoryLabel, leaguePageStatus, leagueHref, movementMarker, seasonStatusLabel, tieTitle, updatedText, type LeagueSeason } from './league';

const season = (code: string, current: boolean): LeagueSeason => ({
  code,
  name: `Liga ${code}`,
  startsOn: '2027-01-01',
  endsOn: '2027-12-31',
  status: 'running',
  familyHeld: true,
  current,
});

describe('league helpers', () => {
  it('labels categories, statuses and movements', () => {
    expect(categoryLabel('gold')).toBe('Oro');
    expect(seasonStatusLabel('closed')).toBe('Terminada');
    expect(seasonStatusLabel('running')).toBe('En curso');
    expect(movementMarker('up')).toEqual({ label: 'Asciende', className: 'liga-up' });
    expect(movementMarker('down')?.className).toBe('liga-down');
    expect(movementMarker('stay')).toBeNull();
  });

  it('explains ties', () => {
    expect(tieTitle(12345)).toBe('Empate deshecho por el SOR AMS: 12.345 (menor es mejor).');
    expect(tieTitle(null, true)).toContain('Empate total');
  });

  it('formats the update time in Madrid', () => {
    expect(updatedText('2027-03-14T01:10:00Z')).toBe('Actualizada el 14 de marzo de 2027 a las 2:10');
    expect(updatedText(null)).toBe('');
  });

  it('builds filter links', () => {
    expect(leagueHref('standard', season('2027', true))).toBe('/liga');
    expect(leagueHref('family', season('2026', false))).toBe('/liga/familiares?temporada=2026');
    expect(leagueHref('standard', season('2027', true), 'MadridOpen2027')).toBe('/liga?competicion=MadridOpen2027');
  });
});

describe('league page status', () => {
  it('is 503 when the API failed, 404 when not found, else 200', () => {
    expect(leaguePageStatus({ failed: true, notFound: false })).toBe(503);
    expect(leaguePageStatus({ failed: false, notFound: true })).toBe(404);
    expect(leaguePageStatus({ failed: false, notFound: false })).toBe(200);
  });
});
