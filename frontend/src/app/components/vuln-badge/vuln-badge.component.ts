import { Component, Input } from '@angular/core';
import { CommonModule } from '@angular/common';
import { VulnerabilityReport, VulnerablePackage, cvssText, cvssClass } from '../../models/repository.model';

@Component({
  selector: 'app-vuln-badge',
  standalone: true,
  imports: [CommonModule],
  template: `
    @if (report.total === 0 && !fixedCount()) {
      <span class="badge safe" title="Aucune vulnérabilité">✓ Sécurisé</span>
    } @else {
      <div class="vuln-wrap">
        <span class="vulns" (click)="toggle()" title="Cliquer pour voir le détail" style="cursor:pointer">
          @if (report.critical > 0) { <span class="badge critical">C {{ report.critical }}</span> }
          @if (report.high > 0)     { <span class="badge high">H {{ report.high }}</span> }
          @if (report.moderate > 0) { <span class="badge moderate">M {{ report.moderate }}</span> }
          @if (report.low > 0)      { <span class="badge low">L {{ report.low }}</span> }
          @if (report.total === 0)  { <span class="badge safe">✓ Sécurisé</span> }
          @if (fixedCount())        { <span class="badge internal" title="Failles neutralisées par un paquet corrigé en interne (hors compteurs)">🛡 {{ fixedCount() }} corrigée(s) en interne</span> }
          <span class="expand-icon">{{ open ? '▲' : '▼' }}</span>
        </span>

        @if (open) {
          <div class="detail-panel">
            <table>
              <thead>
                <tr>
                  <th>Sévérité</th>
                  <th title="Score CVSS de base (0-10)">Score</th>
                  <th>Package</th>
                  <th>Version</th>
                  <th>Correction</th>
                  <th>Titre</th>
                </tr>
              </thead>
              <tbody>
                @for (pkg of report.packages; track $index) {
                  <tr>
                    <td><span class="badge" [class]="pkg.severity">{{ severityLabel(pkg.severity) }}</span></td>
                    <td><span class="cvss" [class]="cvssClass(pkg.score)" [title]="pkg.cvssVector || 'Score CVSS inconnu'">{{ cvssText(pkg.score) }}</span></td>
                    <td class="pkg-name">
                      {{ pkg.name }}
                      @if (pkg.ecosystem) { <span class="tag eco">{{ pkg.ecosystem }}</span> }
                      @if (pkg.direct === false) { <span class="tag trans" title="Dépendance indirecte">transitive</span> }
                      @if (pkg.internalFix === 'check') { <span class="tag check" [title]="'Correctif interne antérieur à cet avis — ' + (pkg.internalFixNote || '')">à vérifier</span> }
                    </td>
                    <td class="mono">{{ pkg.installedVersion }}</td>
                    <td class="mono fix">{{ pkg.fixedIn || '—' }}</td>
                    <td class="title-cell">
                      @if (cve(pkg); as id) { <span class="tag cve">{{ id }}</span> }
                      @if (pkg.url) {
                        <a [href]="pkg.url" target="_blank" rel="noopener">{{ pkg.title }}</a>
                      } @else {
                        {{ pkg.title }}
                      }
                    </td>
                  </tr>
                }
                @if (fixedCount()) {
                  <tr class="sep"><td colspan="6">🛡 Corrigées en interne — même paquet, même version, servi par le flux privé (hors compteurs)</td></tr>
                  @for (pkg of report.internallyFixed; track $index) {
                    <tr class="fixed-row">
                      <td><span class="badge" [class]="pkg.severity">{{ severityLabel(pkg.severity) }}</span></td>
                      <td><span class="cvss" [class]="cvssClass(pkg.score)">{{ cvssText(pkg.score) }}</span></td>
                      <td class="pkg-name">{{ pkg.name }} <span class="tag internal-tag">interne</span></td>
                      <td class="mono">{{ pkg.installedVersion }}</td>
                      <td class="note" colspan="2">
                        @if (cve(pkg); as id) { <span class="tag cve">{{ id }}</span> }
                        <a [href]="pkg.url" target="_blank" rel="noopener">{{ pkg.title }}</a>
                        <div class="muted-note">{{ pkg.internalFixNote }}</div>
                      </td>
                    </tr>
                  }
                }
              </tbody>
            </table>
          </div>
        }
      </div>
    }
  `,
  styles: [`
    .cvss { display: inline-block; min-width: 30px; text-align: center; font-weight: 800; font-size: 11px; padding: 1px 5px; border-radius: 6px; font-family: ui-monospace, Consolas, monospace; }
    .cvss-crit { background: #fce7f3; color: #9d174d; } .cvss-high { background: #fee2e2; color: #b91c1c; }
    .cvss-mod { background: #ffedd5; color: #c2410c; } .cvss-low { background: #fef9c3; color: #854d0e; } .cvss-none { background: #f1f5f9; color: #94a3b8; }

    .vuln-wrap { display: flex; flex-direction: column; gap: 6px; }
    .vulns { display: flex; gap: 3px; flex-wrap: wrap; align-items: center; }
    .expand-icon { font-size: 9px; color: #94a3b8; margin-left: 2px; }

    .badge {
      display: inline-flex; align-items: center; gap: 3px;
      padding: 2px 7px; border-radius: 10px;
      font-size: 11px; font-weight: 700; white-space: nowrap;
    }
    .safe     { background: #dcfce7; color: #15803d; }
    .critical { background: #fce7f3; color: #be185d; }
    .high     { background: #fee2e2; color: #b91c1c; }
    .moderate { background: #ffedd5; color: #c2410c; }
    .low      { background: #fef9c3; color: #a16207; }
    .info     { background: #e0f2fe; color: #0369a1; }
    .internal { background: #e0e7ff; color: #3730a3; }
    .check { background: #fef3c7; color: #92400e; }
    .internal-tag { background: #e0e7ff; color: #3730a3; }
    .sep td { background: #eef2ff; color: #3730a3; font-weight: 700; font-size: 10px; }
    .fixed-row td { opacity: .75; }
    .muted-note { color: #64748b; font-size: 10px; margin-top: 2px; }

    .detail-panel {
      background: #fff;
      border: 1px solid #e2e8f0;
      border-radius: 8px;
      overflow-x: auto;
      font-size: 11px;
    }

    table { border-collapse: collapse; width: 100%; }
    thead tr { background: #f1f5f9; }
    th, td { padding: 5px 10px; text-align: left; border-bottom: 1px solid #f1f5f9; }
    th { font-weight: 700; color: #475569; font-size: 10px; text-transform: uppercase; letter-spacing: .04em; }
    td { color: #334155; }
    tr:last-child td { border-bottom: none; }
    tr:hover td { background: #f8fafc; }

    .pkg-name { font-weight: 600; }
    .tag { display: inline-block; white-space: nowrap; margin-left: 4px; padding: 0 5px; border-radius: 6px; font-size: 9px; font-weight: 600; }
    .eco { background: #e0e7ff; color: #4338ca; }
    .trans { background: #f1f5f9; color: #64748b; }
    .cve { background: #f1f5f9; color: #334155; margin: 0 4px 0 0; font-family: monospace; }
    .mono { font-family: monospace; font-size: 11px; }
    .fix { color: #16a34a; }
    .title-cell { max-width: 280px; }
    a { color: #2563eb; text-decoration: none; }
    a:hover { text-decoration: underline; }
  `]
})
export class VulnBadgeComponent {
  readonly cvssText = cvssText;
  readonly cvssClass = cvssClass;
  @Input({ required: true }) report!: VulnerabilityReport;
  open = false;

  toggle() { this.open = !this.open; }
  fixedCount() { return this.report.internallyFixed?.length ?? 0; }

  cve(pkg: VulnerablePackage): string | null {
    return pkg.aliases?.find(a => a.startsWith('CVE-')) ?? pkg.aliases?.[0] ?? null;
  }

  severityLabel(s: string): string {
    return ({ critical: 'C', high: 'H', moderate: 'M', low: 'L', info: 'I' } as Record<string, string>)[s] ?? s;
  }
}
