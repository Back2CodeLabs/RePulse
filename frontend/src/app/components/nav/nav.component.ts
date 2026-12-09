import { Component, inject, input, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { version as frontVersion } from '../../../../package.json';
import { Location } from '@angular/common';
import { Router, RouterLink, RouterLinkActive } from '@angular/router';
import { AuthService } from '../../services/auth.service';

/** Barre de navigation commune à tous les écrans. `back` affiche un bouton « ← Retour » (historique du navigateur). */
@Component({
  selector: 'app-nav',
  standalone: true,
  imports: [RouterLink, RouterLinkActive],
  template: `
    <header class="nav">
      <a class="brand" routerLink="/"><span class="re">Re</span><span class="pulse">Pulse</span></a>
      <span class="ver" [title]="'Front ' + front + (api() ? ' · API ' + api() : '')">v{{ front }}@if (api() && api() !== front) { <span class="api"> · API v{{ api() }}</span> }</span>
      @if (back()) { <button class="back" (click)="goBack()" title="Revenir à l'écran précédent">← Retour</button> }
      <nav class="links">
        <a routerLink="/" routerLinkActive="active" [routerLinkActiveOptions]="{ exact: true }">Tableau de bord</a>
        <a routerLink="/repos" routerLinkActive="active">Dépôts</a>
        <a routerLink="/history" routerLinkActive="active">Historique</a>
        @if (auth.user()?.role === 'admin') { <a routerLink="/admin" routerLinkActive="active">Admin</a> }
      </nav>
      <span class="actions"><ng-content /></span>
      <span class="user" [title]="auth.user()?.email ?? ''">{{ auth.user()?.email }}</span>
      <button class="logout" (click)="logout()">Déconnexion</button>
    </header>
  `,
  styles: [`
    .nav { background: #0f172a; height: 56px; padding: 0 24px; display: flex; align-items: center; gap: 16px;
           position: sticky; top: 0; z-index: 100; box-shadow: 0 2px 8px rgba(0,0,0,.25); }
    .brand { font-size: 20px; font-weight: 800; text-decoration: none; margin-right: 6px; }
    .re { color: #818cf8; } .pulse { color: white; }
    .ver { color: #64748b; font-size: 11px; margin-left: -10px; margin-right: 4px; }
    .ver .api { color: #f59e0b; }
    .back { background: #1e293b; border: 1px solid #334155; color: #cbd5e1; padding: 5px 10px; border-radius: 8px; cursor: pointer; font-size: 13px; }
    .back:hover { border-color: #818cf8; color: white; }
    .links { display: flex; gap: 4px; }
    .links a { color: #94a3b8; font-size: 13px; text-decoration: none; padding: 6px 10px; border-radius: 8px; }
    .links a:hover { color: white; background: #1e293b; }
    .links a.active { color: white; background: #312e81; font-weight: 600; }
    .actions { margin-left: auto; display: flex; gap: 8px; align-items: center; }
    .user { color: #64748b; font-size: 12px; max-width: 200px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .logout { background: none; border: 1px solid #334155; color: #94a3b8; padding: 6px 10px; border-radius: 8px; font-size: 12px; cursor: pointer; }
    .logout:hover { border-color: #f87171; color: #f87171; }
  `]
})
export class NavComponent {
  auth = inject(AuthService);
  private router = inject(Router);
  private location = inject(Location);
  back = input(false);
  readonly front = frontVersion;
  /** Version de l'API (une seule requête par session) : signalée si elle diffère du front. */
  private static apiVersion = signal<string | null>(null);
  private static asked = false;
  api = NavComponent.apiVersion;

  constructor() {
    if (!NavComponent.asked) {
      NavComponent.asked = true;
      inject(HttpClient).get<{ version: string }>('/api/version').subscribe({ next: v => NavComponent.apiVersion.set(v.version), error: () => {} });
    }
  }
  /** Destination si l'écran a été ouvert directement (lien partagé) : rien à « retourner ». */
  backFallback = input('/repos');

  goBack() {
    if (window.history.length > 1 && this.router.lastSuccessfulNavigation()?.previousNavigation) this.location.back();
    else this.router.navigateByUrl(this.backFallback());
  }

  logout() {
    this.auth.logout().subscribe({ complete: () => this.router.navigateByUrl('/login'), error: () => this.router.navigateByUrl('/login') });
  }
}
