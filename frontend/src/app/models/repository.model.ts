export interface RepoScanResult {
  id: string;
  name: string;
  project: string;
  sourceLabel: string;
  webUrl: string;
  branches: BranchScanResult[];
  scannedAt: string;
}

export interface ScanDiagnostics {
  totalFilesFound: number;
  packageJsonPath: string | null;
  csprojPaths: string[];
  npmPackages: string[];
  nugetPackages: string[];
  errors: string[];
  packageLockPath?: string | null;
  packagesPropsPath?: string | null;
  otherPackages?: string[];
}

export interface BranchScanResult {
  name: string;
  exists: boolean;
  lastCommitId?: string;
  lastCommitMessage?: string;
  lastCommitDate?: string;
  lastCommitAuthor?: string;
  frameworks: FrameworkCheck[];
  vulnerabilities: VulnerabilityReport;
  diagnostics: ScanDiagnostics;
}

export interface FrameworkCheck {
  name: string;
  type: 'angular' | 'dotnet' | 'node' | string;
  currentVersion: string;
  latestVersion: string;
  isUpToDate: boolean;
  status: 'up-to-date' | 'outdated' | 'major-outdated' | 'unknown' | 'info';
}

export interface VulnerabilityReport {
  total: number;
  critical: number;
  high: number;
  moderate: number;
  low: number;
  info: number;
  packages: VulnerablePackage[];
  /** Failles neutralisées par un correctif interne : hors compteurs. */
  internallyFixed?: VulnerablePackage[];
}

export interface VulnerablePackage {
  name: string;
  installedVersion: string;
  severity: 'critical' | 'high' | 'moderate' | 'low' | 'info';
  title: string;
  url: string;
  fixedIn: string;
  id?: string;
  files?: string[];
  score?: number | null;
  cvssVector?: string;
  ecosystem?: 'npm' | 'NuGet' | 'PyPI' | 'Maven' | string;
  direct?: boolean;
  aliases?: string[];
  published?: string | null;
  /** fixed : corrigé en interne · check : avis publié après le correctif interne */
  internalFix?: 'fixed' | 'check' | null;
  internalFixNote?: string | null;
}

export interface ScanResponse {
  repos: RepoScanResult[];
  scannedAt: string;
  total: number;
}

export type BranchName = 'develop' | 'staging' | 'master';

export interface SourceGroup<T> { source: string; items: T[]; }

/** Regroupe une liste par source (ordre alphabétique des sources, ordre d'origine conservé dans chaque groupe). */
export function groupBySource<T>(list: T[], key: (t: T) => string): SourceGroup<T>[] {
  const map = new Map<string, T[]>();
  for (const item of list) {
    const k = key(item) || '(sans source)';
    if (!map.has(k)) map.set(k, []);
    map.get(k)!.push(item);
  }
  return [...map.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([source, items]) => ({ source, items }));
}

/** Lien interne vers la consultation d'un dépôt. */
export function repoLink(r: { sourceLabel: string; project: string; id: string }): string[] {
  return ['/repo', r.sourceLabel, r.project, r.id];
}

/** Score CVSS formaté (« 9.8 », « — » si inconnu) et classe de couleur selon les seuils CVSS. */
export function cvssText(score: number | null | undefined): string { return score == null ? '—' : score.toFixed(1); }
export function cvssClass(score: number | null | undefined): string {
  if (score == null) return 'cvss-none';
  return score >= 9 ? 'cvss-crit' : score >= 7 ? 'cvss-high' : score >= 4 ? 'cvss-mod' : 'cvss-low';
}

/** Regroupe par projet (ordre alphabétique), pour l'affichage source → projet → dépôts. */
export function groupByProject<T extends { project: string }>(list: T[]): { project: string; items: T[] }[] {
  const map = new Map<string, T[]>();
  for (const i of list) { const k = i.project || '(sans projet)'; if (!map.has(k)) map.set(k, []); map.get(k)!.push(i); }
  return [...map.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([project, items]) => ({ project, items }));
}
