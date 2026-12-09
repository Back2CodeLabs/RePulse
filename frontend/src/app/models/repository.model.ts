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
}

export interface VulnerablePackage {
  name: string;
  installedVersion: string;
  severity: 'critical' | 'high' | 'moderate' | 'low' | 'info';
  title: string;
  url: string;
  fixedIn: string;
  ecosystem?: 'npm' | 'NuGet' | 'PyPI' | 'Maven' | string;
  direct?: boolean;
  aliases?: string[];
}

export interface ScanResponse {
  repos: RepoScanResult[];
  scannedAt: string;
  total: number;
}

export type BranchName = 'develop' | 'staging' | 'master';
