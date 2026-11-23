import { describe, expect, it } from 'vitest';
import { clearStep, saveStep, takeStep } from './step-restore';

function memory() {
  const map = new Map<string, string>();
  return {
    getItem: (k: string) => map.get(k) ?? null,
    setItem: (k: string, v: string) => void map.set(k, v),
    removeItem: (k: string) => void map.delete(k),
  };
}

describe('step restoration', () => {
  it('stores per path and is consumed once', () => {
    const s = memory();
    saveStep('/cuenta/completar', 'guardian', s);
    saveStep('/otra', 'x', s);
    expect(takeStep('/cuenta/completar', s)).toBe('guardian');
    expect(takeStep('/cuenta/completar', s)).toBeNull();
    expect(takeStep('/otra', s)).toBe('x');
  });

  it('clear removes the value', () => {
    const s = memory();
    saveStep('/a', '1', s);
    clearStep('/a', s);
    expect(takeStep('/a', s)).toBeNull();
  });

  it('survives throwing or missing storage', () => {
    const blocked = () => {
      throw new Error('blocked');
    };
    const broken = { getItem: blocked, setItem: blocked, removeItem: blocked };
    expect(() => saveStep('/a', '1', broken)).not.toThrow();
    expect(takeStep('/a', broken)).toBeNull();
    expect(() => clearStep('/a', broken)).not.toThrow();
    expect(takeStep('/a', null)).toBeNull();
  });
});
