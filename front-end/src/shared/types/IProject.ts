export interface IServiceConfig {
  name: string;
  versionFilePath: string;
  buildContextPath: string;
  dockerImageName: string;
  dockerRegistry?: string;
  composeServiceName: string;
  containerPort?: number;
  dockerUsername?: string;
  dockerPassword?: string;
  dockerRegistryResourceId?: string;
  imageRetentionCount?: number;
  localImageKeepCount?: number;
  skipLocalCleanup?: boolean;
  /** Which Dockerfile builds it (relative to the build context). Empty = the file named Dockerfile, as always. */
  dockerfilePath?: string;
  /** Which stage of a multi-stage Dockerfile to build. */
  buildTarget?: string;
  /** Docker build arguments (NAME to value). */
  buildArgs?: Record<string, string>;
}

export interface IGitConfig {
  repoPath: string;
  deployBranch: string;
  pushArgs?: string;
  credentialResourceId?: string;
}

export interface IWslConfig {
  workingDir: string;
  /** Clone URL of the compose repo itself — NOT the app source repo. */
  composeRepoUrl?: string;
}

export type DeployMode = 'GitScript' | 'GitCompose' | 'EnvCompose';

export type ProjectType = 'Pipeline' | 'Freeform';

export interface IFreeformFeatures {
  docker: boolean;
  git: boolean;
  deploy: boolean;
  database: boolean;
}

export type ScriptPlatform = 'Bash' | 'PowerShell' | 'Cmd' | 'Python' | 'Sh';
export type ExecutionTarget = 'Local' | 'Remote';
export type PipelineScope = 'Global' | 'Project';
export type PipelineStepType = 'Script' | 'Build' | 'Push' | 'Deploy';

export interface IServerConfig {
  id?: string;
  name?: string;
  host: string;
  username: string;
  sshKeyPath: string;
  /** A domain this server can give apps names under, for example apps.example.com. Empty means ask per app. */
  baseDomain?: string;
  /** Optional tenant Tailscale network. Empty means direct networking. */
  tailnetId?: string;
  remoteWorkingDir: string;
  rebuildScript: string;
  deployMode: DeployMode;
  managedSshKey?: boolean;
  /** True once the managed key has been authorized on the server so deployments never prompt again (R1/R2). */
  managedSshKeyAuthorized?: boolean;
  rebuildScriptResourceId?: string;
  pipelineResourceId?: string;
  composeRepoUrl?: string;
  ecrRegistry?: string;
  ecrRegion?: string;
  envFile?: string;
  healthCheckUrl?: string;
  skipHealthCheck?: boolean;
}

export type DbProviderType = 'MariaDb' | 'SqlServer';

export interface IDatabaseConfig {
  provider: DbProviderType;
  containerName: string;
  databaseName: string;
  rootUser: string;
  backupRetainCount: number;
  backupRetainDays?: number;
  backupCompressionLevel?: number;
  backupEncrypt?: boolean;
  rootPassword?: string;
}

export interface IProjectNetworking {
  enabled: boolean;
  hostname: string;
  service: string;
  port: number;
  hostPort?: number;
}

export interface IProject {
  id: string;
  name: string;
  version?: number;
  serverId?: string;
  /** How the app is reached from the internet; disabled keeps it private and leaves the proxy alone. */
  networking?: IProjectNetworking;
  /** The group this project is listed in; undefined/null means ungrouped. */
  groupId?: string | null;
  type?: ProjectType;
  features?: IFreeformFeatures;
  services: IServiceConfig[];
  gitRepos: IGitConfig[];
  wsl: IWslConfig;
  server: IServerConfig;
  database?: IDatabaseConfig;
  watchBranch?: string;
  watchPollSeconds?: number;
  watchSteps?: string;
gitPushTimeoutSeconds?: number;
  timeZone?: string;
  localCachePruneKeepGb?: number;
  /** Absent/null builds from the project folder as it always has; CleanSnapshot builds a clean copy of the committed code. */
  buildSource?: 'InPlace' | 'CleanSnapshot' | null;
  /** Where the files come from. Absent on older projects, where gitRepos and wsl are the source. */
  source?: {
    kind: 'LocalFolder' | 'GitRepository';
    location: string;
    branch?: string | null;
    pathPrefix?: string | null;
  } | null;
  createdAt: string;
  modifiedAt: string;
}

export type IProjectInput = Omit<IProject, 'id' | 'createdAt' | 'modifiedAt'>;

export const emptyDatabaseConfig = (): IDatabaseConfig => ({
  provider: 'MariaDb',
  containerName: '',
  databaseName: '',
  rootUser: 'root',
  backupRetainCount: 10,
});

export const emptyProjectInput = (): IProjectInput => ({
  name: '',
  type: 'Pipeline',
  features: { docker: false, git: false, deploy: false, database: false },
  services: [{ name: '', versionFilePath: '', buildContextPath: '', dockerImageName: '', dockerRegistry: '', composeServiceName: '', dockerUsername: '', dockerPassword: '' }],
  gitRepos: [],
  wsl: { workingDir: '' },
  server: { host: '', username: 'ubuntu', sshKeyPath: '', remoteWorkingDir: '', rebuildScript: 'rebuild.sh', deployMode: 'GitCompose' },
  gitPushTimeoutSeconds: 600,
  timeZone: 'UTC',
  localCachePruneKeepGb: 5,
});

export interface IApiError {
  isError: boolean;
  field?: string;
  message: string;
}

export type RegistryAuthType = 'Password' | 'AwsEcr';

export interface IDockerRegistryResource {
  id: string;
  name: string;
  registry: string;
  username: string;
  password?: string;
  authType?: RegistryAuthType;
  awsRegion?: string;
  awsProfileResourceId?: string;
  tags?: string[];
  createdAt: string;
  modifiedAt: string;
}

export interface IAwsProfileResource {
  id: string;
  name: string;
  profileName?: string;
  accessKeyId?: string;
  secretAccessKey?: string;
  sessionToken?: string;
  defaultRegion?: string;
  tags?: string[];
  createdAt: string;
  modifiedAt: string;
}

export interface IScriptResource {
  id: string;
  name: string;
  content: string;
  platform: ScriptPlatform;
  target: ExecutionTarget;
  scope: PipelineScope;
  projectId?: string;
  workingDirectory?: string;
  variables?: Record<string, string>;
  createdAt: string;
  modifiedAt: string;
}

export interface IProjectGroup {
  id: string;
  /** One level at most: a group with a parent is shown inside it. */
  parentId?: string | null;
  name: string;
  createdAt: string;
  modifiedAt: string;
}

export interface ICredentialResource {
  id: string;
  name: string;
  value?: string;
  hostPattern?: string;
  projectId?: string;
  tags?: string[];
  createdAt: string;
  modifiedAt: string;
}

export interface IKeyFileResource {
  id: string;
  name: string;
  tags?: string[];
  createdAt: string;
  modifiedAt: string;
}

export interface IKeyFilePage {
  items: IKeyFileResource[];
  total: number;
  page: number;
  pageSize: number;
}

export interface IPipelineStep {
  id: string;
  type: PipelineStepType;
  scriptResourceId?: string;
  deployMode?: DeployMode;
  label?: string;
  workingDirectory?: string;
  continueOnError?: boolean;
}

export interface IPipelineResource {
  id: string;
  name: string;
  steps: IPipelineStep[];
  scope: PipelineScope;
  projectId?: string;
  variables?: Record<string, string>;
  createdAt: string;
  modifiedAt: string;
}

export type AwsCredentialsSourceKind = 'None' | 'Wsl' | 'Native';

export interface IAwsCredentialProfile {
  name: string;
  region: string | null;
  hasKeys: boolean;
  unsupportedReason: string | null;
}

export interface IAwsCredentialsSource {
  kind: AwsCredentialsSourceKind;
  fileExists: boolean;
  profiles: IAwsCredentialProfile[];
}

export type AwsValidationErrorCode =
  | 'aws-cli-missing'
  | 'profile-not-found'
  | 'invalid-credentials'
  | 'expired-token'
  | 'denied'
  | 'network'
  | 'no-region'
  | 'empty-output';

export interface IAwsCliInstallRequest {
  strategy?: 'auto' | 'pip';
}

export interface IAwsCliInstallResult {
  success: boolean;
  message: string;
  requiresManualInstall?: boolean;
  command?: string | null;
  outputTail?: string | null;
}

export interface IAwsProfileValidationResult {
  ok: boolean;
  accountId?: string | null;
  arn?: string | null;
  errorCode?: AwsValidationErrorCode | null;
  message?: string | null;
  hint?: string | null;
}

export interface IAwsProfileValidateRequest {
  profileId?: string | null;
  profile?: {
    name?: string;
    profileName?: string;
    accessKeyId?: string;
    secretAccessKey?: string;
    sessionToken?: string;
    defaultRegion?: string;
  } | null;
}
