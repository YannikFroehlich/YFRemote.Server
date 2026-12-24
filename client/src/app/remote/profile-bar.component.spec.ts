import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ButtonLayoutService } from './button-layout.service';
import { ProfileBarComponent } from './profile-bar.component';
import { REMOTE_STORAGE } from './remote.service';

describe('ProfileBarComponent', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('creates an empty profile, reports it and switches back', () => {
    TestBed.configureTestingModule({
      imports: [ProfileBarComponent],
      providers: [{ provide: REMOTE_STORAGE, useValue: null }],
    });
    const layout = TestBed.inject(ButtonLayoutService);
    const fixture = TestBed.createComponent(ProfileBarComponent);
    const created = vi.fn();
    fixture.componentInstance.created.subscribe(created);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;

    root.querySelector<HTMLButtonElement>('.profile-bar button')!.click();
    fixture.detectChanges();
    const submit = (name: string) => {
      root.querySelector('input')!.value = name;
      root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
      fixture.detectChanges();
    };

    submit('standard');
    expect(root.querySelector('[role="alert"]')).not.toBeNull();
    expect(created).not.toHaveBeenCalled();

    submit('Assetto Corsa');
    expect(created).toHaveBeenCalledOnce();
    expect(root.querySelector('form')).toBeNull();
    expect(layout.visibleButtons()).toEqual([]);

    const select = root.querySelector('select')!;
    expect(select.selectedOptions[0].textContent!.trim()).toBe('Assetto Corsa');
    select.value = 'profile:standard';
    select.dispatchEvent(new Event('change'));
    expect(layout.visibleButtons().length).toBeGreaterThan(0);
  });
});
