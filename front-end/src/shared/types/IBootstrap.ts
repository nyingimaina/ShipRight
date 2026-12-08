/** Types for the bootstrap endpoints. They mirror the server's records; nothing here is calculated twice. */

export type BootstrapPreset = 'None' | 'ShipRightSelf';

export interface BootstrapServiceInput {
  name: string;
  image: string;
  dockerfile: string;
  context: string;
  target?: string | null;
  args?: Record<string, string> | null;
}

export interface BootstrapRequest {
  preset?: BootstrapPreset;
  projectName?: string;
  repoUrl?: string;
  branch?: string;
  composeFile?: string;
  composeProject?: string;
  services?: BootstrapServiceInput[];
  env?: Record<string, string>;
  serverId?: string;
  serverName?: string;
  host?: string;
  username?: string;
  sshKeyPath?: string;
  remoteWorkingDir?: string;
  baseDomain?: string;
  domain?: string;
  proxyEnabled?: boolean;
  proxyService?: string;
  proxyPort?: number;
  healthCheckUrl?: string;
  projectId?: string;
  providerRepoId?: string;
  pathPrefix?: string;
  useDeployKey?: boolean;
  credentialResourceId?: string | null;
}

export interface BootstrapStep {
  id: string;
  title: string;
  detail: string;
}

export interface BootstrapPlan {
  server: Record<string, unknown>;
  project: Record<string, unknown>;
  jit: Record<string, unknown>;
  problems: string[];
  warnings: string[];
  deployBlockers: string[];
  deployReady: boolean;
  rules?: {
    ruleId: string;
    title: string;
    scope: string;
    severity: string;
    status: string;
    message: string;
    remediation?: string | null;
  }[];
  steps: BootstrapStep[];
  ok: boolean;
}

export interface BootstrapApplyResult {
  ok: boolean;
  projectId: string | null;
  serverId: string | null;
  publicKey: string | null;
  problems: string[];
  nextSteps: string[];
}

export interface BootstrapApplyResponse {
  result: BootstrapApplyResult;
  plan: BootstrapPlan;
}

export interface GitSuggestedService {
  name: string;
  image: string;
  dockerfile: string;
  context: string;
  target?: string | null;
  args?: Record<string, string> | null;
}

export interface SupportCandidate {
  kind: string;
  image: string;
}

export interface DetectedSupport {
  kind: string;
  service: string;
  image: string;
  evidence: string;
  /** The kinds the person may choose between; empty or absent when the evidence allows only one. */
  candidates?: SupportCandidate[] | null;
}

export interface GitInspection {
  url: string;
  provider: string;
  owner: string;
  name: string;
  defaultBranch: string;
  readBranch: string;
  truncated: boolean;
  private: boolean;
  repoId: number | null;
  branches: string[];
  composeFiles: string[];
  dockerfiles: string[];
  support: DetectedSupport[];
  services: GitSuggestedService[];
  suggestedComposeFile: string | null;
  notes: string[];
}

/** What one compose file says, read without cloning: services, ports, variables and warnings. */
export interface ComposeAuditPort {
  service: string;
  hostIp: string | null;
  published: string | null;
  container: string;
}

export interface ComposeAuditVariable {
  name: string;
  likelySecret: boolean;
  hasDefault: boolean;
  /** Every use is inside a service's build: block, so it is read while the image is built, not when it runs. */
  buildOnly?: boolean;
}

export interface ComposeAuditService {
  name: string;
  image: string | null;
  build: { context?: string | null; dockerfile?: string | null; target?: string | null } | null;
  ports: ComposeAuditPort[];
  environment: string[];
  mounts: string[];
  privileged: boolean;
  networkMode: string | null;
}

export interface ComposeAnalysis {
  path: string;
  overrideOnly: boolean;
  ok: boolean;
  services: ComposeAuditService[];
  ports: ComposeAuditPort[];
  variables: ComposeAuditVariable[];
  warnings: string[];
}
