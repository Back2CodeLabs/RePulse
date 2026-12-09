import { Component, OnInit, inject, signal, computed } from '@angular/core';
import { CommonModule, DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { RepositoryService } from '../../services/repository.service';
import { AuthService } from '../../services/auth.service';
import { SettingsService } from '../../services/settings.service';
import { RepoScanResult, groupBySource } from '../../models/repository.model';
import { RepoCardComponent } from '../repo-card/repo-card.component';
import { RepoPickerComponent } from '../repo-picker/repo-picker.component';

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [CommonModule, DatePipe, FormsModule, RouterLink, RepoCardComponent, RepoPickerComponent],
  template: `
    @if (showPicker()) {
      <app-repo-picker (confirmed)="onPickerConfirmed($event)" />
    }

    <div class="layout">
      <header class="header">
        <div class="header-brand">
          <span class="logo-re">Re</span><span class="logo-pulse">Pulse</span>
          <span class="header-sep">|</span>
          <span class="header-sub">Observabilité des repositories</span>
        </div>
        <div class="header-actions">
          @if (lastScanAt()) {
            <span class="scan-time" title="Mis en cache 15 min">⏱ {{ lastScanAt() | date:'HH:mm:ss' }}</span>
          }
          <button class="btn-icon" (click)="openPicker()" title="Modifier les repositories surveillés">⚙</button>
          @if (repos().length > 0) {
            <a class="btn-export" [href]="exportUrl()" download title="Détail exhaustif du scan : synthèse, vulnérabilités, frameworks, paquets, fichiers, erreurs">⬇ Excel</a>
          }
          <button class="btn-refresh" (click)="refresh()" [disabled]="loading()">
            <span [class.spinning]="loading()">↻</span>
            Actualiser
          </button>
          <span class="header-sep">|</span>
          <a class="nav-link" routerLink="/history">Historique</a>
          @if (auth.user()?.role === 'admin') {
            <a class="nav-link" routerLink="/admin">Admin</a>
          }
          <span class="user-email" [title]="auth.user()?.email ?? ''">{{ auth.user()?.email }}</span>
          <button class="btn-logout" (click)="logout()">Déconnexion</button>
        </div>
      </header>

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
                <div class="grid">
                  @for (repo of g.items; track repo.id) {
                    <app-repo-card [repo]="repo" />
                  }
                </div>
              }
            </section>
          }
        }
      </main>
    </div>
  `,
  styles: [`
    .layout { min-height: 100vh; display: flex; flex-direction: column; background: #f1f5f9; }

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
  private router = inject(Router);
  auth = inject(AuthService);

  repos = signal<RepoScanResult[]>([]);
  lastScanAt = signal<string | null>(null);
  loading = signal(false);
  error = signal<string | null>(null);
  showPicker = signal(!this.settings.hasSelection());
  searchQuery = signal('');
  filter = signal<'all' | 'critical' | 'outdated' | 'ok'>('all');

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
  collapsed = signal<Set<string>>(new Set());
  toggleGroup(source: string) {
    const s = new Set(this.collapsed());
    s.has(source) ? s.delete(source) : s.add(source);
    this.collapsed.set(s);
  }
  groupCritical(list: RepoScanResult[]) { return list.reduce((n, r) => n + r.branches.reduce((a, b) => a + (b.vulnerabilities?.critical ?? 0), 0), 0); }
  groupHigh(list: RepoScanResult[]) { return list.reduce((n, r) => n + r.branches.reduce((a, b) => a + (b.vulnerabilities?.high ?? 0), 0), 0); }
  exportUrl() { return this.repoService.exportUrl(this.settings.selectedIds); }

  outdatedCount = computed(() => this.repos().reduce((n, r) => n + r.branches.filter(b => b.frameworks.some(f => !f.isUpToDate)).length, 0));
  criticalCount = computed(() => this.repos().reduce((n, r) => n + r.branches.reduce((a, b) => a + (b.vulnerabilities?.critical ?? 0), 0), 0));
  highCount     = computed(() => this.repos().reduce((n, r) => n + r.branches.reduce((a, b) => a + (b.vulnerabilities?.high ?? 0), 0), 0));

  ngOnInit() {
    if (this.settings.hasSelection()) this.load();
  }

  load() {
    this.loading.set(true);
    this.error.set(null);
    this.repoService.getAll(this.settings.selectedIds).subscribe({
      next: res => { this.repos.set(res.repos); this.lastScanAt.set(res.scannedAt); this.loading.set(false); },
      error: err => { this.error.set(err.message ?? 'Erreur de connexion'); this.loading.set(false); }
    });
  }

  refresh() {
    this.loading.set(true);
    this.repoService.refresh(this.settings.selectedIds).subscribe({
      next: res => { this.repos.set(res.repos); this.lastScanAt.set(res.scannedAt); this.loading.set(false); },
      error: () => this.loading.set(false)
    });
  }

  openPicker() { this.showPicker.set(true); }

  logout() {
    this.auth.logout().subscribe({ complete: () => this.router.navigateByUrl('/login'), error: () => this.router.navigateByUrl('/login') });
  }

  onPickerConfirmed(ids: string[]) {
    this.showPicker.set(false);
    this.load();
  }
}
