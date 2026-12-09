import { HttpInterceptorFn, HttpErrorResponse } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { AuthService } from '../services/auth.service';

/** Session expirée : tout 401 de l'API (hors /api/auth/*) renvoie vers la page de connexion. */
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService), router = inject(Router);
  return next(req).pipe(
    catchError(err => {
      if (err instanceof HttpErrorResponse && err.status === 401
          && req.url.startsWith('/api/') && !req.url.startsWith('/api/auth/')) {
        auth.clear();
        router.navigateByUrl('/login');
      }
      return throwError(() => err);
    })
  );
};
