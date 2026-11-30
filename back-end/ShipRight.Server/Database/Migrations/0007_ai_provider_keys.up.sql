-- 0007_ai_provider_keys (up): encrypted AI provider keys, scoped to a company, a project or a person.

CREATE TABLE IF NOT EXISTS AiProviderKey (
    Id         CHAR(36)     NOT NULL PRIMARY KEY,
    CompanyId  CHAR(36)     NOT NULL,
    Scope      TINYINT      NOT NULL,
    ScopeId    CHAR(36)     NOT NULL,
    Provider   VARCHAR(64)  NOT NULL,
    Label      VARCHAR(128) NOT NULL,
    BaseUrl    VARCHAR(512) NULL,
    Model      VARCHAR(128) NULL,
    KeyPrefix  VARCHAR(16)  NOT NULL,
    Ciphertext VARBINARY(4096) NOT NULL,
    Nonce      VARBINARY(12)   NOT NULL,
    KeyId      VARCHAR(64)  NOT NULL,
    CreatedBy  CHAR(36)     NOT NULL,
    Created    DATETIME(6)  NOT NULL,
    RotatedAt  DATETIME(6)  NULL,
    LastUsedAt DATETIME(6)  NULL,
    Disabled   BOOLEAN      NOT NULL DEFAULT FALSE,
    UNIQUE KEY uq_ai_provider_key (CompanyId, Scope, ScopeId, Provider, Label),
    KEY idx_ai_provider_key_scope (CompanyId, Scope, ScopeId),
    CONSTRAINT fk_ai_provider_key_company FOREIGN KEY (CompanyId) REFERENCES Company(Id)
) ENGINE=InnoDB;
