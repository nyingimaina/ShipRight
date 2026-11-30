-- 0008_ai_settings (up): the switches the AI screen owns, per company.

CREATE TABLE IF NOT EXISTS AiSetting (
    CompanyId      CHAR(36)   NOT NULL PRIMARY KEY,
    ExplainEnabled BOOLEAN    NOT NULL DEFAULT FALSE,
    UpdatedBy      CHAR(36)   NULL,
    UpdatedAt      DATETIME(6) NOT NULL,
    CONSTRAINT fk_ai_setting_company FOREIGN KEY (CompanyId) REFERENCES Company(Id)
) ENGINE=InnoDB;
