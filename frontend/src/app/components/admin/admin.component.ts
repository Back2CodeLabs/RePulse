import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { groupBySource } from '../../models/repository.model';
import { RepositoryService } from '../../services/repository.service';

interface AdminRepo { id: string; name: string; project: string; source: string; active: boolean; lastCommit: string | null; }
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { NavComponent } from '../nav/nav.component';
import { AuthService, apiError } from '../../services/auth.service';

interface AdminUser { email: string; role: 'admin' | 'user'; origin: 'env' | 'domain' | 'store'; createdAt?: string | null; lastLogin?: string | null; }
interface AdminConfig {
  mailTransport: string; mailConfigured: boolean; mailFrom: string; allowedDomains: string[];
  alertRecipients: string[]; scheduleHours: number; vulnerabilityProvider: string;
}

@Component({
  selector: 'app-admin',
  standalone: true,
  imports: [DatePipe, FormsModule, NavComponent],
  template: `
    <div class="layout">
      <app-nav />

      <main class="content">
        <section class="card">
          <h2>Utilisateurs</h2>
          <form class="add" (ngSubmit)="save()">
            <input type="email" name="email" [(ngModel)]="newEmail" placeholder="prenom.nom@entreprise.fr" required />
            <select name="role" [(ngModel)]="newRole">
              <option value="user">Utilisateur</option>
              <option value="admin">Administrateur</option>
            </select>
            <button class="primary" type="submit" [disabled]="!newEmail.trim()">Ajouter / modifier</button>
          </form>
          @if (usersError()) { <div class="msg err">{{ usersError() }}</div> }
          <table>
            <thead><tr><th>E-mail</th><th>Rôle</th><th>Origine</th><th>Créé</th><th>Dernière connexion</th><th></th></tr></thead>
            <tbody>
              @for (u of users(); track u.email) {
                <tr>
                  <td class="strong">{{ u.email }}</td>
                  <td>
                    @if (u.origin === 'env') { {{ roleLabel(u.role) }} }
                    @else {
                      <select [ngModel]="u.role" (ngModelChange)="setRole(u, $event)">
                        <option value="user">Utilisateur</option>
                        <option value="admin">Administrateur</option>
                      </select>
                    }
                  </td>
                  <td><span class="tag">{{ originLabel(u.origin) }}</span></td>
                  <td>{{ u.createdAt ? (u.createdAt | date:'dd/MM/yyyy') : '—' }}</td>
                  <td>{{ u.lastLogin ? (u.lastLogin | date:'dd/MM/yyyy HH:mm') : '—' }}</td>
                  <td>
                    <button class="danger" (click)="remove(u)" [disabled]="u.origin === 'env'"
                            [title]="u.origin === 'env' ? 'Défini par configuration (ADMIN_EMAILS)' : 'Supprimer'">Supprimer</button>
                  </td>
                </tr>
              } @empty {
                <tr><td colspan="6" class="muted">Aucun utilisateur.</td></tr>
              }
            </tbody>
          </table>
        </section>

        <section class="card">
          <h2>Paquets corrigés en interne</h2>
          <p class="muted">Dépôt(s) contenant vos versions corrigées des paquets NuGet (ex. un dépôt organisé en <code>/Paquet/version/</code>), servies par votre flux privé sous le même nom et la même version.
            Dans les autres dépôts, une faille sur un paquet / une version de cet inventaire passe en « corrigé en interne » (hors compteurs) si l'avis est antérieur au correctif, sinon « à vérifier ».</p>
          @if (fixError()) { <div class="msg err">{{ fixError() }}</div> }
          <div class="actions">
            <select [(ngModel)]="fixPick">
              <option value="">— ajouter un dépôt —</option>
              @for (r of repos(); track r.id) { <option [value]="r.source + '\u0001' + r.id">{{ r.source }} · {{ r.project }} / {{ r.name }}</option> }
            </select>
            <button (click)="addFixRepo()" [disabled]="!fixPick">Ajouter</button>
            <button (click)="loadFixes(true)">Relire l'inventaire</button>
          </div>
          @for (f of fixRepos(); track f.repoId) {
            <div class="fix-repo">📦 <b>{{ repoLabel(f.repoId) }}</b> <span class="muted small">{{ f.source }}</span>
              <button class="danger" (click)="removeFixRepo(f.repoId)">Retirer</button></div>
          }
          @if (fixPackages().length) {
            <table class="fix-table">
              <thead><tr><th>Paquet</th><th>Version</th><th>Correctif du</th><th>Emplacement</th><th>Déduit de</th></tr></thead>
              <tbody>
                @for (p of fixPackages(); track p.name + p.version) {
                  <tr><td class="strong">{{ p.name }}</td><td><code>{{ p.version }}</code></td>
                    <td>{{ p.patchedAt ? (p.patchedAt | date:'dd/MM/yyyy') : '—' }}</td><td class="muted small">{{ p.repoName }}{{ p.path }}</td><td class="muted small">{{ p.origin }}</td></tr>
                }
              </tbody>
            </table>
          } @else if (fixRepos().length) { <p class="muted">Aucun paquet trouvé dans l'arborescence (attendu : /Paquet/version/… ou fichiers .nupkg).</p> }
        </section>

        <section class="card">
          <h2>Dépôts actifs</h2>
          <p class="muted">Les dépôts décochés sont retirés de tous les écrans (tableau de bord, dépôts, historique, sélection) et ne sont plus scannés.
            Dernier commit d'après le dernier scan complet.</p>
          @if (reposError()) { <div class="msg err">{{ reposError() }}</div> }
          @if (repos().length) {
            <div class="actions">
              <input type="text" [(ngModel)]="repoSearch" placeholder="Filtrer…" />
              <button (click)="setAll(true)">Tout activer</button>
              <button (click)="deactivateStale(12)" title="Décoche les dépôts dont le dernier commit (toutes branches scannées) date de plus de 12 mois, ou inconnu">Désactiver sans commit depuis 12 mois</button>
              <span class="muted">{{ activeCount() }} actif(s) / {{ repos().length }}</span>
              <button class="primary" (click)="saveRepos()" [disabled]="!dirty() || reposBusy()">{{ reposBusy() ? 'Enregistrement…' : 'Enregistrer' }}</button>
            </div>
            @if (reposMsg()) { <div class="msg ok">{{ reposMsg() }}</div> }
            <div class="repo-groups">
              @for (g of repoGroups(); track g.source) {
                <div class="repo-group">
                  <div class="rg-head"><b>{{ g.source }}</b> <span class="muted">{{ countActive(g.items) }} / {{ g.items.length }}</span></div>
                  @for (r of g.items; track r.id) {
                    <label class="repo-row" [class.off]="!r.active">
                      <input type="checkbox" [checked]="r.active" (change)="toggleRepo(r)" />
                      <span class="rn">{{ r.name }}</span>
                      <span class="muted small">{{ r.project }}</span>
                      <span class="lc" [class.stale]="isStale(r, 12)">{{ r.lastCommit ? (r.lastCommit | date:'dd/MM/yyyy') : 'commit inconnu' }}</span>
                    </label>
                  }
                </div>
              }
            </div>
          } @else if (!reposError()) { <p class="muted">Chargement…</p> }
        </section>

        <section class="card">
          <h2>Clés d'API (agents)</h2>
          <p class="muted">Une clé permet à un agent de lire les résultats et de demander l'analyse d'un dépôt (API <code>/api/agent</code>, serveur MCP <code>/api/mcp</code>) — jamais d'administration ni de création d'US.
            Documentation : <a href="/api/swagger" target="_blank" rel="noopener">Swagger</a>.</p>
          <div class="actions">
            <input type="text" [(ngModel)]="keyName" placeholder="Nom (ex. agent sécurité)" />
            <button class="primary" (click)="createKey()" [disabled]="!keyName.trim()">Créer une clé</button>
          </div>
          @if (newKey(); as k) {
            <div class="msg ok newkey">
              Clé « {{ k.name }} » créée — copiez-la maintenant, elle ne sera plus affichée :
              <code>{{ k.key }}</code> <button (click)="copyKey(k.key)">{{ keyCopied() ? '✓ copiée' : 'Copier' }}</button>
              <pre>curl -X POST {{ origin }}/api/agent/scan -H "Authorization: Bearer {{ k.key }}" -H "Content-Type: application/json" -d '{{ '{' }}"url":"https://…/projet/_git/depot"{{ '}' }}'</pre>
              <pre>MCP (Claude Code) : claude mcp add --transport http repulse {{ origin }}/api/mcp --header "Authorization: Bearer {{ k.key }}"</pre>
            </div>
          }
          @if (keysError()) { <div class="msg err">{{ keysError() }}</div> }
          <table>
            <thead><tr><th>Nom</th><th>Préfixe</th><th>Créée par</th><th>Créée le</th><th>Dernière utilisation</th><th></th></tr></thead>
            <tbody>
              @for (k of keys(); track k.id) {
                <tr>
                  <td class="strong">{{ k.name }}</td><td><code>{{ k.prefix }}…</code></td><td>{{ k.createdBy }}</td>
                  <td>{{ k.createdAt | date:'dd/MM/yyyy' }}</td><td>{{ k.lastUsedAt ? (k.lastUsedAt | date:'dd/MM/yyyy HH:mm') : 'jamais' }}</td>
                  <td><button class="danger" (click)="revokeKey(k)">Révoquer</button></td>
                </tr>
              } @empty { <tr><td colspan="6" class="muted">Aucune clé.</td></tr> }
            </tbody>
          </table>
        </section>

        <section class="card">
          <h2>Configuration</h2>
          @if (config(); as c) {
            <dl>
              <dt>Envoi des e-mails</dt>
              <dd>{{ c.mailTransport }} — <span [class.ok]="c.mailConfigured" [class.ko]="!c.mailConfigured">{{ c.mailConfigured ? 'configuré' : 'non configuré' }}</span>
                @if (c.mailFrom) { ({{ c.mailFrom }}) }</dd>
              <dt>Domaines autorisés</dt><dd>{{ c.allowedDomains.length ? c.allowedDomains.join(', ') : '—' }}</dd>
              <dt>Destinataires des alertes</dt><dd>{{ c.alertRecipients.length ? c.alertRecipients.join(', ') : '—' }}</dd>
              <dt>Scan planifié</dt><dd>{{ c.scheduleHours > 0 ? 'toutes les ' + c.scheduleHours + ' h' : 'désactivé' }}</dd>
              <dt>Base de vulnérabilités</dt><dd>{{ c.vulnerabilityProvider }}</dd>
            </dl>
          } @else if (configError()) { <div class="msg err">{{ configError() }}</div> }

          <div class="actions">
            <input type="email" name="testTo" [(ngModel)]="testTo" placeholder="destinataire" />
            <button (click)="testMail()" [disabled]="mailBusy() || !testTo.trim()">{{ mailBusy() ? 'Envoi…' : 'Envoyer un e-mail de test' }}</button>
          </div>
          @if (mailMsg()) { <div class="msg" [class.ok]="mailOk()" [class.err]="!mailOk()">{{ mailMsg() }}</div> }

          <div class="actions">
            <button class="primary" (click)="scan()" [disabled]="scanBusy()">Lancer un scan complet maintenant</button>
          </div>
          @if (scanMsg()) { <div class="msg" [class.ok]="scanOk()" [class.err]="!scanOk()">{{ scanMsg() }}</div> }
        </section>
      </main>
    </div>
  `,
  styles: [`
    .layout { min-height: 100vh; background: #f1f5f9; }
    .repo-groups { display: grid; grid-template-columns: repeat(auto-fill, minmax(380px, 1fr)); gap: 12px; margin-top: 8px; }
    .repo-group { border: 1px solid #e2e8f0; border-radius: 8px; padding: 6px 8px; max-height: 420px; overflow: auto; }
    .rg-head { position: sticky; top: 0; background: white; padding: 4px 4px 6px; border-bottom: 1px solid #f1f5f9; color: #4f46e5; }
    .repo-row { display: flex; align-items: center; gap: 8px; padding: 4px; font-size: 13px; cursor: pointer; border-radius: 6px; }
    .repo-row:hover { background: #f8fafc; }
    .repo-row.off .rn { color: #94a3b8; text-decoration: line-through; }
    .repo-row input[type=checkbox] { flex: 0 0 auto; width: 16px; height: 16px; min-width: 0; padding: 0; margin: 0; accent-color: #6366f1; }
    .rn { font-weight: 600; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .repo-row .small { flex-shrink: 0; }
    .lc { margin-left: auto; font-size: 11px; color: #64748b; white-space: nowrap; }
    .lc.stale { color: #b45309; }
    .small { font-size: 11px; }
    .fix-repo { display: flex; gap: 8px; align-items: center; margin: 6px 0; font-size: 13px; }
    .fix-table { margin-top: 8px; font-size: 12px; }
    select { padding: 6px 8px; border: 1px solid #cbd5e1; border-radius: 8px; max-width: 520px; }
    .newkey code { background: white; padding: 2px 6px; border-radius: 4px; font-size: 12px; user-select: all; }
    .newkey pre { white-space: pre-wrap; word-break: break-all; font-size: 11px; background: white; padding: 6px 8px; border-radius: 6px; margin: 6px 0 0; }
    .header { background: #0f172a; height: 56px; padding: 0 24px; display: flex; align-items: center; gap: 14px; }
    .brand { font-size: 20px; font-weight: 800; text-decoration: none; }
    .logo-re { color: #818cf8; } .logo-pulse { color: white; }
    .title { color: #64748b; font-size: 13px; flex: 1; }
    .back { color: #94a3b8; font-size: 13px; text-decoration: none; }
    .back:hover { color: #818cf8; }
    .content { padding: 20px 24px; display: flex; flex-direction: column; gap: 16px; max-width: 1100px; }
    .card { background: white; border: 1px solid #e2e8f0; border-radius: 10px; padding: 16px 20px; }
    h2 { font-size: 15px; margin: 0 0 12px; color: #1e293b; }
    .add, .actions { display: flex; gap: 8px; margin: 10px 0; flex-wrap: wrap; }
    input, select { padding: 7px 10px; border: 1px solid #e2e8f0; border-radius: 8px; font-size: 13px; }
    input { min-width: 260px; }
    button { padding: 7px 14px; border-radius: 8px; border: 1px solid #e2e8f0; background: white; color: #475569; font-size: 13px; cursor: pointer; }
    button:disabled { opacity: .5; cursor: default; }
    .primary { background: #6366f1; border-color: #6366f1; color: white; font-weight: 600; }
    .danger:hover:not(:disabled) { border-color: #dc2626; color: #dc2626; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 7px 10px; text-align: left; border-bottom: 1px solid #f1f5f9; }
    th { font-size: 10px; text-transform: uppercase; color: #475569; background: #f8fafc; }
    .strong { font-weight: 600; }
    .muted { color: #94a3b8; }
    .tag { background: #e0e7ff; color: #4338ca; padding: 2px 8px; border-radius: 10px; font-size: 11px; }
    dl { display: grid; grid-template-columns: 220px 1fr; gap: 6px 12px; font-size: 13px; margin: 0 0 8px; }
    dt { color: #64748b; } dd { margin: 0; color: #1e293b; }
    .ok { color: #15803d; } .ko { color: #b91c1c; }
    .msg { padding: 8px 12px; border-radius: 8px; font-size: 13px; white-space: pre-wrap; }
    .msg.ok { background: #dcfce7; } .msg.err { background: #fee2e2; color: #b91c1c; }
  `]
})
export class AdminComponent implements OnInit {
  private http = inject(HttpClient);
  private auth = inject(AuthService);
  private repoService = inject(RepositoryService);

  users = signal<AdminUser[]>([]);
  usersError = signal('');
  config = signal<AdminConfig | null>(null);
  configError = signal('');
  newEmail = '';
  newRole: 'user' | 'admin' = 'user';
  testTo = this.auth.user()?.email ?? '';
  mailBusy = signal(false); mailMsg = signal(''); mailOk = signal(false);
  scanBusy = signal(false); scanMsg = signal(''); scanOk = signal(false);

  ngOnInit() {
    this.loadUsers();
    this.loadRepos();
    this.loadKeys();
    this.loadFixes();
    this.http.get<AdminConfig>('/api/admin/config').subscribe({
      next: c => this.config.set(c),
      error: e => this.configError.set(apiError(e))
    });
  }

  loadUsers() {
    this.http.get<AdminUser[]>('/api/admin/users').subscribe({
      next: u => { this.users.set(u); this.usersError.set(''); },
      error: e => this.usersError.set(apiError(e))
    });
  }

  save() { this.upsert(this.newEmail.trim().toLowerCase(), this.newRole, () => { this.newEmail = ''; this.newRole = 'user'; }); }

  setRole(u: AdminUser, role: 'user' | 'admin') { this.upsert(u.email, role); }

  private upsert(email: string, role: 'user' | 'admin', done?: () => void) {
    this.http.put('/api/admin/users', { email, role }).subscribe({
      next: () => { done?.(); this.loadUsers(); },
      error: e => { this.usersError.set(apiError(e)); this.loadUsers(); }
    });
  }

  remove(u: AdminUser) {
    if (u.origin === 'env' || !confirm(`Supprimer l'accès de ${u.email} ?`)) return;
    this.http.delete(`/api/admin/users/${encodeURIComponent(u.email)}`).subscribe({
      next: () => this.loadUsers(),
      error: e => this.usersError.set(apiError(e))
    });
  }

  testMail() {
    this.mailBusy.set(true); this.mailMsg.set('');
    this.http.post<{ ok: boolean; via?: string }>('/api/admin/test-mail', { to: this.testTo.trim() }).subscribe({
      next: r => { this.mailBusy.set(false); this.mailOk.set(true); this.mailMsg.set(`E-mail de test envoyé${r.via ? ' (via ' + r.via + ')' : ''}.`); },
      error: e => { this.mailBusy.set(false); this.mailOk.set(false); this.mailMsg.set(apiError(e)); }
    });
  }

  scan() {
    this.scanBusy.set(true); this.scanMsg.set('');
    this.http.post('/api/admin/scan', null).subscribe({
      next: () => { this.scanBusy.set(false); this.scanOk.set(true); this.scanMsg.set('Scan complet lancé en arrière-plan : le résultat apparaîtra dans l’historique.'); },
      error: e => { this.scanBusy.set(false); this.scanOk.set(false); this.scanMsg.set(apiError(e)); }
    });
  }

  // ----- Clés d'API
  keys = signal<{ id: string; name: string; prefix: string; createdBy: string; createdAt: string; lastUsedAt: string | null }[]>([]);
  keysError = signal('');
  newKey = signal<{ name: string; key: string } | null>(null);
  keyCopied = signal(false);
  keyName = '';
  readonly origin = location.origin;
  loadKeys() { this.http.get<any[]>('/api/admin/api-keys').subscribe({ next: k => this.keys.set(k), error: e => this.keysError.set(apiError(e)) }); }
  createKey() {
    this.http.post<{ name: string; key: string }>('/api/admin/api-keys', { name: this.keyName.trim() }).subscribe({
      next: k => { this.newKey.set(k); this.keyCopied.set(false); this.keyName = ''; this.loadKeys(); },
      error: e => this.keysError.set(apiError(e)),
    });
  }
  revokeKey(k: { id: string; name: string }) {
    if (!confirm(`Révoquer la clé « ${k.name} » ? Les agents qui l'utilisent perdront l'accès.`)) return;
    this.http.delete(`/api/admin/api-keys/${k.id}`).subscribe({ next: () => this.loadKeys(), error: e => this.keysError.set(apiError(e)) });
  }
  async copyKey(key: string) {
    try { await navigator.clipboard.writeText(key); } catch {
      const ta = document.createElement('textarea'); ta.value = key; document.body.appendChild(ta); ta.select(); document.execCommand('copy'); ta.remove();
    }
    this.keyCopied.set(true);
  }

  // ----- Paquets corrigés en interne
  fixRepos = signal<{ source: string; repoId: string }[]>([]);
  fixPackages = signal<{ name: string; version: string; repoName: string; path: string; patchedAt: string | null; origin: string }[]>([]);
  fixError = signal('');
  fixPick = '';
  loadFixes(refresh = false) {
    this.http.get<any>('/api/admin/internal-fixes' + (refresh ? '?refresh=true' : '')).subscribe({
      next: r => { this.fixRepos.set(r.repos); this.fixPackages.set(r.packages); this.fixError.set(''); },
      error: e => this.fixError.set(apiError(e)),
    });
  }
  private saveFixes(repos: { source: string; repoId: string }[]) {
    this.http.put<any>('/api/admin/internal-fixes', { repos }).subscribe({
      next: r => { this.fixRepos.set(r.repos); this.fixPackages.set(r.packages); this.fixError.set(''); },
      error: e => this.fixError.set(apiError(e)),
    });
  }
  addFixRepo() {
    const [source, repoId] = this.fixPick.split('\u0001');
    this.fixPick = '';
    if (!this.fixRepos().some(f => f.repoId === repoId)) this.saveFixes([...this.fixRepos(), { source, repoId }]);
  }
  removeFixRepo(id: string) { this.saveFixes(this.fixRepos().filter(f => f.repoId !== id)); }
  repoLabel(id: string) { const r = this.repos().find(x => x.id === id); return r ? `${r.project} / ${r.name}` : id; }

  // ----- Dépôts actifs
  repos = signal<AdminRepo[]>([]);
  reposError = signal('');
  reposMsg = signal('');
  reposBusy = signal(false);
  dirty = signal(false);
  repoSearch = '';
  activeCount = computed(() => this.repos().filter(r => r.active).length);
  repoGroups() {
    const q = this.repoSearch.toLowerCase().trim();
    return groupBySource(this.repos().filter(r => !q || r.name.toLowerCase().includes(q) || r.project.toLowerCase().includes(q)), r => r.source);
  }
  countActive(l: AdminRepo[]) { return l.filter(r => r.active).length; }
  loadRepos() {
    this.http.get<AdminRepo[]>('/api/admin/repos').subscribe({
      next: r => { this.repos.set(r); this.dirty.set(false); },
      error: e => this.reposError.set(apiError(e)),
    });
  }
  private patch(f: (r: AdminRepo) => boolean | null) {
    this.repos.set(this.repos().map(r => { const v = f(r); return v === null ? r : { ...r, active: v }; }));
    this.dirty.set(true); this.reposMsg.set('');
  }
  toggleRepo(r: AdminRepo) { this.patch(x => x.id === r.id ? !x.active : null); }
  setAll(on: boolean) { this.patch(() => on); }
  isStale(r: AdminRepo, months: number) {
    if (!r.lastCommit) return true;
    const limit = new Date(); limit.setMonth(limit.getMonth() - months);
    return new Date(r.lastCommit) < limit;
  }
  deactivateStale(months: number) { this.patch(r => this.isStale(r, months) ? false : null); }
  saveRepos() {
    this.reposBusy.set(true);
    this.http.put<{ inactive: number }>('/api/admin/repos', { inactive: this.repos().filter(r => !r.active).map(r => r.id) }).subscribe({
      next: r => { this.reposBusy.set(false); this.dirty.set(false); this.reposMsg.set(`Enregistré : ${r.inactive} dépôt(s) inactif(s).`); this.repoService.cache.set(null); },
      error: e => { this.reposBusy.set(false); this.reposError.set(apiError(e)); },
    });
  }

  roleLabel(r: string) { return r === 'admin' ? 'Administrateur' : 'Utilisateur'; }
  originLabel(o: string) { return ({ env: 'configuration', domain: 'domaine autorisé', store: 'ajouté' } as Record<string, string>)[o] ?? o; }
}
