import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { map } from 'rxjs';
import { AuthService } from '../services/auth.service';

export const authGuard: CanActivateFn = () => {
  const auth = inject(AuthService), router = inject(Router);
  return auth.me().pipe(map(u => u ? true : router.parseUrl('/login')));
};

export const adminGuard: CanActivateFn = () => {
  const auth = inject(AuthService), router = inject(Router);
  return auth.me().pipe(map(u => !u ? router.parseUrl('/login') : u.role === 'admin' ? true : router.parseUrl('/')));
};

/** Page de connexion : un utilisateur déjà connecté est renvoyé au tableau de bord. */
export const guestGuard: CanActivateFn = () => {
  const auth = inject(AuthService), router = inject(Router);
  return auth.me().pipe(map(u => u ? router.parseUrl('/') : true));
};
