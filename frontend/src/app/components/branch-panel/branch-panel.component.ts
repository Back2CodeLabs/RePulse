import { Component, Input } from '@angular/core';
import { CommonModule, DatePipe } from '@angular/common';
import { BranchScanResult } from '../../models/repository.model';
import { VulnBadgeComponent } from '../vuln-badge/vuln-badge.component';
import { FrameworkChipComponent } from '../framework-chip/framework-chip.component';

@Component({
  selector: 'app-branch-panel',
  standalone: true,
  imports: [CommonModule, DatePipe, VulnBadgeComponent, FrameworkChipComponent],
  template: `
    <div class="panel" [class.absent]="!branch.exists">
      <div class="panel-head">
        <span class="branch-icon">{{ branchIcon }}</span>
        <span class="branch-name">{{ branch.name }}</span>
        <span class="tag" [class.tag-ok]="branch.exists" [class.tag-absent]="!branch.exists">
          {{ branch.exists ? 'Actif' : 'Absent' }}
        </span>
      </div>

      @if (branch.exists) {
        <div class="panel-body">
          @if (branch.lastCommitDate) {
            <div class="commit" [title]="branch.lastCommitMessage || ''">
              <code class="hash">{{ branch.lastCommitId }}</code>
              <span class="date">{{ branch.lastCommitDate | date:'dd/MM/yy HH:mm' }}</span>
            </div>
          }

          @if (branch.frameworks.length > 0) {
            <div class="chips">
              @for (fw of branch.frameworks; track fw.name + fw.currentVersion) {
                <app-framework-chip [check]="fw" />
              }
            </div>
          }

          <app-vuln-badge [report]="branch.vulnerabilities" />

          @if (branch.diagnostics) {
            <div class="debug-toggle" (click)="debugOpen = !debugOpen">
              🔍 Debug {{ debugOpen ? '▲' : '▼' }}
              @if (branch.diagnostics.errors.length > 0) {
                <span class="err-count">{{ branch.diagnostics.errors.length }} erreur(s)</span>
              }
            </div>
            @if (debugOpen) {
              <div class="debug-panel">
                <div class="debug-row"><span class="dk">Fichiers trouvés</span><span class="dv">{{ branch.diagnostics.totalFilesFound }}</span></div>
                <div class="debug-row"><span class="dk">package.json</span><span class="dv mono">{{ branch.diagnostics.packageJsonPath || '— non trouvé' }}</span></div>
                <div class="debug-row"><span class="dk">.csproj(s)</span>
                  <span class="dv">
                    @if (branch.diagnostics.csprojPaths.length === 0) { <em>aucun</em> }
                    @for (p of branch.diagnostics.csprojPaths; track p) { <div class="mono">{{ p }}</div> }
                  </span>
                </div>
                @if (branch.diagnostics.npmPackages.length > 0) {
                  <div class="debug-row col">
                    <span class="dk">npm ({{ branch.diagnostics.npmPackages.length }})</span>
                    <div class="pkg-list">
                      @for (p of branch.diagnostics.npmPackages; track p) { <span class="pkg-tag">{{ p }}</span> }
                    </div>
                  </div>
                }
                @if (branch.diagnostics.nugetPackages.length > 0) {
                  <div class="debug-row col">
                    <span class="dk">nuget ({{ branch.diagnostics.nugetPackages.length }})</span>
                    <div class="pkg-list">
                      @for (p of branch.diagnostics.nugetPackages; track p) { <span class="pkg-tag nuget">{{ p }}</span> }
                    </div>
                  </div>
                }
                @if (branch.diagnostics.errors.length > 0) {
                  <div class="debug-row col">
                    <span class="dk err">Erreurs</span>
                    @for (e of branch.diagnostics.errors; track e) { <div class="err-msg">⚠ {{ e }}</div> }
                  </div>
                }
              </div>
            }
          }
        </div>
      } @else {
        <p class="absent-msg">Branch introuvable</p>
      }
    </div>
  `,
  styles: [`
    .panel {
      background: #f8fafc;
      border: 1px solid #e2e8f0;
      border-radius: 10px;
      padding: 10px 12px;
      display: flex; flex-direction: column; gap: 8px;
    }
    .panel.absent { opacity: 0.45; }

    .panel-head {
      display: flex; align-items: center; gap: 6px;
    }
    .branch-icon { font-size: 14px; }
    .branch-name { font-weight: 700; font-size: 13px; color: #334155; flex: 1; }
    .tag {
      font-size: 11px; font-weight: 600;
      padding: 1px 8px; border-radius: 10px;
    }
    .tag-ok     { background: #dcfce7; color: #15803d; }
    .tag-absent { background: #fee2e2; color: #b91c1c; }

    .panel-body { display: flex; flex-direction: column; gap: 6px; }

    .commit {
      display: flex; align-items: center; gap: 6px;
      font-size: 11px; color: #64748b;
    }
    .hash {
      background: #e2e8f0; color: #475569;
      padding: 1px 6px; border-radius: 4px; font-size: 11px;
    }
    .date { opacity: 0.8; }

    .chips { display: flex; gap: 4px; flex-wrap: wrap; }
    .absent-msg { margin: 4px 0 0; font-size: 12px; color: #94a3b8; font-style: italic; }

    .debug-toggle {
      display: inline-flex; align-items: center; gap: 6px;
      font-size: 11px; color: #64748b; cursor: pointer;
      padding: 2px 4px; border-radius: 4px;
      user-select: none;
    }
    .debug-toggle:hover { background: #f1f5f9; }
    .err-count { background: #fee2e2; color: #b91c1c; padding: 1px 6px; border-radius: 8px; font-weight: 700; }

    .debug-panel {
      background: #0f172a; color: #94a3b8;
      border-radius: 8px; padding: 10px 12px;
      font-size: 11px; display: flex; flex-direction: column; gap: 6px;
    }
    .debug-row { display: flex; gap: 8px; align-items: flex-start; }
    .debug-row.col { flex-direction: column; gap: 4px; }
    .dk { color: #475569; font-weight: 600; min-width: 100px; flex-shrink: 0; }
    .dv { color: #cbd5e1; }
    .mono { font-family: monospace; font-size: 10px; color: #7dd3fc; }
    .pkg-list { display: flex; flex-wrap: wrap; gap: 3px; }
    .pkg-tag { background: #1e3a5f; color: #7dd3fc; padding: 1px 6px; border-radius: 4px; font-family: monospace; font-size: 10px; }
    .pkg-tag.nuget { background: #1e3a2f; color: #6ee7b7; }
    .err { color: #f87171; }
    .err-msg { color: #fca5a5; font-family: monospace; font-size: 10px; }
  `]
})
export class BranchPanelComponent {
  @Input({ required: true }) branch!: BranchScanResult;
  debugOpen = false;

  get branchIcon(): string {
    return ({ master: '🔒', staging: '🧪', develop: '⚙️' } as Record<string,string>)[this.branch.name] ?? '🌿';
  }
}
