import { Routes } from '@angular/router';
import { DashboardComponent } from './components/dashboard/dashboard.component';
import { LoginComponent } from './components/login/login.component';
import { AdminComponent } from './components/admin/admin.component';
import { HistoryComponent } from './components/history/history.component';
import { RepoBrowserComponent } from './components/repo-browser/repo-browser.component';
import { authGuard, adminGuard, guestGuard } from './auth/auth.guards';

export const routes: Routes = [
  { path: 'login', component: LoginComponent, canActivate: [guestGuard], title: 'Connexion — RePulse' },
  { path: 'admin', component: AdminComponent, canActivate: [adminGuard], title: 'Administration — RePulse' },
  { path: 'history', component: HistoryComponent, canActivate: [authGuard], title: 'Historique — RePulse' },
  { path: 'repo/:source/:project/:id', component: RepoBrowserComponent, canActivate: [authGuard], title: 'Dépôt — RePulse' },
  { path: '', component: DashboardComponent, canActivate: [authGuard], title: 'RePulse' },
  { path: '**', redirectTo: '' }
];
