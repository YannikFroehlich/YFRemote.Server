import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { Automation, locksOnUnlock, parseAutomationList } from './automations';
import { AutomationsComponent } from './automations.component';
import { ButtonLayoutService } from './button-layout.service';
import { RemoteService } from './remote.service';

const steps = [{ action: { type: 'displayOff' as const }, delayMs: 0 }];
const existing: Automation = {
  id: 'a',
  name: 'Abend',
  enabled: true,
  trigger: { type: 'time', time: '20:00', days: [1] },
  steps,
};

describe('AutomationsComponent', () => {
  async function setup(automations: readonly Automation[] | null) {
    const devices = [{ id: 'd', name: 'Pixel' }];
    const remote = {
      readAutomations: vi.fn(() =>
        Promise.resolve(automations === null ? null : { automations, devices }),
      ),
      readWindows: vi.fn(() => Promise.resolve(null)),
      saveAutomation: vi.fn(() => Promise.resolve(true)),
      deleteAutomation: vi.fn(() => Promise.resolve(true)),
    };
    TestBed.configureTestingModule({
      providers: [
        { provide: RemoteService, useValue: remote },
        {
          provide: ButtonLayoutService,
          useValue: { allCustomButtons: signal([{ id: 'm', label: 'Licht', icon: null, steps }]) },
        },
      ],
    });
    const fixture = TestBed.createComponent(AutomationsComponent);
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const click = async (text: string) => {
      [...element.querySelectorAll('button')]
        .find((button) => button.textContent?.trim() === text)!
        .click();
      await fixture.whenStable();
      fixture.detectChanges();
    };
    return { remote, fixture, element, click };
  }

  it('creates an automation from a macro', async () => {
    const { remote, fixture, element, click } = await setup([]);
    await click('Neue Automatik');
    const name = element.querySelector<HTMLInputElement>('#automation-name')!;
    name.value = 'Morgens';
    name.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    await click('Speichern');

    expect(remote.saveAutomation).toHaveBeenCalledWith(
      expect.objectContaining({
        name: 'Morgens',
        enabled: true,
        trigger: { type: 'time', time: '08:00', days: [1, 2, 3, 4, 5] },
        steps,
      }),
    );
  });

  it('runs a macro when a device disconnects', async () => {
    const { remote, fixture, element, click } = await setup([
      { ...existing, id: 'b', trigger: { type: 'deviceDisconnected', deviceId: 'd' } },
      { ...existing, id: 'c', trigger: { type: 'locked' } },
    ]);
    expect(element.textContent).toContain('Wenn sich Pixel trennt');
    expect(element.textContent).toContain('PC wird gesperrt');

    await click('Neue Automatik');
    const set = (selector: string, value: string, event: string) => {
      const field = element.querySelector<HTMLInputElement | HTMLSelectElement>(selector)!;
      field.value = value;
      field.dispatchEvent(new Event(event));
      fixture.detectChanges();
    };
    set('#automation-name', 'Weg', 'input');
    set('#automation-trigger', 'deviceDisconnected', 'change');
    expect(element.textContent).toContain('zwei Minuten');
    set('#automation-device', 'd', 'change');
    await click('Speichern');

    expect(remote.saveAutomation).toHaveBeenCalledWith(
      expect.objectContaining({ trigger: { type: 'deviceDisconnected', deviceId: 'd' } }),
    );
  });

  it('switches an automation off and deletes only after the confirmation', async () => {
    const { remote, element, click } = await setup([existing]);
    element.querySelector<HTMLButtonElement>('[role="switch"]')!.click();
    expect(remote.saveAutomation).toHaveBeenCalledWith({ ...existing, enabled: false });

    await click('Löschen');
    expect(remote.deleteAutomation).not.toHaveBeenCalled();
    await click('Löschen');
    expect(remote.deleteAutomation).toHaveBeenCalledWith('a');
  });

  it('explains a server without automations', async () => {
    const { element } = await setup(null);
    expect(element.textContent).toContain('bietet die Automatik nicht an');
  });

  it('drops broken entries and refuses a lock on unlock', () => {
    expect(parseAutomationList({ error: 'x' })).toBeNull();
    expect(parseAutomationList({ automations: [existing, { id: 'b' }] })?.automations).toEqual([
      existing,
    ]);
    expect(locksOnUnlock('unlocked', [{ action: { type: 'lock' }, delayMs: 0 }])).toBe(true);
  });
});
