import { Injectable, inject, signal } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Observable, of, catchError, map, tap, shareReplay } from 'rxjs';

export interface CurrentUser { email: string; role: 'admin' | 'user'; }

/** Message lisible depuis une erreur HTTP ({ error: "..." } renvoyé par l'API). */
export function apiError(err: unknown, fallback = 'Erreur inattendue'): string {
  if (err instanceof HttpErrorResponse) {
    const body = err.error;
    if (body && typeof body === 'object' && typeof body.error === 'string') return body.error;
    if (typeof body === 'string' && body.trim()) return body;
    if (err.status === 429) return 'Trop de tentatives : réessayez plus tard.';
    if (err.status === 0) return 'Serveur injoignable.';
    return `${err.status} ${err.statusText}`.trim();
  }
  return fallback;
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private http = inject(HttpClient);

  readonly user = signal<CurrentUser | null>(null);
  private me$: Observable<CurrentUser | null> | null = null;

  /** Utilisateur courant (appel unique mis en cache ; null si non connecté). */
  me(): Observable<CurrentUser | null> {
    if (this.user()) return of(this.user());
    if (!this.me$) {
      this.me$ = this.http.get<CurrentUser>('/api/auth/me').pipe(
        tap(u => this.user.set(u)),
        catchError(() => { this.me$ = null; return of(null); }),
        shareReplay(1)
      );
    }
    return this.me$;
  }

  requestCode(email: string): Observable<unknown> {
    return this.http.post('/api/auth/request', { email });
  }

  verify(email: string, code: string): Observable<CurrentUser | null> {
    return this.http.post('/api/auth/verify', { email, code }).pipe(
      tap(() => this.clear()),
      map(() => null)
    );
  }

  logout(): Observable<unknown> {
    return this.http.post('/api/auth/logout', null).pipe(tap({ next: () => this.clear(), error: () => this.clear() }));
  }

  clear() { this.user.set(null); this.me$ = null; }
}
