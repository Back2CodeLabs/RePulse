import { Component, computed, input } from '@angular/core';
import { DatePipe } from '@angular/common';

export interface TrendSeries { key: string; label: string; color: string; }
export interface TrendPoint { scannedAt: string; [k: string]: any; }

/** Histogramme empilé dans le temps (une colonne par scan), sans dépendance graphique. */
@Component({
  selector: 'app-trend-chart',
  standalone: true,
  imports: [DatePipe],
  template: `
    <div class="legend">
      @for (s of series(); track s.key) { <span><i [style.background]="s.color"></i>{{ s.label }}</span> }
      <span class="max">max {{ max() }}</span>
    </div>
    @if (points().length === 0) {
      <p class="empty">Pas encore de scan complet enregistré.</p>
    } @else {
      <div class="chart" [style.height.px]="height()">
        @for (p of points(); track p.scannedAt) {
          <div class="col" [title]="tip(p)">
            <div class="stack" [style.height.%]="pct(total(p))">
              @for (s of series(); track s.key) {
                @if (p[s.key] > 0) { <div [style.flex-grow]="p[s.key]" [style.background]="s.color"></div> }
              }
            </div>
          </div>
        }
      </div>
      <div class="axis">
        <span>{{ points()[0].scannedAt | date:'dd/MM HH:mm' }}</span>
        <span>{{ points()[points().length - 1].scannedAt | date:'dd/MM HH:mm' }}</span>
      </div>
    }
  `,
  styles: [`
    .legend { display: flex; gap: 12px; font-size: 11px; color: #475569; margin-bottom: 8px; flex-wrap: wrap; }
    .legend i { display: inline-block; width: 9px; height: 9px; border-radius: 2px; margin-right: 4px; }
    .legend .max { margin-left: auto; color: #94a3b8; }
    .chart { display: flex; align-items: flex-end; gap: 3px; border-bottom: 1px solid #e2e8f0; }
    .col { flex: 1 1 0; min-width: 4px; max-width: 36px; height: 100%; display: flex; align-items: flex-end; }
    .col:hover .stack { opacity: .75; }
    .stack { width: 100%; display: flex; flex-direction: column-reverse; border-radius: 3px 3px 0 0; overflow: hidden; min-height: 1px; background: #e2e8f0; }
    .stack > div { min-height: 1px; }
    .axis { display: flex; justify-content: space-between; font-size: 10px; color: #94a3b8; margin-top: 4px; }
    .empty { color: #94a3b8; font-size: 13px; margin: 20px 0; text-align: center; }
  `]
})
export class TrendChartComponent {
  points = input.required<TrendPoint[]>();
  series = input.required<TrendSeries[]>();
  height = input(160);

  max = computed(() => Math.max(1, ...this.points().map(p => this.total(p))));
  total(p: TrendPoint) { return this.series().reduce((n, s) => n + (p[s.key] ?? 0), 0); }
  pct(n: number) { return (n / this.max()) * 100; }
  tip(p: TrendPoint) {
    return new Date(p.scannedAt).toLocaleString('fr-FR') + ' — ' + this.series().map(s => `${s.label} ${p[s.key] ?? 0}`).join(' · ');
  }
}

export const VULN_SERIES: TrendSeries[] = [
  { key: 'critical', label: 'Critiques', color: '#be185d' },
  { key: 'high', label: 'Élevées', color: '#dc2626' },
  { key: 'moderate', label: 'Modérées', color: '#ea580c' },
  { key: 'low', label: 'Faibles', color: '#ca8a04' },
];
export const FW_SERIES: TrendSeries[] = [
  { key: 'eolFrameworks', label: 'Hors support', color: '#7f1d1d' },
  { key: 'endingSoonFrameworks', label: 'Fin < 6 mois', color: '#d97706' },
  { key: 'outdatedFrameworks', label: 'Version à monter', color: '#6366f1' },
];
