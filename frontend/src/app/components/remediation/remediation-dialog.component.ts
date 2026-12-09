import { Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { apiError } from '../../services/auth.service';
import { VulnerablePackage, cvssText, cvssClass } from '../../models/repository.model';

interface Preview {
  title: string; descriptionHtml: string; acceptanceHtml: string; priority: number; tags: string;
  project: string; types: string[]; defaultType: string | null; typesError: string | null; count: number;
  existing: { workItemId: number; url: string; type: string; branch: string; vulnKeys: string[]; createdBy: string; createdAt: string }[];
}

export function vulnKey(v: VulnerablePackage) { return `${v.ecosystem}|${v.name}|${v.installedVersion}|${v.id || v.title}`; }

/**
 * Création d'une US de remédiation : sélection des failles → aperçu détaillé → « Créer l'US dans DevOps ».
 * Si la création échoue (droits du PAT, process du projet…), chaque champ se copie pour une saisie manuelle.
 */
@Component({
  selector: 'app-remediation-dialog',
  standalone: true,
  imports: [DatePipe, FormsModule],
  template: `
    <div class="overlay" (click)="closed.emit()">
      <div class="dialog" (click)="$event.stopPropagation()">
        <header>
          <h2>US de remédiation — {{ repoName() }} <span class="muted">({{ branch() }})</span></h2>
          <button class="x" (click)="closed.emit()" title="Fermer">✕</button>
        </header>

        <div class="body">
          <section class="pick">
            <div class="pick-head">
              <b>Failles à traiter</b> <span class="muted">{{ selected().size }} / {{ vulns().length }}</span>
              <button class="link" (click)="selectWhere(null)">toutes</button>
              <button class="link" (click)="selectWhere(['critical', 'high'])">critiques + élevées</button>
              <button class="link" (click)="selectWhere([])">aucune</button>
            </div>
            <div class="pick-list">
              @for (v of sorted(); track key(v)) {
                <label [class.done]="covered().has(key(v))">
                  <input type="checkbox" [checked]="selected().has(key(v))" (change)="toggle(v)" />
                  <span class="sev" [class]="v.severity">{{ v.severity }}</span>
                  <span class="cvss" [class]="cvssClass(v.score)">{{ cvssText(v.score) }}</span>
                  <span class="pk">{{ v.name }}&#64;{{ v.installedVersion }}</span>
                  <span class="muted ttl">{{ v.aliases?.[0] || v.id }} — {{ v.title }}</span>
                  @if (covered().has(key(v))) { <span class="tag-done" title="Déjà dans une US créée depuis RePulse">US</span> }
                </label>
              }
            </div>
            <button class="btn" (click)="loadPreview()" [disabled]="!selected().size || loading()">{{ loading() ? 'Préparation…' : 'Mettre à jour l’aperçu' }}</button>
          </section>

          @if (error()) { <div class="msg err">{{ error() }}</div> }

          @if (preview(); as p) {
            @if (p.existing.length) {
              <div class="msg info">
                Déjà créées depuis RePulse pour ce dépôt :
                @for (e of p.existing; track e.workItemId) {
                  <a [href]="e.url" target="_blank" rel="noopener">{{ e.type }} #{{ e.workItemId }}</a>
                  <span class="muted">({{ e.branch }}, {{ e.vulnKeys.length }} faille(s), {{ e.createdAt | date:'dd/MM/yyyy' }})</span>
                }
              </div>
            }
            <section class="preview">
              <div class="row">
                <label class="lbl">Titre <button class="copy" (click)="copy('title')">{{ copied() === 'title' ? '✓ copié' : 'Copier' }}</button></label>
                <input class="title" [(ngModel)]="title" />
              </div>
              <div class="row two">
                <div>
                  <label class="lbl">Projet</label><div class="val">{{ p.project }}</div>
                </div>
                <div>
                  <label class="lbl">Type</label>
                  @if (p.types.length) {
                    <select [(ngModel)]="type">@for (t of p.types; track t) { <option [value]="t">{{ t }}</option> }</select>
                  } @else { <div class="val muted">indisponible</div> }
                </div>
                <div><label class="lbl">Priorité</label><div class="val">{{ p.priority }}</div></div>
                <div><label class="lbl">Tags <button class="copy" (click)="copy('tags')">{{ copied() === 'tags' ? '✓' : 'Copier' }}</button></label><div class="val">{{ p.tags }}</div></div>
              </div>
              <div class="row">
                <label class="lbl">Description <button class="copy" (click)="copy('description')">{{ copied() === 'description' ? '✓ copié' : 'Copier' }}</button></label>
                <div class="html" [innerHTML]="p.descriptionHtml"></div>
              </div>
              <div class="row">
                <label class="lbl">Critères d'acceptation <button class="copy" (click)="copy('acceptance')">{{ copied() === 'acceptance' ? '✓ copié' : 'Copier' }}</button></label>
                <div class="html" [innerHTML]="p.acceptanceHtml"></div>
              </div>
            </section>
          }
        </div>

        <footer>
          @if (preview()?.typesError) {
            <div class="msg warn">{{ preview()!.typesError }} — utilisez les boutons « Copier » pour créer l'US à la main.</div>
          }
          @if (created(); as c) {
            <div class="msg ok">
              @if (c.validateOnly) { Validation Azure DevOps OK : l'US peut être créée (rien n'a été enregistré). }
              @else { US créée : <a [href]="c.url" target="_blank" rel="noopener">{{ c.type }} #{{ c.workItemId }}</a> }
            </div>
          }
          @if (createError()) { <div class="msg err">{{ createError() }} — utilisez les boutons « Copier » pour créer l'US à la main.</div> }
          <span class="spacer"></span>
          <button class="btn" (click)="create(true)" [disabled]="!canCreate()" title="Contrôle par Azure DevOps sans rien créer">Vérifier</button>
          <button class="btn primary" (click)="create(false)" [disabled]="!canCreate()">{{ creating() ? 'Création…' : 'Créer l’US dans DevOps' }}</button>
        </footer>
      </div>
    </div>
  `,
  styles: [`
    .overlay { position: fixed; inset: 0; background: rgba(15, 23, 42, .55); z-index: 500; display: flex; align-items: center; justify-content: center; padding: 20px; }
    .dialog { background: white; border-radius: 14px; width: min(1100px, 100%); max-height: 94vh; display: flex; flex-direction: column; box-shadow: 0 25px 50px rgba(0,0,0,.35); }
    header { display: flex; align-items: center; padding: 14px 18px; border-bottom: 1px solid #e2e8f0; }
    header h2 { margin: 0; font-size: 16px; flex: 1; }
    .x { background: none; border: none; font-size: 16px; cursor: pointer; color: #64748b; }
    .body { overflow: auto; padding: 14px 18px; display: flex; flex-direction: column; gap: 12px; }
    footer { border-top: 1px solid #e2e8f0; padding: 12px 18px; display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    .spacer { flex: 1; }
    .pick-head { display: flex; gap: 10px; align-items: center; font-size: 13px; margin-bottom: 6px; }
    .pick-list { max-height: 190px; overflow: auto; border: 1px solid #e2e8f0; border-radius: 8px; padding: 4px; margin-bottom: 8px; }
    .pick-list label { display: flex; gap: 8px; align-items: center; font-size: 12px; padding: 3px 6px; cursor: pointer; border-radius: 6px; white-space: nowrap; }
    .pick-list label:hover { background: #f8fafc; }
    .pick-list label.done { opacity: .6; }
    .pk { font-weight: 700; } .ttl { overflow: hidden; text-overflow: ellipsis; }
    .tag-done { background: #dcfce7; color: #166534; font-size: 10px; font-weight: 700; padding: 1px 6px; border-radius: 6px; }
    .sev { color: white; font-size: 9px; font-weight: 700; padding: 1px 5px; border-radius: 5px; text-transform: uppercase; }
    .sev.critical { background: #be185d; } .sev.high { background: #dc2626; } .sev.moderate { background: #ea580c; } .sev.low { background: #ca8a04; }
    .cvss { display: inline-block; min-width: 28px; text-align: center; font-weight: 800; font-size: 10px; padding: 1px 4px; border-radius: 5px; }
    .cvss-crit { background: #fce7f3; color: #9d174d; } .cvss-high { background: #fee2e2; color: #b91c1c; }
    .cvss-mod { background: #ffedd5; color: #c2410c; } .cvss-low { background: #fef9c3; color: #854d0e; } .cvss-none { background: #f1f5f9; color: #94a3b8; }
    .preview { display: flex; flex-direction: column; gap: 10px; }
    .row.two { display: grid; grid-template-columns: 1fr 1fr 100px 1fr; gap: 12px; }
    .lbl { font-size: 11px; text-transform: uppercase; color: #64748b; font-weight: 700; display: flex; gap: 8px; align-items: center; margin-bottom: 3px; }
    .val { font-size: 13px; }
    .title { width: 100%; padding: 7px 10px; border: 1px solid #cbd5e1; border-radius: 8px; font-size: 14px; font-weight: 600; box-sizing: border-box; }
    select { padding: 5px 8px; border: 1px solid #cbd5e1; border-radius: 6px; }
    .html { border: 1px solid #e2e8f0; border-radius: 8px; padding: 10px 12px; font-size: 13px; max-height: 340px; overflow: auto; background: #fcfcfd; }
    .html ::ng-deep table { border-collapse: collapse; font-size: 12px; } .html ::ng-deep td, .html ::ng-deep th { border: 1px solid #e2e8f0; padding: 3px 6px; }
    .html ::ng-deep h3 { font-size: 13px; margin: 12px 0 4px; } .html ::ng-deep code { background: #f1f5f9; padding: 0 4px; border-radius: 4px; }
    .copy { background: #eef2ff; color: #4338ca; border: 1px solid #c7d2fe; border-radius: 6px; font-size: 10px; padding: 1px 8px; cursor: pointer; text-transform: none; }
    .btn { background: white; border: 1px solid #cbd5e1; border-radius: 8px; padding: 7px 14px; cursor: pointer; font-size: 13px; }
    .btn.primary { background: #4f46e5; color: white; border-color: #4f46e5; font-weight: 700; }
    .btn:disabled { opacity: .5; cursor: default; }
    .link { background: none; border: none; color: #4f46e5; cursor: pointer; font-size: 12px; text-decoration: underline; padding: 0; }
    .msg { padding: 8px 12px; border-radius: 8px; font-size: 13px; }
    .msg.err { background: #fee2e2; color: #b91c1c; } .msg.ok { background: #dcfce7; color: #166534; }
    .msg.warn { background: #fef3c7; color: #92400e; } .msg.info { background: #eef2ff; color: #3730a3; }
    .msg a { font-weight: 700; margin: 0 4px; }
    .muted { color: #94a3b8; }
  `]
})
export class RemediationDialogComponent implements OnInit {
  private http = inject(HttpClient);
  source = input.required<string>();
  project = input.required<string>();
  repoId = input.required<string>();
  repoName = input.required<string>();
  branch = input.required<string>();
  vulns = input.required<VulnerablePackage[]>();
  /** Failles pré-cochées (ex. celles d'un fichier) ; défaut : critiques + élevées, sinon toutes. */
  initial = input<string[] | null>(null);
  closed = output<void>();

  readonly cvssText = cvssText; readonly cvssClass = cvssClass;
  key = vulnKey;
  selected = signal<Set<string>>(new Set());
  preview = signal<Preview | null>(null);
  loading = signal(false);
  error = signal('');
  creating = signal(false);
  created = signal<{ workItemId: number; url: string; type: string; validateOnly: boolean } | null>(null);
  createError = signal('');
  copied = signal('');
  title = '';
  type = '';

  sorted = computed(() => [...this.vulns()].sort((a, b) => rank(a.severity) - rank(b.severity) || (b.score ?? -1) - (a.score ?? -1)));
  covered = computed(() => new Set((this.preview()?.existing ?? []).filter(e => e.branch === this.branch()).flatMap(e => e.vulnKeys)));
  canCreate = computed(() => !!this.preview() && !this.creating() && !!this.preview()!.types.length && this.selected().size > 0);

  ngOnInit() {
    const init = this.initial();
    const hi = this.vulns().filter(v => v.severity === 'critical' || v.severity === 'high');
    this.selected.set(new Set((init?.length ? this.vulns().filter(v => init.includes(vulnKey(v))) : hi.length ? hi : this.vulns()).map(vulnKey)));
    this.loadPreview();
  }

  toggle(v: VulnerablePackage) { const s = new Set(this.selected()); const k = vulnKey(v); s.has(k) ? s.delete(k) : s.add(k); this.selected.set(s); }
  selectWhere(sev: string[] | null) {
    this.selected.set(new Set(this.vulns().filter(v => sev === null || sev.includes(v.severity)).map(vulnKey)));
  }

  private body() {
    return { source: this.source(), project: this.project(), repoId: this.repoId(), branch: this.branch(), vulnKeys: [...this.selected()] };
  }

  loadPreview() {
    if (!this.selected().size) return;
    this.loading.set(true); this.error.set(''); this.created.set(null); this.createError.set('');
    this.http.post<Preview>('/api/remediation/preview', this.body()).subscribe({
      next: p => { this.preview.set(p); this.title = p.title; this.type = this.type && p.types.includes(this.type) ? this.type : (p.defaultType ?? p.types[0] ?? ''); this.loading.set(false); },
      error: e => { this.error.set(apiError(e)); this.loading.set(false); },
    });
  }

  create(validateOnly: boolean) {
    if (!validateOnly && !confirm(`Créer « ${this.title} » (${this.type}) dans le projet ${this.preview()!.project} ?`)) return;
    this.creating.set(true); this.createError.set(''); this.created.set(null);
    this.http.post<{ workItemId: number; url: string; type: string; validateOnly: boolean }>('/api/remediation',
      { ...this.body(), type: this.type, title: this.title, validateOnly }).subscribe({
      next: r => { this.created.set(r); this.creating.set(false); if (!validateOnly) this.loadExisting(); },
      error: e => { this.createError.set(apiError(e)); this.creating.set(false); },
    });
  }

  private loadExisting() {
    this.http.get<Preview['existing']>(`/api/remediation/${encodeURIComponent(this.repoId())}`).subscribe({
      next: ex => this.preview.update(p => p ? { ...p, existing: ex } : p),
    });
  }

  /** Copie riche (HTML collable dans Azure DevOps) + texte brut. */
  async copy(what: 'title' | 'tags' | 'description' | 'acceptance') {
    const p = this.preview(); if (!p) return;
    const html = what === 'description' ? p.descriptionHtml : what === 'acceptance' ? p.acceptanceHtml : null;
    const text = what === 'title' ? this.title : what === 'tags' ? p.tags : htmlToText(html!);
    try {
      if (html && 'ClipboardItem' in window) {
        await navigator.clipboard.write([new ClipboardItem({
          'text/html': new Blob([html], { type: 'text/html' }), 'text/plain': new Blob([text], { type: 'text/plain' }) })]);
      } else await navigator.clipboard.writeText(text);
    } catch {
      // Contexte non sécurisé (http) : repli par sélection
      const ta = document.createElement('textarea'); ta.value = text; document.body.appendChild(ta); ta.select();
      document.execCommand('copy'); ta.remove();
    }
    this.copied.set(what); setTimeout(() => this.copied() === what && this.copied.set(''), 2000);
  }
}

function rank(s: string) { return ({ critical: 0, high: 1, moderate: 2, low: 3 } as Record<string, number>)[s] ?? 4; }
function htmlToText(html: string) {
  const d = document.createElement('div');
  d.innerHTML = html.replace(/<\/(p|h3|li|tr)>/g, '$&\n').replace(/<br\s*\/?>/g, '\n');
  return (d.textContent ?? '').replace(/\n{3,}/g, '\n\n').trim();
}
