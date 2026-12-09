import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, BehaviorSubject, tap } from 'rxjs';
import { ScanResponse } from '../models/repository.model';

export interface AvailableRepo { id: string; name: string; project: string; sourceLabel: string; }

@Injectable({ providedIn: 'root' })
export class RepositoryService {
  private http = inject(HttpClient);
  // URL relative : servie par nginx (Docker) ou par le proxy de ng serve (proxy.conf.json) en dev.
  private apiUrl = '/api/repositories';

  private loadingSubject = new BehaviorSubject<boolean>(false);
  loading$ = this.loadingSubject.asObservable();

  getAvailable(): Observable<AvailableRepo[]> {
    return this.http.get<AvailableRepo[]>(`${this.apiUrl}/available`);
  }

  getAll(repoIds?: string[]): Observable<ScanResponse> {
    const params = repoIds?.length ? `?repoIds=${repoIds.join(',')}` : '';
    this.loadingSubject.next(true);
    return this.http.get<ScanResponse>(`${this.apiUrl}${params}`).pipe(
      tap({ complete: () => this.loadingSubject.next(false), error: () => this.loadingSubject.next(false) })
    );
  }

  /** URL de l'export Excel exhaustif des dépôts sélectionnés (téléchargement direct, cookie de session). */
  exportUrl(repoIds?: string[]): string {
    return `${this.apiUrl}/export` + (repoIds?.length ? `?repoIds=${repoIds.join(',')}` : '');
  }

  refresh(repoIds?: string[]): Observable<ScanResponse> {
    const params = repoIds?.length ? `?repoIds=${repoIds.join(',')}` : '';
    this.loadingSubject.next(true);
    return this.http.post<ScanResponse>(`${this.apiUrl}/refresh${params}`, null).pipe(
      tap({ complete: () => this.loadingSubject.next(false), error: () => this.loadingSubject.next(false) })
    );
  }
}
