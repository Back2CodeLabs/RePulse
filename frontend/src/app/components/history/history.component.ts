import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { NavComponent } from '../nav/nav.component';
import { TrendChartComponent, VULN_SERIES, FW_SERIES } from '../trend-chart/trend-chart.component';
import { apiError } from '../../services/auth.service';

interface Counts { repoCount: number; critical: number; high: number; moderate: number; low: number; outdatedFrameworks: number; }
interface SourceSummary extends Counts { source: string; }
interface ScanSummary extends Counts {
  scannedAt: string; trigger: 'scheduled' | 'manual';
  eolFrameworks?: number; endingSoonFrameworks?: number; stamp?: string; archived?: boolean;
  bySource?: SourceSummary[];
}
interface LastRepo { id: string; name: string; project: string; webUrl: string; counts: SourceSummary; branches: string[]; }
interface LastScan { scannedAt: string; sources: { summary: SourceSummary; repos: LastRepo[] }[]; }

const SEVERITIES = ['critical', 'high', 'moderate', 'low'] as const;

@Component({
  selector: 'app-history',
  standalone: true,
  imports: [DatePipe, RouterLink, FormsModule, NavComponent, TrendChartComponent],
  template: `
    <div class="layout">
      <app-nav>
        @if (last()) {
          <a class="btn-export" href="/api/history/last/export" download title="Détail exhaustif du dernier scan complet, toutes sources">⬇ Excel (dernier scan)</a>
        }
      </app-nav>

      <main class="content">
        @if (error()) {
          <div class="msg err">{{ error() }}</div>
        } @else if (loading()) {
          <p class="muted">Chargement…</p>
        } @else if (scans().length === 0) {
          <div class="empty">Aucun scan planifié enregistré pour l'instant.</div>
        } @else {
          @if (sourceNames().length > 1) {
            <div class="source-filter">
              <span>Source :</span>
              <button [class.active]="source() === ''" (click)="source.set('')">Toutes</button>
              @for (n of sourceNames(); track n) {
                <button [class.active]="source() === n" (click)="source.set(n)">{{ n }}</button>
              }
            </div>
          }
          <div class="charts">
            <section class="card"><h3>Failles (CVE)</h3><app-trend-chart [points]="view()" [series]="vulnSeries" [height]="180" /></section>
            <section class="card"><h3>Obsolescence des frameworks</h3><app-trend-chart [points]="fwView()" [series]="fwSeries" [height]="180" /></section>
          </div>

          <section class="card">
            <table>
              <thead><tr><th>Date</th><th>Déclenchement</th><th>Dépôts</th><th>Critiques</th><th>Élevées</th><th>Modérées</th><th>Faibles</th><th>Frameworks obsolètes</th><th>Hors support</th><th>Fin &lt; 6 mois</th><th>Export</th></tr></thead>
              <tbody>
                @for (s of reversed(); track s.scannedAt) {
                  <tr>
                    <td>{{ s.scannedAt | date:'dd/MM/yyyy HH:mm' }}</td>
                    <td>{{ s.trigger === 'scheduled' ? 'planifié' : 'manuel' }}</td>
                    <td>{{ s.repoCount }}</td>
                    <td [class.c-critical]="s.critical > 0">{{ s.critical }}</td>
                    <td [class.c-high]="s.high > 0">{{ s.high }}</td>
                    <td>{{ s.moderate }}</td>
                    <td>{{ s.low }}</td>
                    <td>{{ s.outdatedFrameworks }}</td>
                    <td [class.c-critical]="(s.eolFrameworks ?? 0) > 0">{{ s.eolFrameworks ?? '—' }}</td>
                    <td [class.c-high]="(s.endingSoonFrameworks ?? 0) > 0">{{ s.endingSoonFrameworks ?? '—' }}</td>
                    <td>
                      @if (s.archived) { <a class="xls" [href]="'/api/history/scans/' + s.stamp + '/export'" download>⬇ Excel</a> }
                      @else { <span class="muted" title="Scan antérieur à l'archivage ou purgé">—</span> }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </section>
        }

        @if (last(); as l) {
          <h2 class="section-title">Dernier scan complet — {{ l.scannedAt | date:'dd/MM/yyyy HH:mm' }}</h2>
          @for (g of l.sources; track g.summary.source) {
            @if (!source() || source() === g.summary.source) {
              <section class="card">
                <div class="group-head">
                  <span class="group-name">{{ g.summary.source }}</span>
                  <span class="muted">{{ g.summary.repoCount }} dépôt(s)</span>
                  @if (g.summary.critical) { <span class="pill c-critical">{{ g.summary.critical }} critique(s)</span> }
                  @if (g.summary.high) { <span class="pill c-high">{{ g.summary.high }} élevée(s)</span> }
                </div>
                <table>
                  <thead><tr><th>Dépôt</th><th>Projet</th><th>Branches</th><th>Critiques</th><th>Élevées</th><th>Modérées</th><th>Faibles</th><th>Frameworks obsolètes</th></tr></thead>
                  <tbody>
                    @for (r of g.repos; track r.id) {
                      <tr>
                        <td><a class="repo-link" [routerLink]="['/repo', g.summary.source, r.project, r.id]">{{ r.name }}</a></td>
                        <td>{{ r.project }}</td>
                        <td class="muted">{{ r.branches.join(', ') || '—' }}</td>
                        <td [class.c-critical]="r.counts.critical > 0">{{ r.counts.critical }}</td>
                        <td [class.c-high]="r.counts.high > 0">{{ r.counts.high }}</td>
                        <td>{{ r.counts.moderate }}</td>
                        <td>{{ r.counts.low }}</td>
                        <td>{{ r.counts.outdatedFrameworks }}</td>
                      </tr>
                    }
                  </tbody>
                </table>
              </section>
            }
          }
        }
      </main>
    </div>
  `,
  styles: [`
    .layout { min-height: 100vh; background: #f1f5f9; }
    .header { background: #0f172a; height: 56px; padding: 0 24px; display: flex; align-items: center; gap: 14px; }
    .brand { font-size: 20px; font-weight: 800; text-decoration: none; }
    .logo-re { color: #818cf8; } .logo-pulse { color: white; }
    .title { color: #64748b; font-size: 13px; flex: 1; }
    .back { color: #94a3b8; font-size: 13px; text-decoration: none; }
    .back:hover { color: #818cf8; }
    .content { padding: 20px 24px; display: flex; flex-direction: column; gap: 16px; }
    .card { background: white; border: 1px solid #e2e8f0; border-radius: 10px; padding: 16px 20px; overflow-x: auto; }
    .legend { display: flex; gap: 14px; font-size: 12px; color: #475569; margin-bottom: 10px; }
    .legend i { display: inline-block; width: 10px; height: 10px; border-radius: 2px; margin-right: 5px; }
    .chart { display: flex; align-items: flex-end; gap: 4px; height: 200px; border-bottom: 1px solid #e2e8f0; }
    .col { flex: 1 1 0; min-width: 14px; max-width: 40px; height: 100%; display: flex; flex-direction: column; justify-content: flex-end; align-items: center; position: relative; }
    .stack { width: 100%; display: flex; flex-direction: column-reverse; border-radius: 3px 3px 0 0; overflow: hidden; min-height: 1px; }
    .stack > div { min-height: 1px; }
    .x { position: absolute; bottom: -18px; font-size: 9px; color: #94a3b8; white-space: nowrap; }
    .axis { font-size: 11px; color: #94a3b8; margin-top: 24px; }
    .critical { background: #be185d; } .high { background: #b91c1c; }
    .moderate { background: #c2410c; } .low { background: #a16207; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 7px 10px; text-align: left; border-bottom: 1px solid #f1f5f9; }
    th { font-size: 10px; text-transform: uppercase; color: #475569; background: #f8fafc; }
    .c-critical { color: #be185d; font-weight: 700; } .c-high { color: #b91c1c; font-weight: 700; }
    .btn-export { color: #e2e8f0; border: 1px solid #334155; padding: 6px 12px; border-radius: 8px; font-size: 13px; font-weight: 600; text-decoration: none; }
    .btn-export:hover { border-color: #22c55e; color: #4ade80; }
    .source-filter { display: flex; gap: 6px; align-items: center; font-size: 13px; color: #475569; }
    .source-filter button { padding: 5px 12px; border-radius: 14px; border: 1px solid #e2e8f0; background: white; cursor: pointer; font-size: 13px; }
    .source-filter button.active { background: #6366f1; border-color: #6366f1; color: white; }
    .section-title { font-size: 15px; color: #334155; margin: 8px 0 0; }
    .group-head { display: flex; align-items: center; gap: 10px; margin-bottom: 8px; }
    .group-name { font-size: 15px; font-weight: 800; color: #4f46e5; }
    .pill { font-size: 11px; padding: 2px 8px; border-radius: 10px; background: #f8fafc; }
    .repo-link { color: #1e293b; font-weight: 600; text-decoration: none; }
    .repo-link:hover { color: #4f46e5; text-decoration: underline; }
    .charts { display: grid; grid-template-columns: repeat(auto-fit, minmax(480px, 1fr)); gap: 16px; }
    h3 { margin: 0 0 8px; font-size: 13px; color: #334155; }
    .xls { color: #15803d; font-weight: 600; text-decoration: none; font-size: 12px; }
    .empty { text-align: center; padding: 80px 0; color: #64748b; font-size: 15px; }
    .muted { color: #94a3b8; }
    .msg.err { background: #fee2e2; color: #b91c1c; padding: 8px 12px; border-radius: 8px; }
  `]
})
export class HistoryComponent implements OnInit {
  private http = inject(HttpClient);

  readonly severities = SEVERITIES;
  scans = signal<ScanSummary[]>([]);
  loading = signal(true);
  error = signal('');

  last = signal<LastScan | null>(null);
  /** Filtre de source ('' = toutes). */
  source = signal('');
  sourceNames = computed(() => {
    const names = new Set<string>();
    this.scans().forEach(s => s.bySource?.forEach(b => names.add(b.source)));
    this.last()?.sources.forEach(g => names.add(g.summary.source));
    return [...names].sort();
  });
  /** Scans vus à travers le filtre : décompte de la source choisie (scans antérieurs sans détail par source ignorés). */
  view = computed<ScanSummary[]>(() => {
    const src = this.source();
    if (!src) return this.scans();
    return this.scans().flatMap(s => {
      const b = s.bySource?.find(x => x.source === src);
      return b ? [{ ...s, ...b }] : [];
    });
  });

  readonly vulnSeries = VULN_SERIES;
  readonly fwSeries = FW_SERIES;
  fwView = computed(() => this.view().map(h => ({ ...h,
    outdatedFrameworks: Math.max(0, (h.outdatedFrameworks ?? 0) - (h.eolFrameworks ?? 0) - (h.endingSoonFrameworks ?? 0)) })));
  reversed = computed(() => [...this.view()].reverse());
  max = computed(() => Math.max(1, ...this.view().map(s => this.total(s))));

  ngOnInit() {
    this.http.get<ScanSummary[]>('/api/history?days=90').subscribe({
      next: s => { this.scans.set(s ?? []); this.loading.set(false); },
      error: e => { this.error.set(apiError(e)); this.loading.set(false); }
    });
    this.http.get<LastScan | null>('/api/history/last').subscribe({ next: l => this.last.set(l ?? null), error: () => {} });
  }

  total(s: ScanSummary) { return s.critical + s.high + s.moderate + s.low; }
  pct(n: number) { return (n / this.max()) * 100; }
  tooltip(s: ScanSummary) {
    return `${new Date(s.scannedAt).toLocaleString('fr-FR')} — C ${s.critical} · H ${s.high} · M ${s.moderate} · L ${s.low}`;
  }
}
