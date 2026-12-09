import { Component, OnInit, inject, signal, computed } from '@angular/core';
import { CommonModule, DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';

import { RepositoryService } from '../../services/repository.service';
import { SettingsService } from '../../services/settings.service';
import { RepoScanResult, groupBySource, groupByProject } from '../../models/repository.model';
import { RepoCardComponent } from '../repo-card/repo-card.component';
import { RepoPickerComponent } from '../repo-picker/repo-picker.component';
import { NavComponent } from '../nav/nav.component';

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [CommonModule, DatePipe, FormsModule, RepoCardComponent, RepoPickerComponent, NavComponent],
  template: `
    @if (showPicker()) {
      <app-repo-picker (confirmed)="onPickerConfirmed($event)" />
    }

    <div class="layout">
      <app-nav>
        @if (lastScanAt()) {
          <span class="scan-time" title="Résultats mis en cache côté serveur">⏱ {{ lastScanAt() | date:'HH:mm:ss' }}</span>
        }
        <button class="btn-icon" (click)="openPicker()" title="Modifier les dépôts surveillés">⚙</button>
        @if (repos().length > 0) {
          <a class="btn-export" [href]="exportUrl()" download title="Détail exhaustif du scan : synthèse, vulnérabilités, frameworks, paquets, fichiers, erreurs">⬇ Excel</a>
        }
        <button class="btn-refresh" (click)="refresh()" [disabled]="loading()">
          <span [class.spinning]="loading()">↻</span>
          Actualiser
        </button>
      </app-nav>

      @if (repos().length > 0) {
        <div class="stats-bar">
          <div class="stat">
            <span class="stat-n">{{ repos().length }}</span>
            <span class="stat-l">Repositories</span>
          </div>
          <div class="stat-sep"></div>
          <div class="stat" [class.stat-alert]="outdatedCount() > 0">
            <span class="stat-n">{{ outdatedCount() }}</span>
            <span class="stat-l">Obsolètes</span>
          </div>
          <div class="stat-sep"></div>
          <div class="stat" [class.stat-danger]="criticalCount() > 0">
            <span class="stat-n">{{ criticalCount() }}</span>
            <span class="stat-l">Critiques</span>
          </div>
          <div class="stat-sep"></div>
          <div class="stat" [class.stat-warn]="highCount() > 0">
            <span class="stat-n">{{ highCount() }}</span>
            <span class="stat-l">Élevées</span>
          </div>
        </div>
      }

      <div class="toolbar">
        <div class="search-wrap">
          <span class="search-icon">🔍</span>
          <input class="search" type="text" [ngModel]="searchQuery()" (ngModelChange)="searchQuery.set($event)"
            placeholder="Rechercher un repository…" />
          @if (searchQuery()) {
            <button class="clear-btn" (click)="searchQuery.set('')">✕</button>
          }
        </div>
        <div class="filters">
          <button class="filter" [class.active]="filter() === 'all'" (click)="filter.set('all')">Tous</button>
          <button class="filter filter-danger" [class.active]="filter() === 'critical'" (click)="filter.set('critical')">Critiques</button>
          <button class="filter filter-warn" [class.active]="filter() === 'outdated'" (click)="filter.set('outdated')">Obsolètes</button>
          <button class="filter filter-ok" [class.active]="filter() === 'ok'" (click)="filter.set('ok')">À jour</button>
        </div>
      </div>

      <main class="content">
        @if (loading() && repos().length === 0) {
          <div class="state-center">
            <div class="big-spinner"></div>
            <p class="state-title">Analyse en cours…</p>
            <p class="state-sub">Vérification des versions et vulnérabilités sur toutes les branches</p>
          </div>
        } @else if (error()) {
          <div class="state-center">
            <span style="font-size:48px">⚠️</span>
            <p class="state-title">Erreur de connexion</p>
            <p class="state-sub">{{ error() }}</p>
            <button class="btn-refresh" (click)="load()">Réessayer</button>
          </div>
        } @else if (filteredRepos().length === 0 && repos().length > 0) {
          <div class="state-center">
            <span style="font-size:48px">🔍</span>
            <p class="state-title">Aucun résultat</p>
            <p class="state-sub">Aucun repository ne correspond à « {{ searchQuery() }} »</p>
          </div>
        } @else {
          @for (g of groups(); track g.source) {
            <section class="source-group">
              <button class="source-head" (click)="toggleGroup(g.source)">
                <span class="chev" [class.open]="!collapsed().has(g.source)">▸</span>
                <span class="source-name">{{ g.source }}</span>
                <span class="source-count">{{ g.items.length }} dépôt(s)</span>
                @if (groupCritical(g.items) > 0) { <span class="pill pill-crit">{{ groupCritical(g.items) }} critique(s)</span> }
                @if (groupHigh(g.items) > 0) { <span class="pill pill-high">{{ groupHigh(g.items) }} élevée(s)</span> }
              </button>
              @if (!collapsed().has(g.source)) {
                @for (pg of byProject(g.items); track pg.project) {
                  <div class="project-head">📁 {{ pg.project }} <span>{{ pg.items.length }}</span></div>
                  <div class="grid">
                    @for (repo of pg.items; track repo.id) {
                      <app-repo-card [repo]="repo" />
                    }
                  </div>
                }
              }
            </section>
          }
        }
      </main>
    </div>
  `,
  styles: [`
    .layout { min-height: 100vh; display: flex; flex-direction: column; background: #f1f5f9; }
    .scan-time { color: #64748b; font-size: 12px; }

    /* Header */
    .header {
      background: #0f172a;
      padding: 0 24px;
      height: 56px;
      display: flex; align-items: center; justify-content: space-between;
      box-shadow: 0 2px 8px rgba(0,0,0,0.25);
      position: sticky; top: 0; z-index: 100;
    }
    .header-brand { display: flex; align-items: center; gap: 10px; }
    .logo-re { font-size: 20px; font-weight: 800; color: #818cf8; }
    .logo-pulse { font-size: 20px; font-weight: 800; color: white; }
    .header-sep { color: #334155; }
    .header-sub { color: #64748b; font-size: 13px; }
    .header-actions { display: flex; align-items: center; gap: 10px; }
    .scan-time { color: #475569; font-size: 12px; }
    .btn-icon {
      background: none; border: 1px solid #334155; color: #94a3b8;
      width: 32px; height: 32px; border-radius: 8px; cursor: pointer; font-size: 16px;
      display: flex; align-items: center; justify-content: center;
      transition: all 0.15s;
    }
    .btn-icon:hover { border-color: #818cf8; color: #818cf8; }
    .nav-link { color: #94a3b8; font-size: 13px; text-decoration: none; }
    .nav-link:hover { color: #818cf8; }
    .user-email { color: #64748b; font-size: 12px; max-width: 200px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .btn-logout { background: none; border: 1px solid #334155; color: #94a3b8; padding: 6px 10px; border-radius: 8px; font-size: 12px; cursor: pointer; }
    .btn-logout:hover { border-color: #f87171; color: #f87171; }
    .btn-refresh {
      background: #6366f1; color: white; border: none;
      padding: 7px 16px; border-radius: 8px; font-size: 13px; font-weight: 600;
      cursor: pointer; display: flex; align-items: center; gap: 6px;
      transition: background 0.15s;
    }
    .btn-refresh:hover:not(:disabled) { background: #4f46e5; }
    .btn-refresh:disabled { opacity: 0.6; cursor: default; }
    .spinning { display: inline-block; animation: spin 0.6s linear infinite; }
    @keyframes spin { to { transform: rotate(360deg); } }

    .btn-export {
      color: #e2e8f0; border: 1px solid #334155; padding: 6px 12px; border-radius: 8px;
      font-size: 13px; font-weight: 600; text-decoration: none;
    }
    .btn-export:hover { border-color: #22c55e; color: #4ade80; }

    /* Groupes par source */
    .source-group + .source-group { margin-top: 18px; }
    .source-head {
      display: flex; align-items: center; gap: 10px; width: 100%;
      background: none; border: none; border-bottom: 2px solid #e2e8f0;
      padding: 6px 2px 8px; margin-bottom: 12px; cursor: pointer; text-align: left;
    }
    .chev { color: #94a3b8; transition: transform 0.15s; display: inline-block; }
    .chev.open { transform: rotate(90deg); }
    .project-head { font-size: 13px; font-weight: 700; color: #334155; margin: 6px 0 8px 4px; }
    .project-head span { font-weight: 400; color: #94a3b8; margin-left: 4px; }
    .grid + .project-head { margin-top: 16px; }
    .source-name { font-size: 15px; font-weight: 800; color: #4f46e5; }
    .source-count { font-size: 12px; color: #64748b; }
    .pill { font-size: 11px; font-weight: 700; padding: 2px 8px; border-radius: 10px; }
    .pill-crit { background: #fce7f3; color: #be185d; }
    .pill-high { background: #fee2e2; color: #b91c1c; }

    /* Stats bar */
    .stats-bar {
      background: white;
      border-bottom: 1px solid #e2e8f0;
      padding: 10px 24px;
      display: flex; align-items: center; gap: 20px;
    }
    .stat { display: flex; flex-direction: column; align-items: center; min-width: 60px; }
    .stat-n { font-size: 24px; font-weight: 800; color: #1e293b; line-height: 1; }
    .stat-l { font-size: 11px; color: #94a3b8; margin-top: 2px; white-space: nowrap; }
    .stat-alert .stat-n { color: #d97706; }
    .stat-danger .stat-n { color: #dc2626; }
    .stat-warn  .stat-n  { color: #ea580c; }
    .stat-sep { width: 1px; height: 36px; background: #f1f5f9; }

    /* Toolbar */
    .toolbar {
      padding: 14px 24px 0;
      display: flex; gap: 12px; align-items: center; flex-wrap: wrap;
    }
    .search-wrap {
      position: relative; flex: 1; min-width: 220px; max-width: 360px;
      display: flex; align-items: center;
    }
    .search-icon { position: absolute; left: 10px; font-size: 14px; pointer-events: none; }
    .search {
      width: 100%; padding: 8px 32px 8px 32px;
      border: 1px solid #e2e8f0; border-radius: 8px;
      font-size: 13px; outline: none; background: white;
      transition: border-color 0.15s;
    }
    .search:focus { border-color: #6366f1; }
    .clear-btn {
      position: absolute; right: 8px;
      background: none; border: none; cursor: pointer; color: #94a3b8; font-size: 12px;
    }
    .filters { display: flex; gap: 6px; flex-wrap: wrap; }
    .filter {
      padding: 6px 14px; border-radius: 16px; border: 1px solid #e2e8f0;
      background: white; cursor: pointer; font-size: 13px; color: #475569;
      transition: all 0.15s; font-weight: 500;
    }
    .filter:hover { border-color: #6366f1; color: #6366f1; }
    .filter.active { background: #6366f1; color: white; border-color: #6366f1; }
    .filter-danger.active { background: #dc2626; border-color: #dc2626; }
    .filter-warn.active   { background: #d97706; border-color: #d97706; }
    .filter-ok.active     { background: #16a34a; border-color: #16a34a; }

    /* Content */
    .content { flex: 1; padding: 16px 24px 24px; }
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(640px, 1fr));
      gap: 14px;
    }

    /* States */
    .state-center {
      display: flex; flex-direction: column; align-items: center;
      justify-content: center; min-height: 350px; gap: 10px;
      text-align: center;
    }
    .state-title { font-size: 18px; font-weight: 700; color: #334155; margin: 0; }
    .state-sub   { font-size: 14px; color: #94a3b8; margin: 0; max-width: 400px; }
    .big-spinner {
      width: 48px; height: 48px; border-radius: 50%;
      border: 4px solid #e2e8f0; border-top-color: #6366f1;
      animation: spin 0.7s linear infinite;
    }
  `]
})
export class DashboardComponent implements OnInit {
  private repoService = inject(RepositoryService);
  private settings = inject(SettingsService);

  repos = signal<RepoScanResult[]>([]);
  lastScanAt = signal<string | null>(null);
  loading = signal(false);
  error = signal<string | null>(null);
  showPicker = signal(!this.settings.hasSelection());
  searchQuery = this.repoService.view.search;
  filter = this.repoService.view.filter;

  filteredRepos = computed(() => {
    let list = this.repos();
    const q = this.searchQuery().toLowerCase().trim();
    if (q) list = list.filter(r => r.name.toLowerCase().includes(q));
    switch (this.filter()) {
      case 'critical': return list.filter(r => r.branches.some(b => b.vulnerabilities?.critical > 0));
      case 'outdated': return list.filter(r => r.branches.some(b => b.frameworks.some(f => f.status === 'outdated' || f.status === 'major-outdated')));
      case 'ok': return list.filter(r => r.branches.filter(b=>b.exists).every(b => b.vulnerabilities?.total === 0 && b.frameworks.every(f => f.isUpToDate)));
      default: return list;
    }
  });

  groups = computed(() => groupBySource(this.filteredRepos(), r => r.sourceLabel));
  collapsed = this.repoService.view.collapsed;
  toggleGroup(source: string) {
    const s = new Set(this.collapsed());
    s.has(source) ? s.delete(source) : s.add(source);
    this.collapsed.set(s);
  }
  groupCritical(list: RepoScanResult[]) { return list.reduce((n, r) => n + r.branches.reduce((a, b) => a + (b.vulnerabilities?.critical ?? 0), 0), 0); }
  groupHigh(list: RepoScanResult[]) { return list.reduce((n, r) => n + r.branches.reduce((a, b) => a + (b.vulnerabilities?.high ?? 0), 0), 0); }
  byProject(list: RepoScanResult[]) { return groupByProject(list); }
  exportUrl() { return this.repoService.exportUrl(this.settings.selectedIds); }

  outdatedCount = computed(() => this.repos().reduce((n, r) => n + r.branches.filter(b => b.frameworks.some(f => !f.isUpToDate)).length, 0));
  criticalCount = computed(() => this.repos().reduce((n, r) => n + r.branches.reduce((a, b) => a + (b.vulnerabilities?.critical ?? 0), 0), 0));
  highCount     = computed(() => this.repos().reduce((n, r) => n + r.branches.reduce((a, b) => a + (b.vulnerabilities?.high ?? 0), 0), 0));

  ngOnInit() {
    if (!this.settings.hasSelection()) return;
    // Retour sur l'écran : affichage immédiat des résultats déjà chargés pour la même sélection
    const c = this.repoService.cache();
    if (c && c.key === this.key()) this.show(c.res);
    else this.load();
  }

  private key() { return [...this.settings.selectedIds].sort().join(','); }
  private show(res: { repos: RepoScanResult[]; scannedAt: string }) {
    this.repos.set(res.repos); this.lastScanAt.set(res.scannedAt);
  }

  load() {
    this.loading.set(true);
    this.error.set(null);
    this.repoService.getAll(this.settings.selectedIds).subscribe({
      next: res => { this.show(res); this.repoService.cache.set({ key: this.key(), res }); this.loading.set(false); },
      error: err => { this.error.set(err.message ?? 'Erreur de connexion'); this.loading.set(false); }
    });
  }

  refresh() {
    this.loading.set(true);
    this.repoService.refresh(this.settings.selectedIds).subscribe({
      next: res => { this.show(res); this.repoService.cache.set({ key: this.key(), res }); this.loading.set(false); },
      error: () => this.loading.set(false)
    });
  }

  openPicker() { this.showPicker.set(true); }


  onPickerConfirmed(ids: string[]) {
    this.showPicker.set(false);
    this.load();
  }
}
