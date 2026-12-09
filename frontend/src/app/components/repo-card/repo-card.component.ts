import { Component, Input } from '@angular/core';
import { CommonModule } from '@angular/common';
import { RepoScanResult, repoLink } from '../../models/repository.model';
import { RouterLink } from '@angular/router';
import { BranchPanelComponent } from '../branch-panel/branch-panel.component';

const EMPTY_BRANCH = (name: string) => ({
  name, exists: false, frameworks: [],
  vulnerabilities: { total:0, critical:0, high:0, moderate:0, low:0, info:0, packages:[] },
  diagnostics: { totalFilesFound:0, packageJsonPath:null, csprojPaths:[], npmPackages:[], nugetPackages:[], errors:[] }
});

@Component({
  selector: 'app-repo-card',
  standalone: true,
  imports: [CommonModule, BranchPanelComponent, RouterLink],
  template: `
    <div class="card" [class.card-critical]="status === 'critical'" [class.card-warn]="status === 'warning'">
      <div class="card-head">
        <div class="card-title">
          <span class="status-dot dot-{{ status }}" [title]="statusLabel"></span>
          <a class="name" [routerLink]="link" title="Consulter le dépôt dans RePulse">{{ repo.name }}</a>
          @if (repo.project) {
            <span class="project-tag">{{ repo.project }}</span>
          }
          @if (repo.sourceLabel) {
            <span class="source-tag">{{ repo.sourceLabel }}</span>
          }
        </div>
        <span class="head-links">
          <a [routerLink]="link" class="ext-link" title="Consulter le dépôt dans RePulse">📂</a>
          <a [href]="repo.webUrl" target="_blank" rel="noopener" class="ext-link" title="Ouvrir dans Azure DevOps">↗</a>
        </span>
      </div>

      <div class="branches">
        @for (branch of orderedBranches; track branch.name) {
          <app-branch-panel [branch]="branch" />
        }
      </div>
    </div>
  `,
  styles: [`
    .card {
      background: white;
      border: 1px solid #e2e8f0;
      border-radius: 12px;
      padding: 14px 16px;
      box-shadow: 0 1px 3px rgba(0,0,0,0.05);
      transition: box-shadow 0.2s, border-color 0.2s;
    }
    .card:hover { box-shadow: 0 4px 12px rgba(0,0,0,0.08); }
    .card-critical { border-color: #fca5a5; }
    .card-warn     { border-color: #fde68a; }

    .card-head {
      display: flex; align-items: center; justify-content: space-between;
      margin-bottom: 12px;
    }
    .card-title { display: flex; align-items: center; gap: 8px; min-width: 0; }
    .status-dot {
      width: 9px; height: 9px; border-radius: 50%; flex-shrink: 0;
    }
    .dot-ok       { background: #22c55e; }
    .dot-warning  { background: #f59e0b; }
    .dot-critical { background: #ef4444; box-shadow: 0 0 0 3px #fee2e2; }
    .dot-unknown  { background: #cbd5e1; }
    .name {
      font-weight: 700; font-size: 14px; color: #1e293b;
      white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
    }
    a.name { text-decoration: none; }
    a.name:hover { color: #4f46e5; text-decoration: underline; }
    .head-links { display: flex; gap: 2px; flex-shrink: 0; }
    .project-tag {
      font-size: 11px; color: #94a3b8;
      background: #f1f5f9; padding: 2px 8px; border-radius: 8px;
      white-space: nowrap; flex-shrink: 0;
    }
    .source-tag {
      font-size: 10px; font-weight: 600; color: #6366f1;
      background: #eef2ff; padding: 2px 8px; border-radius: 8px;
      white-space: nowrap; flex-shrink: 0;
    }
    .ext-link {
      color: #94a3b8; font-size: 16px; text-decoration: none;
      flex-shrink: 0; padding: 2px 6px; border-radius: 4px;
      transition: color 0.15s;
    }
    .ext-link:hover { color: #6366f1; }

    .branches {
      display: grid;
      grid-template-columns: repeat(3, 1fr);
      gap: 8px;
    }
  `]
})
export class RepoCardComponent {
  @Input({ required: true }) repo!: RepoScanResult;

  get link() { return repoLink(this.repo); }

  /** develop, staging, puis master OU main (celle qui existe), puis les autres branches scannées (SCAN_BRANCHES). */
  get orderedBranches() {
    const find = (n: string) => this.repo.branches.find(b => b.name === n);
    const prod = find('main')?.exists && !find('master')?.exists ? 'main' : 'master';
    const names = ['develop', 'staging', prod];
    const extra = this.repo.branches.filter(b => b.exists && !names.includes(b.name) && b.name !== 'master' && b.name !== 'main');
    return [...names.map(n => find(n) ?? EMPTY_BRANCH(n)), ...extra];
  }

  get status(): 'ok' | 'warning' | 'critical' | 'unknown' {
    const branches = this.repo.branches.filter(b => b.exists);
    if (!branches.length) return 'unknown';
    if (branches.some(b => b.vulnerabilities?.critical > 0)) return 'critical';
    if (branches.some(b => b.vulnerabilities?.high > 0 || b.frameworks.some(f => f.status === 'major-outdated'))) return 'warning';
    return 'ok';
  }

  get statusLabel(): string {
    return { ok: 'Tout est en ordre', warning: 'Mises à jour recommandées', critical: 'Vulnérabilités critiques', unknown: 'Aucune branche active' }[this.status];
  }
}
