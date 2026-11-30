/** Types for the AI settings endpoints. Metadata only: the server never returns a key. */

export interface AiToolStep {
  title: string;
  command: string | null;
  url: string | null;
  canRun?: boolean;
}

export interface AiTool {
  id: string;
  title: string;
  found: boolean;
  ready: boolean;
  auth: string;
  version: string | null;
  install: AiToolStep[];
  signIn: AiToolStep[];
}

export interface AiStatus {
  enabled: boolean;
  encryptionConfigured: boolean;
  encryptionSource?: 'environment' | 'server' | null;
  encryptionProblem?: string | null;
  ready: boolean;
  summary: string | null;
  storedKeys: number;
  tools: AiTool[];
}

export interface AiKey {
  id: string;
  companyId: string;
  scope: string;
  scopeId: string;
  provider: string;
  label: string;
  baseUrl: string | null;
  model: string | null;
  keyPrefix: string;
  created: string;
  rotatedAt: string | null;
  lastUsedAt: string | null;
  disabled: boolean;
}

export interface AiModelTool {
  id: string;
  title: string;
  found: boolean;
  listsModels: boolean;
  models: string[];
  error: string | null;
}
