import { describe, expect, it } from 'vitest';
import { formatNumber, parseStoredLang, translate } from './translation';

describe('parseStoredLang', () => {
  it('accepts "en" and defaults everything else to "de"', () => {
    expect(parseStoredLang('en')).toBe('en');
    expect(parseStoredLang('de')).toBe('de');
    expect(parseStoredLang(null)).toBe('de');
    expect(parseStoredLang('fr')).toBe('de');
  });
});

describe('translate', () => {
  it('looks up a known key in the requested language', () => {
    expect(translate('de', 'common.save')).toBe('Speichern');
    expect(translate('en', 'common.save')).toBe('Save');
  });

  it('falls back to the key itself when no entry exists', () => {
    expect(translate('en', 'OK')).toBe('OK');
    expect(translate('de', 'F1')).toBe('F1');
  });

  it('substitutes {{placeholder}} tokens from params', () => {
    expect(translate('en', 'media.position', { position: '0:10', duration: '3:00' })).toBe(
      '0:10 of 3:00',
    );
  });

  it('leaves unknown placeholders empty instead of throwing', () => {
    expect(translate('en', 'common.save', { unused: 'x' })).toBe('Save');
  });

  it('formats decimals with the separator of the language', () => {
    expect(formatNumber('de', 0.8, 1)).toBe('0,8');
    expect(formatNumber('en', 0.8, 1)).toBe('0.8');
    expect(formatNumber('de', 2, 1)).toBe('2,0');
    expect(formatNumber('de', -6.5)).toBe('-6,5');
    expect(formatNumber('de', -6)).toBe('-6');
  });
});
