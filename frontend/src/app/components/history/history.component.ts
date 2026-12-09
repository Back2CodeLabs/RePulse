import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { apiError } from '../../services/auth.service';

interface ScanSummary {
  scannedAt: string; trigger: 'scheduled' | 'manual'; repoCount: number;
  critical: number; high: number; moderate: number; low: number; outdatedFrameworks: number;
}

const SEVERITIES = ['critical', 'high', 'moderate', 'low'] as const;

@Component({
  selector: 'app-history',
  standalone: true,
  imports: [DatePipe, RouterLink],
  template: `
    <div class="layout">
      <header class="header">
        <a class="brand" routerLink="/"><span class="logo-re">Re</span><span class="logo-pulse">Pulse</span></a>
        <span class="title">Historique des scans (30 jours)</span>
        <a class="back" routerLink="/">← Tableau de bord</a>
      </header>

      <main class="content">
        @if (error()) {
          <div class="msg err">{{ error() }}</div>
        } @else if (loading()) {
          <p class="muted">Chargement…</p>
        } @else if (scans().length === 0) {
          <div class="empty">Aucun scan planifié enregistré pour l'instant.</div>
        } @else {
          <section class="card">
            <div class="legend">
              <span><i class="critical"></i>Critique</span><span><i class="high"></i>Élevée</span>
              <span><i class="moderate"></i>Modérée</span><span><i class="low"></i>Faible</span>
            </div>
            <div class="chart">
              @for (s of scans(); track s.scannedAt) {
                <div class="col" [title]="tooltip(s)">
                  <div class="stack" [style.height.%]="pct(total(s))">
                    @for (sev of severities; track sev) {
                      @if (s[sev] > 0) { <div [class]="sev" [style.flex-grow]="s[sev]"></div> }
                    }
                  </div>
                  <span class="x">{{ s.scannedAt | date:'dd/MM' }}</span>
                </div>
              }
            </div>
            <div class="axis">max : {{ max() }} vulnérabilités</div>
          </section>

          <section class="card">
            <table>
              <thead><tr><th>Date</th><th>Déclenchement</th><th>Dépôts</th><th>Critiques</th><th>Élevées</th><th>Modérées</th><th>Faibles</th><th>Frameworks obsolètes</th></tr></thead>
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
                  </tr>
                }
              </tbody>
            </table>
          </section>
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

  reversed = computed(() => [...this.scans()].reverse());
  max = computed(() => Math.max(1, ...this.scans().map(s => this.total(s))));

  ngOnInit() {
    this.http.get<ScanSummary[]>('/api/history?days=30').subscribe({
      next: s => { this.scans.set(s ?? []); this.loading.set(false); },
      error: e => { this.error.set(apiError(e)); this.loading.set(false); }
    });
  }

  total(s: ScanSummary) { return s.critical + s.high + s.moderate + s.low; }
  pct(n: number) { return (n / this.max()) * 100; }
  tooltip(s: ScanSummary) {
    return `${new Date(s.scannedAt).toLocaleString('fr-FR')} — C ${s.critical} · H ${s.high} · M ${s.moderate} · L ${s.low}`;
  }
}
