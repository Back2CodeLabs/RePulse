import { Component, OnInit, inject, signal, output } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RepositoryService, AvailableRepo } from '../../services/repository.service';
import { SettingsService } from '../../services/settings.service';
import { groupBySource, groupByProject } from '../../models/repository.model';

@Component({
  selector: 'app-repo-picker',
  standalone: true,
  imports: [CommonModule, FormsModule],
  template: `
    <div class="picker-overlay">
      <div class="picker-card">
        <div class="picker-header">
          <div class="logo"><span class="re">Re</span><span class="pulse">Pulse</span></div>
          <h2>Sélectionnez les repositories à surveiller</h2>
          <p class="subtitle">Ce choix sera mémorisé. Vous pourrez le modifier depuis les paramètres.</p>
        </div>

        @if (loading()) {
          <div class="picker-loading">
            <div class="spinner"></div>
            <span>Chargement des repositories…</span>
          </div>
        } @else if (error()) {
          <div class="picker-error">
            <span class="error-icon">⚠</span>
            <p>{{ error() }}</p>
            <button class="btn-primary" (click)="load()">Réessayer</button>
          </div>
        } @else {
          <div class="search-bar">
            <input type="text" [(ngModel)]="search" placeholder="Rechercher…" class="search-input" />
            <div class="select-actions">
              <button class="btn-link" (click)="selectAll()">Tout sélectionner</button>
              <span>·</span>
              <button class="btn-link" (click)="selectNone()">Tout désélectionner</button>
              <span class="count-badge">{{ selected().size }} / {{ repos().length }}</span>
            </div>
          </div>

          <div class="repo-list">
            @for (g of groups(); track g.source) {
              <div class="group-head">
                <span class="group-name">{{ g.source }}</span>
                <span class="group-count">{{ countSelected(g.items) }} / {{ g.items.length }}</span>
                <button class="btn-link" (click)="setGroup(g.items, true)">tout</button>
                <button class="btn-link" (click)="setGroup(g.items, false)">aucun</button>
              </div>
              @for (pg of byProject(g.items); track pg.project) {
              <div class="project-sub">📁 {{ pg.project }}
                <button class="btn-link" (click)="setGroup(pg.items, true)">tout</button>
                <button class="btn-link" (click)="setGroup(pg.items, false)">aucun</button>
              </div>
              @for (repo of pg.items; track repo.id) {
                <label class="repo-row" [class.checked]="selected().has(repo.id)">
                  <input type="checkbox"
                    [checked]="selected().has(repo.id)"
                    (change)="toggle(repo.id)" />
                  <span class="repo-name">{{ repo.name }}</span>
                  <span class="repo-project">{{ repo.project }}</span>
                </label>
              }
              }
            }
          </div>

          <div class="picker-footer">
            <span class="footer-hint">{{ selected().size }} repo(s) sélectionné(s)</span>
            <button class="btn-primary"
              [disabled]="selected().size === 0"
              (click)="confirm()">
              Lancer la surveillance →
            </button>
          </div>
        }
      </div>
    </div>
  `,
  styles: [`
    .picker-overlay {
      position: fixed; inset: 0;
      background: #0f172a;
      display: flex; align-items: center; justify-content: center;
      z-index: 1000; padding: 16px;
    }
    .picker-card {
      background: white; border-radius: 16px;
      width: 100%; max-width: 680px;
      max-height: 90vh; display: flex; flex-direction: column;
      box-shadow: 0 25px 50px rgba(0,0,0,0.4);
      overflow: hidden;
    }
    .picker-header {
      padding: 28px 32px 20px;
      border-bottom: 1px solid #f1f5f9;
    }
    .logo { font-size: 22px; font-weight: 800; margin-bottom: 12px; }
    .re { color: #6366f1; }
    .pulse { color: #0f172a; }
    h2 { margin: 0 0 6px; font-size: 18px; font-weight: 700; color: #1e293b; }
    .subtitle { margin: 0; color: #64748b; font-size: 13px; }

    .picker-loading, .picker-error {
      flex: 1; display: flex; flex-direction: column;
      align-items: center; justify-content: center; gap: 12px;
      padding: 40px; color: #64748b;
    }
    .spinner {
      width: 36px; height: 36px; border-radius: 50%;
      border: 3px solid #e2e8f0; border-top-color: #6366f1;
      animation: spin 0.7s linear infinite;
    }
    @keyframes spin { to { transform: rotate(360deg); } }
    .error-icon { font-size: 36px; }

    .search-bar {
      padding: 16px 32px 8px;
      display: flex; flex-direction: column; gap: 8px;
    }
    .search-input {
      width: 100%; padding: 8px 12px;
      border: 1px solid #e2e8f0; border-radius: 8px;
      font-size: 14px; outline: none;
      transition: border-color 0.15s;
    }
    .search-input:focus { border-color: #6366f1; }
    .select-actions {
      display: flex; align-items: center; gap: 8px;
      font-size: 13px;
    }
    .btn-link {
      background: none; border: none; cursor: pointer;
      color: #6366f1; font-size: 13px; padding: 0;
      text-decoration: underline;
    }
    .count-badge {
      margin-left: auto;
      background: #f1f5f9; color: #475569;
      padding: 2px 10px; border-radius: 10px; font-size: 12px; font-weight: 600;
    }

    .repo-list {
      flex: 1; overflow-y: auto;
      padding: 0 32px 8px;
    }
    .group-head {
      position: sticky; top: 0; background: white; z-index: 1;
      display: flex; align-items: center; gap: 10px;
      padding: 12px 12px 6px; border-bottom: 1px solid #e2e8f0; margin-bottom: 4px;
    }
    .project-sub { display: flex; gap: 8px; align-items: center; font-size: 12px; font-weight: 700; color: #475569; padding: 8px 12px 2px; }
    .group-name { font-weight: 800; color: #4f46e5; font-size: 14px; flex: 1; }
    .group-count { font-size: 12px; color: #64748b; }
    .repo-row {
      display: flex; align-items: center; gap: 10px;
      padding: 10px 12px; border-radius: 8px; cursor: pointer;
      transition: background 0.1s;
    }
    .repo-row:hover { background: #f8fafc; }
    .repo-row.checked { background: #eef2ff; }
    .repo-row input[type=checkbox] {
      width: 16px; height: 16px; accent-color: #6366f1; flex-shrink: 0; cursor: pointer;
    }
    .repo-name { font-weight: 500; color: #1e293b; flex: 1; }
    .repo-project { font-size: 12px; color: #94a3b8; background: #f1f5f9; padding: 2px 8px; border-radius: 8px; }

    .picker-footer {
      padding: 16px 32px;
      border-top: 1px solid #f1f5f9;
      display: flex; align-items: center; justify-content: space-between;
    }
    .footer-hint { color: #64748b; font-size: 13px; }
    .btn-primary {
      background: #6366f1; color: white; border: none;
      padding: 10px 24px; border-radius: 8px; font-size: 14px; font-weight: 600;
      cursor: pointer; transition: background 0.15s;
    }
    .btn-primary:hover:not(:disabled) { background: #4f46e5; }
    .btn-primary:disabled { opacity: 0.5; cursor: not-allowed; }
  `]
})
export class RepoPickerComponent implements OnInit {
  private repoService = inject(RepositoryService);
  private settings = inject(SettingsService);

  confirmed = output<string[]>();

  repos = signal<AvailableRepo[]>([]);
  selected = signal<Set<string>>(new Set(this.settings.selectedIds));
  loading = signal(true);
  error = signal<string | null>(null);
  search = '';

  get filtered(): () => AvailableRepo[] {
    return () => {
      const q = this.search.toLowerCase().trim();
      return q ? this.repos().filter(r => r.name.toLowerCase().includes(q)) : this.repos();
    };
  }

  groups() { return groupBySource(this.filtered(), r => r.sourceLabel); }
  byProject(list: AvailableRepo[]) { return groupByProject(list); }
  countSelected(list: AvailableRepo[]) { return list.filter(r => this.selected().has(r.id)).length; }
  setGroup(list: AvailableRepo[], on: boolean) {
    const s = new Set(this.selected());
    list.forEach(r => on ? s.add(r.id) : s.delete(r.id));
    this.selected.set(s);
  }

  ngOnInit() { this.load(); }

  load() {
    this.loading.set(true);
    this.error.set(null);
    this.repoService.getAvailable().subscribe({
      next: repos => { this.repos.set(repos); this.loading.set(false); },
      error: err => { this.error.set(err.message ?? 'Erreur de connexion'); this.loading.set(false); }
    });
  }

  toggle(id: string) {
    const s = new Set(this.selected());
    s.has(id) ? s.delete(id) : s.add(id);
    this.selected.set(s);
  }

  selectAll() { this.selected.set(new Set(this.repos().map(r => r.id))); }
  selectNone() { this.selected.set(new Set()); }

  confirm() {
    const ids = [...this.selected()];
    this.settings.save(ids);
    this.confirmed.emit(ids);
  }
}
