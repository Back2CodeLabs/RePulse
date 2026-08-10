import { Injectable, signal } from '@angular/core';

const STORAGE_KEY = 'repulse:selectedRepos';

@Injectable({ providedIn: 'root' })
export class SettingsService {
  private _selectedIds = signal<string[]>(this.loadFromStorage());

  get selectedIds() { return this._selectedIds(); }
  readonly selectedIds$ = this._selectedIds.asReadonly();

  hasSelection(): boolean { return this._selectedIds().length > 0; }

  save(ids: string[]): void {
    this._selectedIds.set(ids);
    localStorage.setItem(STORAGE_KEY, JSON.stringify(ids));
  }

  clear(): void {
    this._selectedIds.set([]);
    localStorage.removeItem(STORAGE_KEY);
  }

  private loadFromStorage(): string[] {
    try {
      const raw = localStorage.getItem(STORAGE_KEY);
      const parsed = raw ? JSON.parse(raw) : [];
      return Array.isArray(parsed) ? parsed : [];
    } catch { return []; }
  }
}
