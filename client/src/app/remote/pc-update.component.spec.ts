import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { PcUpdateComponent } from './pc-update.component';
import { PcUpdate } from './remote.models';
import { RemoteService } from './remote.service';

const found: PcUpdate = {
  version: '2.91.0',
  available: '2.92.0',
  installing: false,
  needsPc: false,
  failed: false,
};

describe('PcUpdateComponent', () => {
  async function setup(first: PcUpdate | null, installed: PcUpdate | null = null) {
    const status = signal('connected');
    const remote = {
      status,
      readUpdate: vi.fn(() => Promise.resolve(first)),
      installUpdate: vi.fn(() => Promise.resolve(installed)),
    };
    TestBed.configureTestingModule({ providers: [{ provide: RemoteService, useValue: remote }] });
    const fixture = TestBed.createComponent(PcUpdateComponent);
    const element = fixture.nativeElement as HTMLElement;
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    await settle();
    return { remote, status, element, settle, button: () => element.querySelector('button') };
  }

  it('installs the update and shows the new version after the PC restarted', async () => {
    const { remote, status, element, settle, button } = await setup(found);
    button()!.click();
    await settle();
    expect(element.textContent).toContain('wird installiert');
    expect(button()).toBeNull();

    status.set('connecting');
    await settle();
    remote.readUpdate.mockResolvedValue({ ...found, version: '2.92.0', available: null });
    status.set('connected');
    await settle();
    expect(element.textContent).toContain('2.92.0 ist aktuell');
  });

  it('offers another try after a failed installation', async () => {
    const { element, settle, button } = await setup(found, { ...found, failed: true });
    button()!.click();
    await settle();
    expect(element.textContent).toContain('ließ sich nicht installieren');
    expect(button()).not.toBeNull();
  });

  it('has no button where Windows would ask at the PC, and nothing without an answer', async () => {
    const { element, button } = await setup({ ...found, needsPc: true });
    expect(element.textContent).toContain('2.92.0');
    expect(button()).toBeNull();
    TestBed.resetTestingModule();
    expect((await setup(null)).element.textContent.trim()).toBe('');
  });
});
