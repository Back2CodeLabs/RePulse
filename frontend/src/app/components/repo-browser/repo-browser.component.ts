import { Component, OnInit, computed, inject, signal, DestroyRef } from '@angular/core';
import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { combineLatest } from 'rxjs';
import { apiError } from '../../services/auth.service';
import { BranchPanelComponent } from '../branch-panel/branch-panel.component';
import { BranchScanResult, ScanResponse } from '../../models/repository.model';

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
  imports: [DatePipe, DecimalPipe, RouterLink, BranchPanelComponent],
  template: `
    <div class="layout">
      <header class="header">
        <a class="brand" routerLink="/"><span class="logo-re">Re</span><span class="logo-pulse">Pulse</span></a>
        <span class="title">Consultation du dépôt</span>
        @if (info(); as i) {
          <a class="ext" [href]="i.webUrl" target="_blank" rel="noopener">Ouvrir dans Azure DevOps ↗</a>
        }
        <a class="back" routerLink="/">← Tableau de bord</a>
      </header>

      @if (error()) {
        <div class="content"><div class="msg err">{{ error() }}</div></div>
      } @else if (info(); as i) {
        <div class="repo-bar">
          <span class="repo-name">{{ i.name }}</span>
          <span class="tag source">{{ i.source }}</span>
          <span class="tag">{{ i.project }}</span>
          <label class="branch">
            Branche
            <select [value]="branch()" (change)="go({ branch: $any($event.target).value, path: '/', file: null })">
              @for (b of i.branches; track b) { <option [value]="b" [selected]="b === branch()" [title]="b">{{ b }}</option> }
            </select>
          </label>
          <nav class="tabs">
            <button [class.active]="tab() === 'files'" (click)="go({ tab: 'files' })">Fichiers</button>
            <button [class.active]="tab() === 'commits'" (click)="go({ tab: 'commits' })">Commits</button>
            <button [class.active]="tab() === 'scan'" (click)="go({ tab: 'scan' })">Analyse</button>
          </nav>
        </div>

        <main class="content">
          @switch (tab()) {
            @case ('files') {
              <div class="crumbs">
                <a (click)="go({ path: '/', file: null })">{{ i.name }}</a>
                @for (c of crumbs(); track c.path) {
                  <span>/</span><a (click)="go({ path: c.path, file: null })">{{ c.name }}</a>
                }
                @if (file()) { <span>/</span><b>{{ fileName() }}</b> }
              </div>

              <div class="split" [class.with-file]="!!file()">
                <section class="card tree">
                  @if (treeLoading()) { <p class="muted">Chargement…</p> }
                  @else {
                    @if (path() !== '/') {
                      <a class="item" (click)="go({ path: parent(path()), file: null })">📁 ..</a>
                    }
                    @for (it of tree(); track it.path) {
                      @if (it.isFolder) {
                        <a class="item" (click)="go({ path: it.path, file: null })">📁 {{ it.name }}</a>
                      } @else {
                        <a class="item" [class.sel]="file() === it.path" (click)="go({ file: it.path })">📄 {{ it.name }}</a>
                      }
                    } @empty { <p class="muted">Dossier vide.</p> }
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
                    @if (viewLoading()) { <p class="muted pad">Chargement…</p> }
                    @else if (view(); as v) {
                      @if (v.binary) {
                        <p class="muted pad">Fichier binaire : pas d'aperçu, utiliser « Télécharger ».</p>
                      } @else {
                        @if (v.truncated) { <p class="warn">Aperçu limité au premier Mo du fichier.</p> }
                        <div class="code"><pre class="ln">{{ lineNumbers() }}</pre><pre class="src">{{ v.content }}</pre></div>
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
    </div>
  `,
  styles: [`
    .layout { min-height: 100vh; background: #f1f5f9; display: flex; flex-direction: column; overflow-x: hidden; }
    .header { background: #0f172a; height: 56px; padding: 0 24px; display: flex; align-items: center; gap: 14px; }
    .brand { font-size: 20px; font-weight: 800; text-decoration: none; }
    .logo-re { color: #818cf8; } .logo-pulse { color: white; }
    .title { color: #64748b; font-size: 13px; flex: 1; }
    .back, .ext { color: #94a3b8; font-size: 13px; text-decoration: none; }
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
    .code { display: flex; max-height: calc(100vh - 230px); overflow: auto; font: 12px/1.5 ui-monospace, SFMono-Regular, Consolas, monospace; }
    .code pre { margin: 0; padding: 8px 10px; }
    .ln { color: #94a3b8; text-align: right; user-select: none; background: #f8fafc; border-right: 1px solid #e2e8f0; position: sticky; left: 0; }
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

  info = signal<RepoInfo | null>(null);
  error = signal('');
  branch = signal('');
  path = signal('/');
  file = signal<string | null>(null);
  tab = signal<'files' | 'commits' | 'scan'>('files');

  tree = signal<TreeItem[]>([]);
  treeLoading = signal(false);
  view = signal<FileView | null>(null);
  viewLoading = signal(false);
  readme = signal<string | null>(null);
  commits = signal<Commit[]>([]);
  commitsLoading = signal(false);
  scan = signal<BranchScanResult[]>([]);
  scanLoading = signal(false);

  private base = '';
  private loaded = { tree: '', file: '', commits: '', scan: false };

  crumbs = computed(() => {
    const parts = this.path().split('/').filter(Boolean);
    return parts.map((name, i) => ({ name, path: '/' + parts.slice(0, i + 1).join('/') }));
  });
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
          this.loaded = { tree: '', file: '', commits: '', scan: false };
          this.http.get<RepoInfo>(base).subscribe({
            next: i => { this.info.set(i); this.apply(q.get('branch') || i.defaultBranch || i.branches[0] || '', q); },
            error: e => this.error.set(apiError(e)),
          });
          this.loadScan(p.get('id')!);
        } else if (this.info()) {
          this.apply(q.get('branch') || this.info()!.defaultBranch, q);
        }
      });
  }

  private apply(branch: string, q: import('@angular/router').ParamMap) {
    this.branch.set(branch);
    this.path.set(q.get('path') || '/');
    this.file.set(q.get('file'));
    this.tab.set((q.get('tab') as any) || 'files');

    if (this.tab() === 'files') {
      const tk = `${branch}|${this.path()}`;
      if (tk !== this.loaded.tree) { this.loaded.tree = tk; this.loadTree(); }
      const fk = `${branch}|${this.file()}`;
      if (this.file() && fk !== this.loaded.file) { this.loaded.file = fk; this.loadFile(); }
    } else if (this.tab() === 'commits' && this.loaded.commits !== branch) {
      this.loaded.commits = branch;
      this.loadCommits();
    }
  }

  go(change: { branch?: string; path?: string; file?: string | null; tab?: string }) {
    this.router.navigate([], { relativeTo: this.route, queryParamsHandling: 'merge', queryParams: change });
  }

  parent(p: string) { const i = p.lastIndexOf('/'); return i <= 0 ? '/' : p.slice(0, i); }

  private q(extra: Record<string, string>) {
    return '?' + new URLSearchParams({ branch: this.branch(), ...extra }).toString();
  }

  private loadTree() {
    this.treeLoading.set(true);
    this.readme.set(null);
    this.http.get<{ items: TreeItem[] }>(`${this.base}/tree${this.q({ path: this.path() })}`).subscribe({
      next: r => {
        this.tree.set(r.items);
        this.treeLoading.set(false);
        const readme = r.items.find(i => !i.isFolder && /^readme(\.md|\.txt)?$/i.test(i.name));
        if (readme) this.http.get<FileView>(`${this.base}/file${this.q({ path: readme.path })}`)
          .subscribe({ next: f => this.readme.set(f.binary ? null : f.content), error: () => {} });
      },
      error: e => { this.tree.set([]); this.treeLoading.set(false); this.error.set(apiError(e)); },
    });
  }

  private loadFile() {
    this.viewLoading.set(true);
    this.view.set(null);
    this.http.get<FileView>(`${this.base}/file${this.q({ path: this.file()! })}`).subscribe({
      next: f => { this.view.set(f); this.viewLoading.set(false); },
      error: e => { this.viewLoading.set(false); this.error.set(apiError(e)); },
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
      next: r => { this.scan.set(r.repos[0]?.branches.filter(b => b.exists) ?? []); this.scanLoading.set(false); },
      error: () => this.scanLoading.set(false),
    });
  }
}

function enc(s: string | null) { return encodeURIComponent(s ?? ''); }
