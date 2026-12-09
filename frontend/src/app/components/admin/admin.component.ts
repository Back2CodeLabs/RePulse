import { Component, OnInit, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { AuthService, apiError } from '../../services/auth.service';

interface AdminUser { email: string; role: 'admin' | 'user'; origin: 'env' | 'domain' | 'store'; createdAt?: string | null; lastLogin?: string | null; }
interface AdminConfig {
  mailTransport: string; mailConfigured: boolean; mailFrom: string; allowedDomains: string[];
  alertRecipients: string[]; scheduleHours: number; vulnerabilityProvider: string;
}

@Component({
  selector: 'app-admin',
  standalone: true,
  imports: [DatePipe, FormsModule, RouterLink],
  template: `
    <div class="layout">
      <header class="header">
        <a class="brand" routerLink="/"><span class="logo-re">Re</span><span class="logo-pulse">Pulse</span></a>
        <span class="title">Administration</span>
        <a class="back" routerLink="/">← Tableau de bord</a>
      </header>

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

  roleLabel(r: string) { return r === 'admin' ? 'Administrateur' : 'Utilisateur'; }
  originLabel(o: string) { return ({ env: 'configuration', domain: 'domaine autorisé', store: 'ajouté' } as Record<string, string>)[o] ?? o; }
}
