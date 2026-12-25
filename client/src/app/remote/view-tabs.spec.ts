import { PROFILE_VIEWS } from './button-layout-profiles';
import {
  DEFAULT_VIEW_TAB_SETTINGS,
  isViewSupportedOnPlatform,
  normalizeViewTabSettings,
  parseStoredViewTabSettings,
  viewTabLabelKey,
} from './view-tabs';

describe('view tab settings', () => {
  it('falls back to the default order for missing or broken storage', () => {
    expect(parseStoredViewTabSettings(null)).toBe(DEFAULT_VIEW_TAB_SETTINGS);
    expect(parseStoredViewTabSettings('{kaputt')).toBe(DEFAULT_VIEW_TAB_SETTINGS);
    expect(parseStoredViewTabSettings('"text"')).toBe(DEFAULT_VIEW_TAB_SETTINGS);
    expect(DEFAULT_VIEW_TAB_SETTINGS.hidden).toEqual([
      'display',
      'tablet',
      'presentation',
      'gamepad',
      'obs',
    ]);
  });

  it('keeps the stored order, drops unknown and duplicate tabs and appends missing ones', () => {
    const settings = normalizeViewTabSettings({
      order: ['obs', 'remote', 'obs', 'unbekannt', 7],
      hidden: ['mixer', 'mixer', 'unbekannt'],
    });

    expect(settings.order.slice(0, 2)).toEqual(['obs', 'remote']);
    expect([...settings.order].sort()).toEqual([...PROFILE_VIEWS].sort());
    expect(settings.hidden).toEqual(['mixer']);
  });

  it('never hides the remote tab', () => {
    expect(normalizeViewTabSettings({ hidden: ['remote', 'touchpad'] }).hidden).toEqual([
      'touchpad',
    ]);
  });

  it('filters out PC-only views on Android and uses the Android device label for system', () => {
    expect(PROFILE_VIEWS.filter((view) => isViewSupportedOnPlatform(view, 'android'))).toEqual([
      'remote',
      'touchpad',
      'screen',
      'keyboard',
      'presentation',
      'system',
    ]);
    expect(PROFILE_VIEWS.filter((view) => isViewSupportedOnPlatform(view, 'windows'))).toEqual([
      ...PROFILE_VIEWS,
    ]);
    expect(PROFILE_VIEWS.filter((view) => isViewSupportedOnPlatform(view, null))).toEqual([
      ...PROFILE_VIEWS,
    ]);

    expect(viewTabLabelKey('system', 'android')).toBe('shell.tabSystem.android');
    expect(viewTabLabelKey('system', 'windows')).toBe('shell.tabSystem');
    expect(viewTabLabelKey('remote', 'android')).toBe('Remote');
  });
});
