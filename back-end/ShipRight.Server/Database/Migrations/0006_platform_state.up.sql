-- 0006_platform_state (up): persist the dark spine so flags and AI proposals survive a restart (D1).

CREATE TABLE IF NOT EXISTS FeatureFlag (
    Id        CHAR(36)     NOT NULL PRIMARY KEY,
    CompanyId CHAR(36)     NOT NULL,
    FlagKey   VARCHAR(128) NOT NULL,
    Scope     TINYINT      NOT NULL DEFAULT 0,
    ScopeId   VARCHAR(64)  NOT NULL DEFAULT '',
    Enabled   BOOLEAN      NOT NULL DEFAULT FALSE,
    Created   DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
    Modified  DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    Deleted   BOOLEAN      NOT NULL DEFAULT FALSE,
    UNIQUE KEY uq_feature_flag (CompanyId, FlagKey, Scope, ScopeId),
    KEY idx_feature_flag_company (CompanyId),
    CONSTRAINT fk_feature_flag_company FOREIGN KEY (CompanyId) REFERENCES Company(Id)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS ShadowProposal (
    Id           CHAR(36)    NOT NULL PRIMARY KEY,
    CompanyId    CHAR(36)    NOT NULL,
    ProjectId    CHAR(36)    NOT NULL,
    MethodId     VARCHAR(64) NOT NULL,
    ServicesJson TEXT        NOT NULL,
    NotesJson    TEXT        NOT NULL,
    Source       VARCHAR(64) NOT NULL,
    ProposedAt   DATETIME(6) NOT NULL,
    Created      DATETIME    NOT NULL DEFAULT CURRENT_TIMESTAMP,
    KEY idx_shadow_proposal_company (CompanyId),
    CONSTRAINT fk_shadow_proposal_company FOREIGN KEY (CompanyId) REFERENCES Company(Id)
) ENGINE=InnoDB;
