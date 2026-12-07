-- 0009_project_groups (up): named places a project can be listed in.

CREATE TABLE IF NOT EXISTS ProjectGroup (
    Id        CHAR(36)     NOT NULL PRIMARY KEY,
    CompanyId CHAR(36)     NOT NULL,
    ParentId  CHAR(36)     NULL,
    Name      VARCHAR(80)  NOT NULL,
    Data      LONGTEXT     NOT NULL,
    Created   DATETIME(6)  NOT NULL,
    Modified  DATETIME(6)  NOT NULL,
    Deleted   BOOLEAN      NOT NULL DEFAULT FALSE,
    CONSTRAINT fk_project_group_company FOREIGN KEY (CompanyId) REFERENCES Company(Id),
    CONSTRAINT fk_project_group_parent FOREIGN KEY (ParentId) REFERENCES ProjectGroup(Id),
    INDEX ix_project_group_company (CompanyId, Deleted)
) ENGINE=InnoDB;
