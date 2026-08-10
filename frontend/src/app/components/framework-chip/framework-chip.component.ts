import { Component, Input } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FrameworkCheck } from '../../models/repository.model';

@Component({
  selector: 'app-framework-chip',
  standalone: true,
  imports: [CommonModule],
  template: `
    <span class="chip status-{{ check.status }}"
      [title]="check.name + ' ' + check.currentVersion + (check.isUpToDate ? ' — À jour' : ' → ' + check.latestVersion)">
      <span class="type-tag type-{{ check.type }}">{{ typeLabel }}</span>
      <span class="ver">{{ check.currentVersion }}</span>
      @if (!check.isUpToDate && check.latestVersion && check.latestVersion !== '?') {
        <span class="arrow">→ {{ check.latestVersion }}</span>
      }
    </span>
  `,
  styles: [`
    .chip {
      display: inline-flex; align-items: center; gap: 5px;
      padding: 3px 8px; border-radius: 12px; font-size: 12px;
      border: 1px solid transparent;
    }
    .type-tag {
      font-size: 10px; font-weight: 800; padding: 1px 4px;
      border-radius: 3px; letter-spacing: 0.2px;
    }
    .type-angular { background: #dd0031; color: #fff; }
    .type-dotnet  { background: #512bd4; color: #fff; }
    .type-react   { background: #61dafb; color: #000; }
    .type-vue     { background: #42b883; color: #fff; }
    .ver { font-weight: 600; color: inherit; }
    .arrow { font-size: 11px; opacity: 0.7; }

    .status-up-to-date    { background: #f0fdf4; color: #15803d; border-color: #bbf7d0; }
    .status-outdated      { background: #fff7ed; color: #c2410c; border-color: #fed7aa; }
    .status-major-outdated{ background: #fef2f2; color: #b91c1c; border-color: #fecaca; }
    .status-unknown       { background: #f8fafc; color: #64748b; border-color: #e2e8f0; }
  `]
})
export class FrameworkChipComponent {
  @Input({ required: true }) check!: FrameworkCheck;

  get typeLabel(): string {
    const map: Record<string, string> = { angular: 'NG', dotnet: '.NET', react: 'RC', vue: 'VUE' };
    return map[this.check.type] ?? this.check.type.toUpperCase().slice(0, 4);
  }
}
