import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { NavComponent } from '../nav/nav.component';
import { TrendChartComponent, VULN_SERIES, FW_SERIES } from '../trend-chart/trend-chart.component';
import { AuthService, apiError } from '../../services/auth.service';
import { cvssText, cvssClass } from '../../models/repository.model';

interface RepoRef { id: string; name: string; project: string; source: string; branches?: string[]; }
interface Component_ {
  name: string; type: string; cycle: string; versions: string[];
  currentEol: string | null; currentEolKnown: boolean; currentSupportEnd: string | null;
  latestCycle: string | null; latestVersion: string; latestEol: string | null; latestEolKnown: boolean;
  supportStatus: 'eol' | 'ending-soon' | 'supported' | 'unknown'; isUpToDate: boolean; repos: RepoRef[];
}
interface Dashboard {
  scannedAt: string; repoCount: number; sources: string[];
  security: {
    critical: number; high: number; moderate: number; low: number; reposAffected: number; reposCritical: number;
    transitive: number; fixable: number; internallyFixed?: number; toCheck?: number;
    topRepos: (RepoRef & { critical: number; high: number; moderate: number; low: number })[];
    topAdvisories: { id: string; title: string; severity: string; score: number | null; vector: string; package: string; ecosystem: string; cve: string[]; fixedIn: string; url: string; repos: RepoRef[] }[];
  };
  obsolescence: { eol: number; endingSoon: number; outdated: number; upToDate: number; components: Component_[] };
  eolErrors: { product: string; error: string }[];
}

/** Accueil : état global du dernier scan complet, sécurité et obsolescence séparées, évolution dans le temps. */
@Component({
  selector: 'app-home',
  standalone: true,
  imports: [DatePipe, RouterLink, NavComponent, TrendChartComponent],
  template: `
    <app-nav />
    <main class="page">
      @if (error()) {
        <div class="msg err">{{ error() }}</div>
      } @else if (loading()) {
        <p class="muted">Chargement…</p>
      } @else if (!d()) {
        <div class="empty">
          <p class="big">Aucun scan complet pour l'instant.</p>
          <p>Le tableau de bord se remplit après le premier scan complet (planifié, ou lancé depuis la page Admin).</p>
          @if (auth.user()?.role === 'admin') { <a class="btn" routerLink="/admin">Lancer un scan complet</a> }
          <a class="btn ghost" routerLink="/repos">Voir les dépôts</a>
        </div>
      } @else {
        @let x = d()!;
        <div class="subhead">
          Dernier scan complet : <b>{{ x.scannedAt | date:'dd/MM/yyyy HH:mm' }}</b> · {{ x.repoCount }} dépôts · sources : {{ x.sources.join(', ') }}
          <a class="xls" href="/api/history/last/export" download>⬇ Excel du scan</a>
        </div>

        <div class="two">
          <!-- ================= Sécurité ================= -->
          <section class="panel">
            <h2>🛡 Sécurité <span class="hint">failles connues (CVE / GHSA) dans les dépendances</span></h2>
            <div class="kpis">
              <div class="kpi crit"><b>{{ x.security.critical }}</b><span>critiques</span></div>
              <div class="kpi high"><b>{{ x.security.high }}</b><span>élevées</span></div>
              <div class="kpi mod"><b>{{ x.security.moderate }}</b><span>modérées</span></div>
              <div class="kpi low"><b>{{ x.security.low }}</b><span>faibles</span></div>
            </div>
            <p class="facts">
              <b>{{ x.security.reposAffected }}</b> dépôt(s) touché(s) sur {{ x.repoCount }}, dont <b>{{ x.security.reposCritical }}</b> avec une faille critique ·
              {{ x.security.transitive }} via des dépendances transitives · {{ x.security.fixable }} corrigeables par une mise à jour
              @if (x.security.internallyFixed) { · <b class="internal">🛡 {{ x.security.internallyFixed }} corrigée(s) en interne</b> (hors compteurs) }
              @if (x.security.toCheck) { · <b class="tocheck">{{ x.security.toCheck }} à vérifier</b> (publiées après un correctif interne) }
            </p>
            <app-trend-chart [points]="history()" [series]="vulnSeries" [height]="110" />

            <h3>Dépôts les plus exposés</h3>
            <table>
              <thead><tr><th>Dépôt</th><th>Source</th><th class="n">Crit.</th><th class="n">Élev.</th><th class="n">Mod.</th><th class="n">Faibles</th></tr></thead>
              <tbody>
                @for (r of x.security.topRepos; track r.id) {
                  <tr>
                    <td><a [routerLink]="['/repo', r.source, r.project, r.id]" [queryParams]="{ vuln: 1 }"><span class="proj">{{ r.project }} /</span> {{ r.name }}</a></td>
                    <td class="muted">{{ r.source }}</td>
                    <td class="n" [class.c-crit]="r.critical">{{ r.critical }}</td>
                    <td class="n" [class.c-high]="r.high">{{ r.high }}</td>
                    <td class="n">{{ r.moderate }}</td><td class="n">{{ r.low }}</td>
                  </tr>
                } @empty { <tr><td colspan="6" class="muted">Aucune faille connue 🎉</td></tr> }
              </tbody>
            </table>

            <h3>Failles les plus graves et les plus répandues</h3>
            <table>
              <thead><tr><th>Sévérité</th><th title="Score CVSS de base (0-10)">Score</th><th>Paquet</th><th>Avis</th><th>Corrigé en</th><th class="n">Dépôts</th></tr></thead>
              <tbody>
                @for (a of x.security.topAdvisories; track a.id + a.title) {
                  <tr [title]="a.title">
                    <td><span class="sev" [class]="a.severity">{{ sev(a.severity) }}</span></td>
                    <td><span class="cvss" [class]="cvssClass(a.score)" [title]="a.vector || 'Score CVSS inconnu'">{{ cvssText(a.score) }}</span></td>
                    <td><b>{{ a.package }}</b><span class="muted eco">{{ a.ecosystem }}</span></td>
                    <td><a [href]="a.url" target="_blank" rel="noopener">{{ a.cve[0] || a.id }}</a></td>
                    <td class="fix">{{ a.fixedIn || '—' }}</td>
                    <td class="n">
                      <button class="count" (click)="toggleAdv(a.id + a.title)" [class.open]="openAdv().has(a.id + a.title)"
                              title="Voir les dépôts concernés">{{ a.repos.length }} {{ openAdv().has(a.id + a.title) ? '▾' : '▸' }}</button>
                    </td>
                  </tr>
                  @if (openAdv().has(a.id + a.title)) {
                    <tr class="sub">
                      <td colspan="6">
                        <div class="sub-title">{{ a.title }} — {{ a.repos.length }} dépôt(s) concerné(s) :</div>
                        <ul class="sub-list">
                          @for (r of a.repos; track r.id) {
                            <li>
                              <a [routerLink]="['/repo', r.source, r.project, r.id]" [queryParams]="{ vuln: 1 }"><span class="proj">{{ r.project }} /</span> {{ r.name }}</a>
                              <span class="muted small">{{ r.source }} · {{ r.project }}</span>
                            </li>
                          }
                        </ul>
                        <button class="fold" (click)="toggleAdv(a.id + a.title)">▴ Replier</button>
                      </td>
                    </tr>
                  }
                }
              </tbody>
            </table>
          </section>

          <!-- ================= Obsolescence ================= -->
          <section class="panel">
            <h2>⏳ Obsolescence <span class="hint">montées de version et fins de support (endoflife.date)</span></h2>
            <div class="kpis">
              <div class="kpi eol"><b>{{ x.obsolescence.eol }}</b><span>hors support</span></div>
              <div class="kpi soon"><b>{{ x.obsolescence.endingSoon }}</b><span>fin &lt; 6 mois</span></div>
              <div class="kpi old"><b>{{ x.obsolescence.outdated }}</b><span>version à monter</span></div>
              <div class="kpi ok"><b>{{ x.obsolescence.upToDate }}</b><span>à jour</span></div>
            </div>
            @if (x.eolErrors.length) {
              <div class="warn">
                Dates de fin de support indisponibles : le serveur RePulse n'arrive pas à joindre <b>endoflife.date</b>
                (proxy / pare-feu sortant ?).
                @for (e of x.eolErrors; track e.product) { <div class="small">{{ e.product }} : {{ e.error }}</div> }
              </div>
            }
            <p class="facts">Un composant = un framework dans un dépôt (develop / staging / master fusionnées).</p>
            <app-trend-chart [points]="fwHistory()" [series]="fwSeries" [height]="110" />

            <h3>Frameworks utilisés</h3>
            <table>
              <thead><tr><th>Framework</th><th>Version utilisée</th><th>Fin de support</th><th>Dernière version</th><th>Fin de support</th><th>Dépôts</th></tr></thead>
              <tbody>
                @for (c of x.obsolescence.components; track c.name + c.cycle) {
                  <tr>
                    <td><b>{{ c.name }}</b></td>
                    <td>
                      <span class="ver" [class]="c.supportStatus">{{ c.cycle }}</span>
                      @if (c.versions.length > 1 || c.versions[0] !== c.cycle) { <span class="muted small">{{ c.versions.join(', ') }}</span> }
                    </td>
                    <td>
                      <span class="date" [class]="c.supportStatus">{{ eolText(c.currentEol, c.currentEolKnown, c.supportStatus) }}</span>
                      @if (c.currentSupportEnd) { <div class="muted small">support actif → {{ c.currentSupportEnd | date:'dd/MM/yyyy' }}</div> }
                    </td>
                    <td>{{ c.latestCycle ?? c.latestVersion }} @if (c.latestCycle && c.latestVersion && c.latestVersion !== c.latestCycle) { <span class="muted small">({{ c.latestVersion }})</span> }</td>
                    <td>{{ eolText(c.latestEol, c.latestEolKnown, c.latestCycle ? 'supported' : 'unknown') }}</td>
                    <td class="repos">
                      @for (r of c.repos; track r.id) {
                        <a [routerLink]="['/repo', r.source, r.project, r.id]" [queryParams]="{ tab: 'scan' }" [title]="r.source + ' · ' + r.project + ' · ' + (r.branches ?? []).join(', ')"><span class="proj">{{ r.project }} /</span> {{ r.name }}</a>
                      }
                    </td>
                  </tr>
                } @empty { <tr><td colspan="6" class="muted">Aucun framework détecté.</td></tr> }
              </tbody>
            </table>
          </section>
        </div>
      }
    </main>
  `,
  styles: [`
    .internal { color: #3730a3; } .tocheck { color: #92400e; }
    .cvss { display: inline-block; min-width: 30px; text-align: center; font-weight: 800; font-size: 11px; padding: 1px 5px; border-radius: 6px; font-family: ui-monospace, Consolas, monospace; }
    .cvss-crit { background: #fce7f3; color: #9d174d; } .cvss-high { background: #fee2e2; color: #b91c1c; }
    .cvss-mod { background: #ffedd5; color: #c2410c; } .cvss-low { background: #fef9c3; color: #854d0e; } .cvss-none { background: #f1f5f9; color: #94a3b8; }

    :host { display: block; min-height: 100vh; background: #f1f5f9; }
    .page { padding: 16px 24px 32px; display: flex; flex-direction: column; gap: 14px; }
    .subhead { font-size: 13px; color: #475569; display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
    .xls { margin-left: auto; color: #15803d; font-weight: 600; text-decoration: none; border: 1px solid #bbf7d0; background: white; padding: 4px 10px; border-radius: 8px; }
    .two { display: grid; grid-template-columns: repeat(auto-fit, minmax(560px, 1fr)); gap: 14px; align-items: start; }
    .panel { background: white; border: 1px solid #e2e8f0; border-radius: 12px; padding: 16px 18px; min-width: 0; }
    h2 { margin: 0 0 12px; font-size: 17px; color: #0f172a; display: flex; align-items: baseline; gap: 10px; flex-wrap: wrap; }
    .hint { font-size: 12px; font-weight: 400; color: #94a3b8; }
    h3 { font-size: 13px; color: #334155; margin: 18px 0 6px; text-transform: uppercase; letter-spacing: .03em; }
    .kpis { display: grid; grid-template-columns: repeat(4, 1fr); gap: 8px; }
    .kpi { border-radius: 10px; padding: 10px 12px; display: flex; flex-direction: column; background: #f8fafc; border: 1px solid #e2e8f0; }
    .kpi b { font-size: 26px; line-height: 1.1; }
    .kpi span { font-size: 12px; color: #64748b; }
    .kpi.crit b { color: #be185d; } .kpi.high b { color: #dc2626; } .kpi.mod b { color: #ea580c; } .kpi.low b { color: #ca8a04; }
    .kpi.eol b { color: #7f1d1d; } .kpi.soon b { color: #d97706; } .kpi.old b { color: #4f46e5; } .kpi.ok b { color: #16a34a; }
    .facts { font-size: 12px; color: #64748b; margin: 10px 0 12px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 6px 8px; text-align: left; border-bottom: 1px solid #f1f5f9; vertical-align: top; }
    th { font-size: 10px; text-transform: uppercase; color: #64748b; background: #f8fafc; }
    .n { text-align: right; }
    td a { color: #4338ca; text-decoration: none; } td a:hover { text-decoration: underline; }
    .c-crit { color: #be185d; font-weight: 700; } .c-high { color: #dc2626; font-weight: 700; }
    .sev { color: white; font-size: 10px; font-weight: 700; padding: 1px 6px; border-radius: 6px; text-transform: uppercase; }
    .sev.critical { background: #be185d; } .sev.high { background: #dc2626; } .sev.moderate { background: #ea580c; } .sev.low { background: #ca8a04; }
    .fix { color: #15803d; font-size: 12px; }
    .eco { margin-left: 6px; font-size: 11px; }
    .proj { color: #94a3b8; font-weight: 400; }
    td a[target=_blank] { white-space: nowrap; }
    .count { white-space: nowrap; background: #eef2ff; color: #4338ca; border: 1px solid #c7d2fe; border-radius: 10px; padding: 1px 8px; font-size: 12px; font-weight: 700; cursor: pointer; }
    .count.open, .count:hover { background: #4f46e5; color: white; border-color: #4f46e5; }
    tr.sub td { background: #f8fafc; white-space: normal; }
    .sub-title { font-size: 12px; color: #475569; margin-bottom: 6px; }
    .sub-list { list-style: none; margin: 0; padding: 0; display: grid; grid-template-columns: repeat(auto-fill, minmax(200px, 1fr)); gap: 4px 12px; }
    .sub-list li { display: flex; flex-direction: column; min-width: 0; }
    .sub-list a { font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .fold { margin-top: 8px; background: white; border: 1px solid #c7d2fe; color: #4338ca; border-radius: 8px; padding: 3px 10px; font-size: 12px; cursor: pointer; }
    .fold:hover { background: #eef2ff; }
    table { table-layout: auto; }
    .panel table { max-width: 100%; }
    .panel { overflow-x: auto; }
    .warn { background: #fef3c7; color: #92400e; border: 1px solid #fde68a; border-radius: 8px; padding: 8px 10px; font-size: 12px; margin-top: 10px; }
    .ver { font-weight: 700; padding: 1px 7px; border-radius: 6px; background: #f1f5f9; }
    .ver.eol { background: #fee2e2; color: #7f1d1d; } .ver.ending-soon { background: #fef3c7; color: #92400e; } .ver.supported { background: #dcfce7; color: #166534; }
    .date.eol { color: #b91c1c; font-weight: 700; } .date.ending-soon { color: #b45309; font-weight: 700; }
    .small { font-size: 11px; }
    .repos { display: flex; flex-wrap: wrap; gap: 4px 8px; }
    .muted { color: #94a3b8; }
    .empty { text-align: center; padding: 70px 0; color: #64748b; }
    .empty .big { font-size: 18px; color: #334155; font-weight: 700; }
    .btn { display: inline-block; margin: 6px; background: #6366f1; color: white; padding: 8px 16px; border-radius: 8px; text-decoration: none; font-weight: 600; }
    .btn.ghost { background: white; color: #4338ca; border: 1px solid #c7d2fe; }
    .msg.err { background: #fee2e2; color: #b91c1c; padding: 8px 12px; border-radius: 8px; }
  `]
})
export class HomeComponent implements OnInit {
  private http = inject(HttpClient);
  auth = inject(AuthService);

  readonly vulnSeries = VULN_SERIES;
  readonly cvssText = cvssText;
  readonly cvssClass = cvssClass;
  readonly fwSeries = FW_SERIES;
  d = signal<Dashboard | null>(null);
  history = signal<any[]>([]);
  loading = signal(true);
  error = signal('');
  openAdv = signal<Set<string>>(new Set());
  toggleAdv(k: string) { const s = new Set(this.openAdv()); s.has(k) ? s.delete(k) : s.add(k); this.openAdv.set(s); }

  /** Séries disjointes pour l'empilement : « version à monter » sans les composants déjà hors support / en fin de support. */
  fwHistory = computed(() => this.history().map(h => ({
    ...h,
    outdatedFrameworks: Math.max(0, (h.outdatedFrameworks ?? 0) - (h.eolFrameworks ?? 0) - (h.endingSoonFrameworks ?? 0)),
  })));

  ngOnInit() {
    this.http.get<Dashboard | null>('/api/dashboard').subscribe({
      next: d => { this.d.set(d ?? null); this.loading.set(false); },
      error: e => { this.error.set(apiError(e)); this.loading.set(false); },
    });
    this.http.get<any[]>('/api/history?days=90').subscribe({ next: h => this.history.set(h ?? []), error: () => {} });
  }

  sev(s: string) { return ({ critical: 'critique', high: 'élevée', moderate: 'modérée', low: 'faible' } as Record<string, string>)[s] ?? s; }

  eolText(date: string | null, known: boolean, status: string): string {
    if (date) {
      const d = new Date(date);
      const days = Math.round((d.getTime() - Date.now()) / 86400000);
      const txt = d.toLocaleDateString('fr-FR');
      if (days < 0) return `${txt} (dépassée)`;
      if (days < 183) return `${txt} (dans ${days} j)`;
      return txt;
    }
    if (known) return 'hors support';
    return status === 'unknown' ? 'inconnue' : 'non annoncée';
  }
}
