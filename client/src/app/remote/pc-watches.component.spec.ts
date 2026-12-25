import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { PcWatchesComponent } from './pc-watches.component';
import { PcNotificationMessage, PcWatch, SystemStatsMessage } from './remote.models';
import { RemoteService } from './remote.service';

describe('PcWatchesComponent', () => {
  async function setup(watches: readonly PcWatch[] | null) {
    const stats: SystemStatsMessage = {
      type: 'systemStats',
      gpuTemperature: 60,
      memoryUsedMb: 1,
      memoryTotalMb: 2,
    };
    const remote = {
      systemStats: signal(stats),
      pcNotification: signal<PcNotificationMessage | null>(null),
      readWatches: vi.fn(() => Promise.resolve(watches)),
      readProcesses: vi.fn(() =>
        Promise.resolve([{ id: 42, name: 'blender', cpu: 90, memoryMb: 900 }]),
      ),
      saveWatch: vi.fn((_watch: PcWatch) => Promise.resolve(true)),
      deleteWatch: vi.fn(() => Promise.resolve(true)),
    };
    TestBed.configureTestingModule({ providers: [{ provide: RemoteService, useValue: remote }] });
    const fixture = TestBed.createComponent(PcWatchesComponent);
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    await settle();
    await settle();
    const element = fixture.nativeElement as HTMLElement;
    const select = (index: number, value: string) => {
      const field = element.querySelectorAll('select')[index];
      field.value = value;
      field.dispatchEvent(new Event('change'));
      fixture.detectChanges();
    };
    const add = element.querySelector<HTMLButtonElement>('.secondary-button')!;
    return { remote, element, select, add, settle };
  }

  it('watches a process and a download with the finished message text', async () => {
    const { remote, element, select, add, settle } = await setup([]);
    expect(add.disabled).toBe(true);

    select(1, '42');
    add.click();
    await settle();
    expect(remote.saveWatch.mock.calls[0][0]).toMatchObject({
      type: 'process',
      processId: 42,
      name: 'blender',
      text: 'blender ist beendet.',
    });

    select(0, 'download');
    expect(element.querySelector('input')?.value).toBe('5');
    add.click();
    await settle();
    expect(remote.saveWatch.mock.calls[1][0]).toMatchObject({ type: 'download', limit: 5000 });
  });

  it('offers only temperatures the PC reports, and removes a watch', async () => {
    const { remote, element } = await setup([
      { id: 'a', type: 'gpuTemperature', limit: 85, text: 'heiss' },
    ]);
    const options = [...element.querySelectorAll('select')[0].options].map(
      (option) => option.value,
    );

    expect(options).toEqual(['process', 'download', 'gpuTemperature']);
    expect(element.querySelector('.window-list__title')?.textContent).toContain('85 °C');
    element.querySelector<HTMLButtonElement>('.window-list__action')!.click();
    expect(remote.deleteWatch).toHaveBeenCalledWith('a');
  });

  it('reloads the list when a message arrives', async () => {
    const { remote, element, settle } = await setup([
      { id: 'a', type: 'download', limit: 5000, text: 'fertig' },
    ]);
    remote.readWatches.mockResolvedValue([]);

    remote.pcNotification.set({
      type: 'notification',
      id: 0,
      app: 'YFRemote',
      title: '',
      text: 'fertig',
    });
    await settle();
    await settle();

    expect(element.querySelector('.window-list__title')).toBeNull();
  });

  it('is hidden on a server without watches', async () => {
    const { element } = await setup(null);

    expect(element.querySelector('section')).toBeNull();
  });
});
