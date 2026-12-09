import { Component, OnInit, computed, inject, signal, DestroyRef, ElementRef, viewChild } from '@angular/core';
import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, ParamMap, Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { combineLatest } from 'rxjs';
import { apiError } from '../../services/auth.service';
import { BranchPanelComponent } from '../branch-panel/branch-panel.component';
import { NavComponent } from '../nav/nav.component';
import { RemediationDialogComponent, vulnKey } from '../remediation/remediation-dialog.component';
import { TrendChartComponent, VULN_SERIES, FW_SERIES } from '../trend-chart/trend-chart.component';
import { BranchScanResult, ScanResponse, VulnerablePackage, cvssText, cvssClass } from '../../models/repository.model';

interface RepoInfo { id: string; name: string; project: string; source: string; webUrl: string; size: number; defaultBranch: string; branches: string[]; }
interface TreeItem { path: string; name: string; isFolder: boolean; }
interface FileView { path: string; size: number; truncated: boolean; binary: boolean; content: string | null; }
interface Commit { commitId: string; author: string; date: string; message: string; }

/**
 * Consultation d'un dépôt en lecture seule : arborescence, fichiers, derniers commits et résultat du scan.
 * L'état (branche, dossier, fichier, onglet) est dans l'URL : on peut partager un lien vers un fichier.
 */
@Component({
  selector: 'app-repo-browser',
  standalone: true,
  imports: [DatePipe, DecimalPipe, BranchPanelComponent, NavComponent, TrendChartComponent, RemediationDialogComponent],
  template: `
    <div class="layout">
      <app-nav [back]="true">
        @if (info(); as i) { <a class="ext" [href]="i.webUrl" target="_blank" rel="noopener">Ouvrir dans Azure DevOps ↗</a> }
      </app-nav>

      @if (error()) {
        <div class="content"><div class="msg err">{{ error() }}</div></div>
      } @else if (info(); as i) {
        <div class="repo-bar">
          <span class="repo-name">{{ i.name }}</span>
          <span class="tag source">{{ i.source }}</span>
          <span class="tag">{{ i.project }}</span>
          <label class="branch">
            Branche
            <select [value]="branch()" (change)="go({ branch: $any($event.target).value, file: null })">
              @for (b of i.branches; track b) { <option [value]="b" [selected]="b === branch()" [title]="b">{{ b }}</option> }
            </select>
          </label>
          @if (scanned()?.vulnerabilities?.packages?.length) {
            <button class="us-btn" (click)="openUs()" title="Préparer une US Azure DevOps détaillée pour corriger les failles de cette branche">🛠 Créer une US</button>
          }
          <nav class="tabs">
            <button [class.active]="tab() === 'files'" (click)="go({ tab: 'files' })">Fichiers</button>
            <button [class.active]="tab() === 'commits'" (click)="go({ tab: 'commits' })">Commits</button>
            <button [class.active]="tab() === 'scan'" (click)="go({ tab: 'scan' })">Analyse</button>
            <button [class.active]="tab() === 'trend'" (click)="go({ tab: 'trend' })">Évolution</button>
          </nav>
        </div>

        <main class="content">
          @switch (tab()) {
            @case ('files') {
              <div class="crumbs">
                <a (click)="go({ file: null })">{{ i.name }}</a>
                @if (file()) {
                  @for (c of fileCrumbs(); track $index) { <span>/</span><span>{{ c }}</span> }
                }
                <span class="spacer"></span>
                <label class="vuln-toggle" [class.on]="vulnOnly()" [class.disabled]="!scanned()"
                       [title]="scanned() ? 'Ne montrer que les fichiers qui déclarent un paquet vulnérable' : 'Pas de résultat de scan pour cette branche'">
                  <input type="checkbox" [checked]="vulnOnly()" [disabled]="!scanned()" (change)="go({ vuln: vulnOnly() ? null : '1' })" />
                  ⚠ Fichiers avec failles
                  @if (scanned()) { <span class="count">{{ vulnFiles().length }}</span> }
                </label>
              </div>

              <div class="split" [class.with-file]="!!file()">
                <section class="card tree" #treeBox>
                  @if (treeError()) { <div class="msg err small">{{ treeError() }}</div> }
                  @if (vulnOnly()) {
                    @for (f of vulnFiles(); track f.path) {
                      <a class="item" [class.sel]="file() === f.path" (click)="go({ file: f.path })" [title]="f.path">
                        <span class="sev-dot" [class]="f.worst"></span>
                        <span class="vf-name">{{ f.name }}</span>
                        <span class="vf-dir">{{ f.dir }}</span>
                        <span class="vf-count">{{ f.vulns.length }}</span>
                      </a>
                    } @empty { <p class="muted">Aucun fichier lié à une faille sur cette branche.</p> }
                  } @else {
                    @if (rows().length === 0 && loadingDirs().has('/')) { <p class="muted">Chargement…</p> }
                    @for (r of rows(); track r.path) {
                      <a class="item" [class.sel]="file() === r.path" [style.padding-left.px]="8 + r.depth * 16"
                         (click)="r.isFolder ? toggle(r.path) : go({ file: r.path })" [title]="r.path">
                        @if (r.isFolder) {
                          <span class="chev">{{ loadingDirs().has(r.path) ? '…' : (expanded().has(r.path) ? '▾' : '▸') }}</span>📁
                        } @else {
                          <span class="chev"></span>
                          @if (vulnByFile().get(r.path); as vf) { <span class="sev-dot" [class]="vf.worst" [title]="vf.vulns.length + ' faille(s)'"></span> } @else { 📄 }
                        }
                        {{ r.name }}
                      </a>
                    } @empty {
                      @if (!loadingDirs().has('/')) { <p class="muted">Dépôt vide.</p> }
                    }
                  }
                </section>

                @if (file()) {
                  <section class="card viewer">
                    <div class="viewer-head">
                      <b>{{ fileName() }}</b>
                      @if (view(); as v) { <span class="muted">{{ v.size | number }} octets</span> }
                      <span class="spacer"></span>
                      <a class="btn" [href]="rawUrl()" download>Télécharger</a>
                      <button class="btn" (click)="go({ file: null })">Fermer</button>
                    </div>
                    @if (fileVulns().length) {
                      <div class="vuln-panel">
                        <div class="vp-title">{{ fileVulns().length }} faille(s) liée(s) à ce fichier
                          <button class="us-btn small" (click)="openUs(fileVulns())">🛠 US pour ces failles</button></div>
                        @for (v of fileVulns(); track $index) {
                          <div class="vp-row">
                            <span class="sev" [class]="v.severity">{{ sevLabel(v.severity) }}</span>
                            <span class="cvss" [class]="cvssClass(v.score)" [title]="v.cvssVector || 'Score CVSS inconnu'">{{ cvssText(v.score) }}</span>
                            <b>{{ v.name }}&#64;{{ v.installedVersion }}</b>
                            @if (v.direct === false) { <span class="muted">transitive</span> }
                            <a [href]="v.url" target="_blank" rel="noopener">{{ v.id || 'avis' }}</a>
                            <span class="vp-title-text">{{ v.title }}</span>
                            @if (v.fixedIn) { <span class="fix">→ {{ v.fixedIn }}</span> }
                          </div>
                        }
                        @if (hitLines().length) {
                          <div class="vp-lines">
                            Lignes mentionnant ces paquets :
                            @for (l of hitLines().slice(0, 60); track l) { <a (click)="jump(l)">{{ l }}</a> }
                            @if (hitLines().length > 60) { <span class="muted">… +{{ hitLines().length - 60 }}</span> }
                          </div>
                        }
                      </div>
                    }
                    @if (viewLoading()) { <p class="muted pad">Chargement…</p> }
                    @else if (view(); as v) {
                      @if (v.binary) {
                        <p class="muted pad">Fichier binaire : pas d'aperçu, utiliser « Télécharger ».</p>
                      } @else {
                        @if (v.truncated) { <p class="warn">Aperçu limité au premier Mo du fichier.</p> }
                        <div class="code" #codeBox>
                          @for (l of hitLines(); track l) { <div class="hl" [style.top.px]="8 + (l - 1) * 18"></div> }
                          <pre class="ln">{{ lineNumbers() }}</pre><pre class="src">{{ v.content }}</pre>
                        </div>
                      }
                    }
                  </section>
                } @else if (readme()) {
                  <section class="card viewer">
                    <div class="viewer-head"><b>README</b></div>
                    <pre class="readme">{{ readme() }}</pre>
                  </section>
                }
              </div>
            }

            @case ('commits') {
              <section class="card">
                @if (commitsLoading()) { <p class="muted">Chargement…</p> }
                <table>
                  <thead><tr><th>Commit</th><th>Date</th><th>Auteur</th><th>Message</th></tr></thead>
                  <tbody>
                    @for (c of commits(); track c.commitId) {
                      <tr>
                        <td><a class="mono" [href]="i.webUrl + '/commit/' + c.commitId" target="_blank" rel="noopener">{{ c.commitId.slice(0, 8) }}</a></td>
                        <td class="nowrap">{{ c.date | date:'dd/MM/yyyy HH:mm' }}</td>
                        <td class="nowrap">{{ c.author }}</td>
                        <td>{{ c.message }}</td>
                      </tr>
                    }
                  </tbody>
                </table>
              </section>
            }

            @case ('trend') {
              <section class="card">
                <h3 class="t">Failles dans le temps (scans complets, toutes branches)</h3>
                <app-trend-chart [points]="series()" [series]="vulnSeries" [height]="170" />
              </section>
              <section class="card">
                <h3 class="t">Frameworks : obsolescence et fins de support</h3>
                <app-trend-chart [points]="fwSeriesPoints()" [series]="fwSeries" [height]="120" />
              </section>
              <section class="card">
                <table>
                  <thead><tr><th>Scan</th><th>Critiques</th><th>Élevées</th><th>Modérées</th><th>Faibles</th><th>Frameworks obsolètes</th><th>Hors support</th><th>Fin &lt; 6 mois</th></tr></thead>
                  <tbody>
                    @for (p of seriesDesc(); track p.scannedAt) {
                      <tr>
                        <td class="nowrap">{{ p.scannedAt | date:'dd/MM/yyyy HH:mm' }}</td>
                        <td>{{ p.critical }}</td><td>{{ p.high }}</td><td>{{ p.moderate }}</td><td>{{ p.low }}</td>
                        <td>{{ p.outdatedFrameworks }}</td><td>{{ p.eolFrameworks }}</td><td>{{ p.endingSoonFrameworks }}</td>
                      </tr>
                    } @empty { <tr><td colspan="8" class="muted">Ce dépôt n'apparaît encore dans aucun scan complet (1.4.0 et suivants).</td></tr> }
                  </tbody>
                </table>
              </section>
            }

            @case ('scan') {
              @if (scanLoading()) { <p class="muted">Analyse en cours…</p> }
              @else if (scan().length === 0) { <p class="muted">Aucun résultat de scan pour ce dépôt.</p> }
              @else {
                <div class="branches">
                  @for (b of scan(); track b.name) { <app-branch-panel [branch]="b" /> }
                </div>
              }
            }
          }
        </main>
      } @else {
        <div class="content"><p class="muted">Chargement…</p></div>
      }
      @if (usOpen()) {
        <app-remediation-dialog [source]="info()!.source" [project]="info()!.project" [repoId]="info()!.id" [repoName]="info()!.project + ' / ' + info()!.name"
          [branch]="branch()" [vulns]="scanned()!.vulnerabilities.packages" [initial]="usInitial()" (closed)="usOpen.set(false)" />
      }
    </div>
  `,
  styles: [`
    .us-btn { background: #4f46e5; color: white; border: none; border-radius: 8px; padding: 6px 12px; font-size: 13px; font-weight: 600; cursor: pointer; margin-left: 12px; }
    .us-btn:hover { background: #4338ca; }
    .us-btn.small { font-size: 11px; padding: 2px 8px; margin-left: 10px; }
    .cvss { display: inline-block; min-width: 30px; text-align: center; font-weight: 800; font-size: 11px; padding: 1px 5px; border-radius: 6px; font-family: ui-monospace, Consolas, monospace; }
    .cvss-crit { background: #fce7f3; color: #9d174d; } .cvss-high { background: #fee2e2; color: #b91c1c; }
    .cvss-mod { background: #ffedd5; color: #c2410c; } .cvss-low { background: #fef9c3; color: #854d0e; } .cvss-none { background: #f1f5f9; color: #94a3b8; }

    .layout { min-height: 100vh; background: #f1f5f9; display: flex; flex-direction: column; overflow-x: hidden; }
    .header { background: #0f172a; height: 56px; padding: 0 24px; display: flex; align-items: center; gap: 14px; }
    .brand { font-size: 20px; font-weight: 800; text-decoration: none; }
    .logo-re { color: #818cf8; } .logo-pulse { color: white; }
    .title { color: #64748b; font-size: 13px; flex: 1; }
    .ext { color: #94a3b8; font-size: 13px; text-decoration: none; }
    h3.t { margin: 0 0 8px; font-size: 13px; color: #334155; }
    .back:hover, .ext:hover { color: #818cf8; }
    .repo-bar { background: white; border-bottom: 1px solid #e2e8f0; padding: 10px 24px; display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
    .repo-name { font-size: 17px; font-weight: 800; color: #1e293b; }
    .tag { font-size: 11px; color: #64748b; background: #f1f5f9; padding: 2px 8px; border-radius: 8px; }
    .tag.source { color: #4f46e5; background: #eef2ff; font-weight: 700; }
    .branch { font-size: 12px; color: #64748b; display: flex; align-items: center; gap: 6px; margin-left: 12px; }
    .branch select { max-width: 280px; text-overflow: ellipsis; padding: 4px 8px; border: 1px solid #e2e8f0; border-radius: 6px; font-size: 13px; }
    .tabs { margin-left: auto; display: flex; gap: 4px; }
    .tabs button { background: none; border: 1px solid transparent; padding: 6px 14px; border-radius: 8px; cursor: pointer; font-size: 13px; color: #475569; }
    .tabs button.active { background: #eef2ff; color: #4f46e5; border-color: #c7d2fe; font-weight: 700; }
    .content { padding: 16px 24px; flex: 1; display: flex; flex-direction: column; gap: 12px; min-height: 0; }
    .crumbs { font-size: 13px; display: flex; gap: 6px; flex-wrap: wrap; color: #94a3b8; }
    .crumbs a { color: #4f46e5; cursor: pointer; }
    .crumbs a:hover { text-decoration: underline; }
    .crumbs .spacer { flex: 1; }
    .vuln-toggle { display: flex; align-items: center; gap: 6px; font-size: 13px; color: #475569; background: white; border: 1px solid #e2e8f0; padding: 4px 10px; border-radius: 14px; cursor: pointer; }
    .vuln-toggle.on { border-color: #f87171; color: #b91c1c; background: #fef2f2; font-weight: 600; }
    .vuln-toggle.disabled { opacity: .5; cursor: default; }
    .vuln-toggle .count { background: #fee2e2; color: #b91c1c; border-radius: 8px; padding: 0 6px; font-size: 11px; font-weight: 700; }
    .chev { display: inline-block; width: 14px; color: #94a3b8; font-size: 11px; }
    .sev-dot { display: inline-block; width: 9px; height: 9px; border-radius: 50%; margin: 0 4px 0 2px; flex-shrink: 0; }
    .critical { background: #be185d; } .high { background: #dc2626; } .moderate { background: #ea580c; } .low { background: #ca8a04; } .info { background: #94a3b8; }
    .vf-name { font-weight: 600; }
    .vf-dir { color: #94a3b8; font-size: 11px; margin-left: 6px; overflow: hidden; text-overflow: ellipsis; }
    .vf-count { margin-left: auto; padding-left: 8px; font-size: 11px; font-weight: 700; color: #b91c1c; }
    .tree a.item { display: flex; align-items: center; gap: 2px; }
    .vuln-panel { border-bottom: 1px solid #fecaca; background: #fff7f7; padding: 8px 12px; font-size: 12px; max-height: 220px; overflow: auto; }
    .vp-title { font-weight: 700; color: #b91c1c; margin-bottom: 4px; }
    .vp-row { display: flex; gap: 8px; align-items: baseline; padding: 2px 0; flex-wrap: wrap; }
    .vp-row a { color: #4f46e5; }
    .vp-title-text { color: #475569; }
    .fix { color: #15803d; font-weight: 600; }
    .sev { color: white; font-size: 10px; font-weight: 700; padding: 1px 6px; border-radius: 6px; text-transform: uppercase; }
    .vp-lines { margin-top: 6px; color: #475569; display: flex; flex-wrap: wrap; gap: 6px; }
    .vp-lines a { color: #4f46e5; cursor: pointer; font-family: ui-monospace, Consolas, monospace; }
    .hl { position: absolute; left: 0; right: 0; height: 18px; background: rgba(250, 204, 21, .28); pointer-events: none; }
    .msg.err.small { font-size: 12px; padding: 6px 8px; margin-bottom: 6px; }
    .split > * { min-width: 0; }
    .split { display: grid; grid-template-columns: minmax(240px, 1fr); gap: 12px; align-items: start; }
    .split.with-file, .split:has(.viewer) { grid-template-columns: minmax(220px, 320px) 1fr; }
    .card { background: white; border: 1px solid #e2e8f0; border-radius: 10px; padding: 10px 12px; overflow-x: auto; }
    .tree { max-height: calc(100vh - 190px); overflow-y: auto; display: flex; flex-direction: column; }
    .item { flex: 0 0 auto; padding: 5px 8px; border-radius: 6px; font-size: 13px; color: #1e293b; cursor: pointer; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .item:hover { background: #f8fafc; color: #4f46e5; }
    .item.sel { background: #eef2ff; color: #4f46e5; font-weight: 600; }
    .viewer { padding: 0; min-width: 0; }
    .viewer-head { display: flex; align-items: center; gap: 10px; padding: 8px 12px; border-bottom: 1px solid #e2e8f0; font-size: 13px; }
    .spacer { flex: 1; }
    .btn { background: white; border: 1px solid #e2e8f0; padding: 4px 10px; border-radius: 6px; font-size: 12px; cursor: pointer; color: #334155; text-decoration: none; }
    .btn:hover { border-color: #6366f1; color: #4f46e5; }
    .code { position: relative; display: flex; max-height: calc(100vh - 230px); overflow: auto; font: 12px/18px ui-monospace, SFMono-Regular, Consolas, monospace; }
    .code pre { margin: 0; padding: 8px 10px; font: inherit; position: relative; }
    .ln { color: #94a3b8; text-align: right; user-select: none; background: rgba(248, 250, 252, .8); border-right: 1px solid #e2e8f0; position: sticky; left: 0; }
    .src { color: #0f172a; white-space: pre; tab-size: 4; }
    .readme { margin: 0; padding: 12px; font: 13px/1.5 ui-monospace, Consolas, monospace; white-space: pre-wrap; color: #334155; max-height: calc(100vh - 230px); overflow: auto; }
    .warn { background: #fef3c7; color: #92400e; font-size: 12px; margin: 0; padding: 6px 12px; }
    .pad { padding: 12px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 7px 10px; text-align: left; border-bottom: 1px solid #f1f5f9; vertical-align: top; }
    th { font-size: 10px; text-transform: uppercase; color: #475569; background: #f8fafc; }
    .mono { font-family: ui-monospace, Consolas, monospace; color: #4f46e5; }
    .nowrap { white-space: nowrap; }
    .branches { display: grid; grid-template-columns: repeat(auto-fill, minmax(320px, 1fr)); gap: 10px; }
    .muted { color: #94a3b8; font-size: 13px; }
    .msg.err { background: #fee2e2; color: #b91c1c; padding: 8px 12px; border-radius: 8px; }
  `]
})
export class RepoBrowserComponent implements OnInit {
  private http = inject(HttpClient);
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private destroyRef = inject(DestroyRef);
  private codeBox = viewChild<ElementRef<HTMLElement>>('codeBox');

  info = signal<RepoInfo | null>(null);
  error = signal('');
  branch = signal('');
  file = signal<string | null>(null);
  tab = signal<'files' | 'commits' | 'scan' | 'trend'>('files');
  readonly vulnSeries = VULN_SERIES;
  usOpen = signal(false);
  usInitial = signal<string[] | null>(null);
  openUs(only?: VulnerablePackage[]) { this.usInitial.set(only ? only.map(vulnKey) : null); this.usOpen.set(true); }
  readonly cvssText = cvssText;
  readonly cvssClass = cvssClass;
  readonly fwSeries = FW_SERIES;
  series = signal<any[]>([]);
  seriesDesc = computed(() => [...this.series()].reverse());
  fwSeriesPoints = computed(() => this.series().map(h => ({ ...h,
    outdatedFrameworks: Math.max(0, (h.outdatedFrameworks ?? 0) - (h.eolFrameworks ?? 0) - (h.endingSoonFrameworks ?? 0)) })));
  vulnOnly = signal(false);

  /** Contenu des dossiers déjà chargés (chemin → enfants), dossiers dépliés, dossiers en cours de chargement. */
  children = signal<Map<string, TreeItem[]>>(new Map());
  expanded = signal<Set<string>>(new Set(['/']));
  loadingDirs = signal<Set<string>>(new Set());
  treeError = signal('');

  view = signal<FileView | null>(null);
  viewLoading = signal(false);
  readme = signal<string | null>(null);
  commits = signal<Commit[]>([]);
  commitsLoading = signal(false);
  scanAll = signal<BranchScanResult[]>([]);
  scanLoading = signal(false);

  private base = '';
  private loaded = { branch: '', file: '', commits: '' };

  /** Arborescence aplatie : seuls les dossiers dépliés montrent leurs enfants. */
  rows = computed(() => {
    const out: (TreeItem & { depth: number })[] = [];
    const kids = this.children(), open = this.expanded();
    const walk = (dir: string, depth: number) => {
      for (const it of kids.get(dir) ?? []) {
        out.push({ ...it, depth });
        if (it.isFolder && open.has(it.path)) walk(it.path, depth + 1);
      }
    };
    walk('/', 0);
    return out;
  });

  /** Résultat du scan de la branche affichée (null si la branche n'est pas scannée). */
  scanned = computed(() => this.scanAll().find(b => b.name === this.branch()) ?? null);
  scan = computed(() => this.scanAll());

  /** Fichiers qui déclarent un paquet vulnérable, pire sévérité d'abord. */
  vulnFiles = computed(() => {
    const map = new Map<string, VulnerablePackage[]>();
    for (const v of this.scanned()?.vulnerabilities.packages ?? [])
      for (const f of v.files ?? []) { if (!map.has(f)) map.set(f, []); map.get(f)!.push(v); }
    return [...map.entries()].map(([path, vulns]) => {
      const worst = vulns.map(v => v.severity).sort((a, b) => rank(a) - rank(b))[0];
      const i = path.lastIndexOf('/');
      return { path, vulns, worst, name: path.slice(i + 1), dir: path.slice(0, Math.max(i, 1)) };
    }).sort((a, b) => rank(a.worst) - rank(b.worst) || b.vulns.length - a.vulns.length || a.path.localeCompare(b.path));
  });
  vulnByFile = computed(() => new Map(this.vulnFiles().map(f => [f.path, f])));
  fileVulns = computed(() => (this.vulnByFile().get(this.file() ?? '')?.vulns ?? []).slice().sort((a, b) => rank(a.severity) - rank(b.severity) || (b.score ?? -1) - (a.score ?? -1)));

  /** Lignes du fichier affiché qui mentionnent un paquet vulnérable (surlignées). */
  hitLines = computed(() => {
    const content = this.view()?.content;
    const vulns = this.fileVulns();
    if (!content || !vulns.length) return [] as number[];
    const names = [...new Set(vulns.map(v => v.name.includes(':') ? v.name.split(':').pop()! : v.name))];
    const re = new RegExp(`(^|[^\\w@.-])(${names.map(escapeRe).join('|')})($|[^\\w.-])`, 'i');
    const hits: number[] = [];
    content.split('\n').forEach((line, i) => { if (re.test(line)) hits.push(i + 1); });
    return hits;
  });

  fileCrumbs = computed(() => (this.file() ?? '').split('/').filter(Boolean));
  fileName = computed(() => this.file()?.split('/').pop() ?? '');
  lineNumbers = computed(() => {
    const n = (this.view()?.content ?? '').split('\n').length;
    return Array.from({ length: n }, (_, i) => i + 1).join('\n');
  });
  rawUrl = computed(() => `${this.base}/raw?branch=${encodeURIComponent(this.branch())}&path=${encodeURIComponent(this.file() ?? '')}`);

  ngOnInit() {
    combineLatest([this.route.paramMap, this.route.queryParamMap])
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(([p, q]) => {
        const base = `/api/browse/${enc(p.get('source'))}/${enc(p.get('project'))}/${enc(p.get('id'))}`;
        if (base !== this.base) {
          this.base = base;
          this.info.set(null);
          this.error.set('');
          this.loaded = { branch: '', file: '', commits: '' };
          this.http.get<RepoInfo>(base).subscribe({
            next: i => { this.info.set(i); this.apply(q.get('branch') || i.defaultBranch || i.branches[0] || '', q); },
            error: e => this.error.set(apiError(e)),
          });
          this.loadScan(p.get('id')!);
          this.http.get<any[]>(`/api/history/repo/${enc(p.get('id'))}?days=90`).subscribe({ next: s => this.series.set(s ?? []), error: () => {} });
        } else if (this.info()) {
          this.apply(q.get('branch') || this.info()!.defaultBranch, q);
        }
      });
  }

  private apply(branch: string, q: ParamMap) {
    this.branch.set(branch);
    this.file.set(q.get('file'));
    this.tab.set((q.get('tab') as any) || 'files');
    this.vulnOnly.set(q.get('vuln') === '1');

    if (this.loaded.branch !== branch) {
      // nouvelle branche : arborescence repartie de la racine
      this.loaded.branch = branch;
      this.loaded.file = '';
      this.children.set(new Map());
      this.expanded.set(new Set(['/']));
      this.readme.set(null);
      this.loadDir('/');
    }
    if (this.tab() === 'files') {
      const f = this.file();
      const fk = `${branch}|${f}`;
      if (f && fk !== this.loaded.file) {
        this.loaded.file = fk;
        this.loadFile();
        this.revealFile(f);
      }
    } else if (this.tab() === 'commits' && this.loaded.commits !== branch) {
      this.loaded.commits = branch;
      this.loadCommits();
    }
  }

  go(change: { branch?: string; file?: string | null; tab?: string; vuln?: string | null }) {
    this.router.navigate([], { relativeTo: this.route, queryParamsHandling: 'merge', queryParams: change, replaceUrl: true });
  }

  /** Clic sur un dossier : déplie (chargement à la demande) ou replie. */
  toggle(path: string) {
    const open = new Set(this.expanded());
    if (open.has(path)) { open.delete(path); this.expanded.set(open); return; }
    open.add(path);
    this.expanded.set(open);
    if (!this.children().has(path)) this.loadDir(path);
  }

  /** Déplie les dossiers parents d'un fichier ouvert depuis le filtre ou un lien. */
  private revealFile(file: string) {
    const parts = file.split('/').filter(Boolean).slice(0, -1);
    const open = new Set(this.expanded());
    let dir = '';
    for (const part of parts) {
      dir += '/' + part;
      open.add(dir);
      if (!this.children().has(dir)) this.loadDir(dir);
    }
    this.expanded.set(open);
  }

  jump(line: number) {
    const box = this.codeBox()?.nativeElement;
    if (box) box.scrollTo({ top: Math.max(0, 8 + (line - 1) * 18 - 80), behavior: 'smooth' });
  }

  sevLabel(s: string) { return ({ critical: 'critique', high: 'élevée', moderate: 'modérée', low: 'faible' } as Record<string, string>)[s] ?? s; }

  private q(extra: Record<string, string>) {
    return '?' + new URLSearchParams({ branch: this.branch(), ...extra }).toString();
  }

  private setLoading(path: string, on: boolean) {
    const s = new Set(this.loadingDirs());
    on ? s.add(path) : s.delete(path);
    this.loadingDirs.set(s);
  }

  private loadDir(path: string) {
    const branch = this.branch();
    this.setLoading(path, true);
    this.treeError.set('');
    this.http.get<{ items: TreeItem[] }>(`${this.base}/tree${this.q({ path })}`).subscribe({
      next: r => {
        this.setLoading(path, false);
        if (branch !== this.branch()) return; // réponse d'une branche quittée entre-temps
        const m = new Map(this.children());
        m.set(path, r.items);
        this.children.set(m);
        if (path === '/') {
          const readme = r.items.find(i => !i.isFolder && /^readme(\.md|\.txt)?$/i.test(i.name));
          if (readme) this.http.get<FileView>(`${this.base}/file${this.q({ path: readme.path })}`)
            .subscribe({ next: f => this.readme.set(f.binary ? null : f.content), error: () => {} });
        }
      },
      error: e => {
        this.setLoading(path, false);
        const open = new Set(this.expanded()); open.delete(path); this.expanded.set(open);
        this.treeError.set(`${path} : ${apiError(e)}`);
      },
    });
  }

  private loadFile() {
    this.viewLoading.set(true);
    this.view.set(null);
    this.http.get<FileView>(`${this.base}/file${this.q({ path: this.file()! })}`).subscribe({
      next: f => { this.view.set(f); this.viewLoading.set(false); },
      error: e => { this.viewLoading.set(false); this.treeError.set(`${this.file()} : ${apiError(e)}`); },
    });
  }

  private loadCommits() {
    this.commitsLoading.set(true);
    this.http.get<Commit[]>(`${this.base}/commits${this.q({ top: '50' })}`).subscribe({
      next: c => { this.commits.set(c); this.commitsLoading.set(false); },
      error: () => this.commitsLoading.set(false),
    });
  }

  private loadScan(repoId: string) {
    this.scanLoading.set(true);
    this.http.get<ScanResponse>(`/api/repositories?repoIds=${encodeURIComponent(repoId)}`).subscribe({
      next: r => { this.scanAll.set(r.repos[0]?.branches.filter(b => b.exists) ?? []); this.scanLoading.set(false); },
      error: () => this.scanLoading.set(false),
    });
  }
}

function enc(s: string | null) { return encodeURIComponent(s ?? ''); }
function escapeRe(s: string) { return s.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&'); }
function rank(s: string) { return ({ critical: 0, high: 1, moderate: 2, low: 3 } as Record<string, number>)[s] ?? 4; }
