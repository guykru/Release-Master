-- Release Master: Schema für Microsoft SQL Server (entspricht SQLite-Schema 16).
-- Erzeugt aus dem SQLite-Schema mit tools/sqlserver/gen_schema.py, danach von Hand geprüft. Blöcke durch GO getrennt.

CREATE TABLE [releases](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [name] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [customer] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [status] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [planned] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [nogo_reason] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_nogo_reason] DEFAULT (N''),
  [archived_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_archived_at] DEFAULT (N''),
  [review_result] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_review_result] DEFAULT (N''),
  [review_issues] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_review_issues] DEFAULT (N''),
  [review_lesson] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_review_lesson] DEFAULT (N''),
  [review_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_review_by] DEFAULT (N''),
  [review_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_review_at] DEFAULT (N''),
  [window_from] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_window_from] DEFAULT (N''),
  [window_to] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_window_to] DEFAULT (N''),
  [announce] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_announce] DEFAULT (N''),
  [live_state] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_live_state] DEFAULT (N''),
  [live_started_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_live_started_at] DEFAULT (N''),
  [live_ended_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_live_ended_at] DEFAULT (N''),
  [rollback_reason] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_rollback_reason] DEFAULT (N''),
  [hypercare_until] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_hypercare_until] DEFAULT (N''),
  [hypercare_contact] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_hypercare_contact] DEFAULT (N''),
  [autopilot] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_autopilot] DEFAULT (N''),
  [delete_requested_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_delete_requested_by] DEFAULT (N''),
  [delete_requested_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_delete_requested_at] DEFAULT (N''),
  [delete_reason] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_delete_reason] DEFAULT (N''),
  [versions_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_versions_at] DEFAULT (N''),
  [versions_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_releases_versions_by] DEFAULT (N''),
  CONSTRAINT [pk_releases] PRIMARY KEY ([id])
);
GO

CREATE TABLE [announcements](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [release_id] BIGINT NOT NULL,
  [kind] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [planned] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [lead] BIGINT NOT NULL,
  [ts] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [sent] BIGINT NOT NULL,
  CONSTRAINT [pk_announcements] PRIMARY KEY ([id]),
  CONSTRAINT [fk_announcements_release_id] FOREIGN KEY ([release_id]) REFERENCES [releases]([id])
);
CREATE INDEX [announcements_release] ON [announcements]([release_id]);
GO

CREATE TABLE [applications](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [name] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [customer] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_customer] DEFAULT (N''),
  [version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_version] DEFAULT (N''),
  [owner] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_owner] DEFAULT (N''),
  [criticality] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_criticality] DEFAULT (N''),
  [status] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_status] DEFAULT (N'Aktiv'),
  [vendor] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_vendor] DEFAULT (N''),
  [data_class] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_data_class] DEFAULT (N''),
  [operating_hours] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_operating_hours] DEFAULT (N''),
  [description] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_description] DEFAULT (N''),
  [extra] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_extra] DEFAULT (N'{}'),
  [origin] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_origin] DEFAULT (N''),
  [updated_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_updated_at] DEFAULT (N''),
  [updated_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_updated_by] DEFAULT (N''),
  [recurring] BIGINT NOT NULL CONSTRAINT [df_applications_recurring] DEFAULT (0),
  [hold_until] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_hold_until] DEFAULT (N''),
  [hold_reason] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_hold_reason] DEFAULT (N''),
  [version_from] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_version_from] DEFAULT (N''),
  [version_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_applications_version_at] DEFAULT (N''),
  [version_release_id] BIGINT NOT NULL CONSTRAINT [df_applications_version_release_id] DEFAULT (0),
  CONSTRAINT [pk_applications] PRIMARY KEY ([id]),
  CONSTRAINT [uq_applications_name_customer] UNIQUE ([name], [customer])
);
GO

CREATE TABLE [app_rollouts](
  [app_id] BIGINT NOT NULL,
  [version] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [state] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [release_id] BIGINT NOT NULL CONSTRAINT [df_app_rollouts_release_id] DEFAULT (0),
  [reason] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_app_rollouts_reason] DEFAULT (N''),
  [decided_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_app_rollouts_decided_by] DEFAULT (N''),
  [decided_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_app_rollouts_decided_at] DEFAULT (N''),
  CONSTRAINT [pk_app_rollouts] PRIMARY KEY ([app_id], [version]),
  CONSTRAINT [fk_app_rollouts_app_id] FOREIGN KEY ([app_id]) REFERENCES [applications]([id]) ON DELETE CASCADE
);
CREATE INDEX [app_rollouts_release] ON [app_rollouts]([release_id]);
GO

CREATE TABLE [app_targets](
  [name] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [source] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_app_targets_source] DEFAULT (N''),
  [set_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [set_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_app_targets] PRIMARY KEY ([name])
);
GO

CREATE TABLE [users](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [login] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [display] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [roles] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [pending_roles] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_pending_roles] DEFAULT (N''),
  [pending_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_pending_by] DEFAULT (N''),
  [password_hash] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_password_hash] DEFAULT (N''),
  [password_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_password_by] DEFAULT (N''),
  [active] BIGINT NOT NULL CONSTRAINT [df_users_active] DEFAULT (1),
  [last_seen] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_last_seen] DEFAULT (N''),
  [session_stamp] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_session_stamp] DEFAULT (N''),
  [pending_change] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_pending_change] DEFAULT (N''),
  [pending_change_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_pending_change_by] DEFAULT (N''),
  [pending_hash] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_pending_hash] DEFAULT (N''),
  [email] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_email] DEFAULT (N''),
  [totp_secret] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_totp_secret] DEFAULT (N''),
  [totp_pending] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_totp_pending] DEFAULT (N''),
  [totp_last] BIGINT NOT NULL CONSTRAINT [df_users_totp_last] DEFAULT (0),
  [totp_recovery] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_totp_recovery] DEFAULT (N''),
  CONSTRAINT [pk_users] PRIMARY KEY ([id]),
  CONSTRAINT [uq_users_login] UNIQUE ([login])
);
GO

CREATE TABLE [password_resets](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [user_id] BIGINT NOT NULL,
  [kind] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [state] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [created_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [origin] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_password_resets_origin] DEFAULT (N''),
  [code_hash] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_password_resets_code_hash] DEFAULT (N''),
  [code_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_password_resets_code_by] DEFAULT (N''),
  [code_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_password_resets_code_at] DEFAULT (N''),
  [confirmed_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_password_resets_confirmed_by] DEFAULT (N''),
  [expires_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_password_resets_expires_at] DEFAULT (N''),
  [tries] BIGINT NOT NULL CONSTRAINT [df_password_resets_tries] DEFAULT (0),
  [closed_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_password_resets_closed_at] DEFAULT (N''),
  [closed_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_password_resets_closed_by] DEFAULT (N''),
  CONSTRAINT [pk_password_resets] PRIMARY KEY ([id]),
  CONSTRAINT [fk_password_resets_user_id] FOREIGN KEY ([user_id]) REFERENCES [users]([id])
);
GO
CREATE INDEX [password_resets_user] ON [password_resets]([user_id]);
GO

CREATE TABLE [assistant_keys](
  [user_id] BIGINT NOT NULL,
  [provider] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [value] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [updated_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_assistant_keys] PRIMARY KEY ([user_id]),
  CONSTRAINT [fk_assistant_keys_user_id] FOREIGN KEY ([user_id]) REFERENCES [users]([id])
);
GO

CREATE TABLE [assistant_tip_prefs](
  [user_id] BIGINT NOT NULL,
  [key] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [value] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_assistant_tip_prefs] PRIMARY KEY ([user_id], [key]),
  CONSTRAINT [fk_assistant_tip_prefs_user_id] FOREIGN KEY ([user_id]) REFERENCES [users]([id])
);
GO

CREATE TABLE [audit](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [ts] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [user] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [action] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [detail] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [hash] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_audit] PRIMARY KEY ([id])
);
GO

CREATE TABLE [auditor_links](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [name] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [token_hash] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [expires] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [created_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [created_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [revoked_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_auditor_links_revoked_at] DEFAULT (N''),
  [customer] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_auditor_links_customer] DEFAULT (N''),
  CONSTRAINT [pk_auditor_links] PRIMARY KEY ([id]),
  CONSTRAINT [uq_auditor_links_token_hash] UNIQUE ([token_hash])
);
GO

CREATE TABLE [authors](
  [release_id] BIGINT NOT NULL,
  [entry_id] BIGINT NOT NULL,
  [user] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_authors] PRIMARY KEY ([release_id], [entry_id], [user])
);
GO

CREATE TABLE [backup_runs](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [ts] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [file] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [size] BIGINT NOT NULL,
  [ok] BIGINT NOT NULL,
  [message] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_backup_runs] PRIMARY KEY ([id])
);
GO

CREATE TABLE [calendar_events](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [date] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [title] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_calendar_events] PRIMARY KEY ([id])
);
GO

CREATE TABLE [entries](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [release_id] BIGINT NOT NULL,
  [category] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [title] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [description] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [impact] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [reference] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [status] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_status] DEFAULT (N'Entwurf'),
  [owner] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_owner] DEFAULT (N''),
  [test_evidence] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_test_evidence] DEFAULT (N''),
  [rollback] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_rollback] DEFAULT (N''),
  [impact_level] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_impact_level] DEFAULT (N''),
  [downtime] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_downtime] DEFAULT (N''),
  [text_business] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_text_business] DEFAULT (N''),
  [text_tech] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_text_tech] DEFAULT (N''),
  [rev] BIGINT NOT NULL CONSTRAINT [df_entries_rev] DEFAULT (1),
  [locked_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_locked_by] DEFAULT (N''),
  [locked_until] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_locked_until] DEFAULT (N''),
  [text_mgmt] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_text_mgmt] DEFAULT (N''),
  [cab_exception] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_cab_exception] DEFAULT (N''),
  [cab_exception_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_cab_exception_by] DEFAULT (N''),
  [cab_exception_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_cab_exception_at] DEFAULT (N''),
  [special_test] BIGINT NOT NULL CONSTRAINT [df_entries_special_test] DEFAULT (0),
  [test_hint] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_test_hint] DEFAULT (N''),
  [origin] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_origin] DEFAULT (N''),
  [confirmed_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_confirmed_by] DEFAULT (N''),
  [confirmed_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_entries_confirmed_at] DEFAULT (N''),
  CONSTRAINT [pk_entries] PRIMARY KEY ([id]),
  CONSTRAINT [fk_entries_release_id] FOREIGN KEY ([release_id]) REFERENCES [releases]([id])
);
CREATE INDEX [entries_release] ON [entries]([release_id]);
GO

CREATE TABLE [comments](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [entry_id] BIGINT NOT NULL,
  [user] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [ts] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [text] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_comments] PRIMARY KEY ([id]),
  CONSTRAINT [fk_comments_entry_id] FOREIGN KEY ([entry_id]) REFERENCES [entries]([id]) ON DELETE CASCADE
);
CREATE INDEX [comments_entry] ON [comments]([entry_id]);
GO

CREATE TABLE [entry_files](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [entry_id] BIGINT NOT NULL,
  [release_id] BIGINT NOT NULL,
  [name] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [kind] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [content_type] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [size] BIGINT NOT NULL,
  [sha256] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [uploaded_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [uploaded_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [content] VARBINARY(MAX) NOT NULL,
  CONSTRAINT [pk_entry_files] PRIMARY KEY ([id]),
  CONSTRAINT [fk_entry_files_entry_id] FOREIGN KEY ([entry_id]) REFERENCES [entries]([id]) ON DELETE CASCADE
);
CREATE INDEX [entry_files_entry] ON [entry_files]([entry_id]);
GO

CREATE TABLE [customers](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [name] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [short_name] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_customers_short_name] DEFAULT (N''),
  [heat_names] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_customers_heat_names] DEFAULT (N''),
  [notes] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_customers_notes] DEFAULT (N''),
  [logo] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_customers_logo] DEFAULT (N''),
  [rhythm_nth] BIGINT NOT NULL CONSTRAINT [df_customers_rhythm_nth] DEFAULT (0),
  [rhythm_weekday] BIGINT NOT NULL CONSTRAINT [df_customers_rhythm_weekday] DEFAULT (0),
  [rhythm_lead] BIGINT NOT NULL CONSTRAINT [df_customers_rhythm_lead] DEFAULT (21),
  [announce] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_customers_announce] DEFAULT (N''),
  [updated_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_customers_updated_at] DEFAULT (N''),
  [updated_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_customers_updated_by] DEFAULT (N''),
  CONSTRAINT [pk_customers] PRIMARY KEY ([id]),
  CONSTRAINT [uq_customers_name] UNIQUE ([name])
);
GO

CREATE TABLE [customer_contacts](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [customer_id] BIGINT NOT NULL,
  [name] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [email] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [audience] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [role] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_customer_contacts_role] DEFAULT (N''),
  CONSTRAINT [pk_customer_contacts] PRIMARY KEY ([id]),
  CONSTRAINT [fk_customer_contacts_customer_id] FOREIGN KEY ([customer_id]) REFERENCES [customers]([id]) ON DELETE CASCADE
);
CREATE INDEX [customer_contacts_customer] ON [customer_contacts]([customer_id]);
GO

CREATE TABLE [entry_history](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [entry_id] BIGINT NOT NULL,
  [release_id] BIGINT NOT NULL,
  [ts] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [user] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [deleted] BIGINT NOT NULL CONSTRAINT [df_entry_history_deleted] DEFAULT (0),
  [content] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_entry_history] PRIMARY KEY ([id])
);
CREATE INDEX [entry_history_release] ON [entry_history]([release_id], [ts]);
GO

CREATE TABLE [freeze_windows](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [name] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [start_date] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [end_date] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [customer] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_freeze_windows_customer] DEFAULT (N''),
  CONSTRAINT [pk_freeze_windows] PRIMARY KEY ([id])
);
GO

CREATE TABLE [golive_steps](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [release_id] BIGINT NOT NULL,
  [position] BIGINT NOT NULL,
  [time] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [title] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [who] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [ponr] BIGINT NOT NULL CONSTRAINT [df_golive_steps_ponr] DEFAULT (0),
  [done_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_golive_steps_done_at] DEFAULT (N''),
  [done_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_golive_steps_done_by] DEFAULT (N''),
  CONSTRAINT [pk_golive_steps] PRIMARY KEY ([id]),
  CONSTRAINT [fk_golive_steps_release_id] FOREIGN KEY ([release_id]) REFERENCES [releases]([id])
);
CREATE INDEX [golive_steps_release] ON [golive_steps]([release_id], [position]);
GO

CREATE TABLE [heat_changes](
  [number] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [status] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [subject] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [source] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [fetched_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [extra] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_changes_extra] DEFAULT (N'{}'),
  [short_title] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_changes_short_title] DEFAULT (N''),
  [short_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_changes_short_by] DEFAULT (N''),
  [short_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_changes_short_at] DEFAULT (N''),
  [tool] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_changes_tool] DEFAULT (N''),
  CONSTRAINT [pk_heat_changes] PRIMARY KEY ([number])
);
GO

CREATE TABLE [heat_incidents](
  [number] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [status] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [subject] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [fetched_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [extra] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_incidents_extra] DEFAULT (N'{}'),
  [short_title] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_incidents_short_title] DEFAULT (N''),
  [short_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_incidents_short_by] DEFAULT (N''),
  [short_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_incidents_short_at] DEFAULT (N''),
  [tool] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_incidents_tool] DEFAULT (N''),
  CONSTRAINT [pk_heat_incidents] PRIMARY KEY ([number])
);
GO

CREATE TABLE [heat_problems](
  [number] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [status] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [subject] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [fetched_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [extra] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_problems_extra] DEFAULT (N'{}'),
  [short_title] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_problems_short_title] DEFAULT (N''),
  [short_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_problems_short_by] DEFAULT (N''),
  [short_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_problems_short_at] DEFAULT (N''),
  [tool] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_heat_problems_tool] DEFAULT (N''),
  CONSTRAINT [pk_heat_problems] PRIMARY KEY ([number])
);
GO

CREATE TABLE [heat_runs](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [ts] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [source] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [ok] BIGINT NOT NULL,
  [count] BIGINT NOT NULL,
  [message] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_heat_runs] PRIMARY KEY ([id])
);
GO

CREATE TABLE [import_templates](
  [signature] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [name] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [mapping] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [updated_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_import_templates] PRIMARY KEY ([signature])
);
GO

CREATE TABLE [inventory_snapshots](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [customer] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [computer] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [taken_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [read_at] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [file] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [sha256] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [content] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [read_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_inventory_snapshots] PRIMARY KEY ([id])
);
CREATE INDEX [inventory_snapshots_customer] ON [inventory_snapshots]([customer], [read_at]);
GO

CREATE TABLE [lists](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [name] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [kind] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [columns] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [key_column] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_lists_key_column] DEFAULT (N''),
  [origin] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_lists_origin] DEFAULT (N''),
  [updated_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_lists_updated_at] DEFAULT (N''),
  [updated_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_lists_updated_by] DEFAULT (N''),
  CONSTRAINT [pk_lists] PRIMARY KEY ([id]),
  CONSTRAINT [uq_lists_name] UNIQUE ([name])
);
GO

CREATE TABLE [list_rows](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [list_id] BIGINT NOT NULL,
  [position] BIGINT NOT NULL,
  [cells] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [origin] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_list_rows_origin] DEFAULT (N''),
  CONSTRAINT [pk_list_rows] PRIMARY KEY ([id]),
  CONSTRAINT [fk_list_rows_list_id] FOREIGN KEY ([list_id]) REFERENCES [lists]([id]) ON DELETE CASCADE
);
CREATE INDEX [list_rows_list] ON [list_rows]([list_id], [position]);
GO

CREATE TABLE [meta](
  [key] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [value] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_meta] PRIMARY KEY ([key])
);
GO

CREATE TABLE [recipients](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [release_id] BIGINT NOT NULL,
  [name] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [email] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [audience] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [token_hash] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_recipients_token_hash] DEFAULT (N''),
  [sent_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_recipients_sent_at] DEFAULT (N''),
  [opened_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_recipients_opened_at] DEFAULT (N''),
  [ack_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_recipients_ack_at] DEFAULT (N''),
  [question] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_recipients_question] DEFAULT (N''),
  [question_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_recipients_question_at] DEFAULT (N''),
  [seal_id] BIGINT NOT NULL CONSTRAINT [df_recipients_seal_id] DEFAULT (0),
  [token_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_recipients_token_at] DEFAULT (N''),
  CONSTRAINT [pk_recipients] PRIMARY KEY ([id]),
  CONSTRAINT [fk_recipients_release_id] FOREIGN KEY ([release_id]) REFERENCES [releases]([id])
);
CREATE INDEX [recipients_token] ON [recipients]([token_hash]);
CREATE INDEX [recipients_release] ON [recipients]([release_id]);
GO

CREATE TABLE [release_apps](
  [release_id] BIGINT NOT NULL,
  [app_id] BIGINT NOT NULL,
  [new_version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_release_apps_new_version] DEFAULT (N''),
  CONSTRAINT [pk_release_apps] PRIMARY KEY ([release_id], [app_id]),
  CONSTRAINT [fk_release_apps_app_id] FOREIGN KEY ([app_id]) REFERENCES [applications]([id]) ON DELETE CASCADE,
  CONSTRAINT [fk_release_apps_release_id] FOREIGN KEY ([release_id]) REFERENCES [releases]([id])
);
CREATE INDEX [release_apps_app] ON [release_apps]([app_id]);
GO

CREATE TABLE [app_versions](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [app_id] BIGINT NOT NULL,
  [release_id] BIGINT NOT NULL CONSTRAINT [df_app_versions_release_id] DEFAULT (0),
  [from_version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [to_version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [source] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [changed_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [changed_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [prev_from] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_app_versions_prev_from] DEFAULT (N''),
  [prev_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_app_versions_prev_at] DEFAULT (N''),
  [prev_release_id] BIGINT NOT NULL CONSTRAINT [df_app_versions_prev_release_id] DEFAULT (0),
  CONSTRAINT [pk_app_versions] PRIMARY KEY ([id]),
  CONSTRAINT [fk_app_versions_app_id] FOREIGN KEY ([app_id]) REFERENCES [applications]([id]) ON DELETE CASCADE
);
CREATE INDEX [app_versions_app] ON [app_versions]([app_id]);
CREATE INDEX [app_versions_release] ON [app_versions]([release_id]);
GO

CREATE TABLE [release_checks](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [release_id] BIGINT NOT NULL,
  [ts] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [user] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [content] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [hash] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [prev_hash] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_release_checks_prev_hash] DEFAULT (N''),
  CONSTRAINT [pk_release_checks] PRIMARY KEY ([id]),
  CONSTRAINT [fk_release_checks_release_id] FOREIGN KEY ([release_id]) REFERENCES [releases]([id])
);
CREATE INDEX [release_checks_release] ON [release_checks]([release_id]);
GO

CREATE TABLE [seals](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [release_id] BIGINT NOT NULL,
  [version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [ts] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [approved_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [content] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [hash] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [prev_hash] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_seals] PRIMARY KEY ([id]),
  CONSTRAINT [fk_seals_release_id] FOREIGN KEY ([release_id]) REFERENCES [releases]([id])
);
CREATE INDEX [seals_release] ON [seals]([release_id]);
GO

CREATE TABLE [seal_logos](
  [seal_id] BIGINT NOT NULL,
  [logo] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_seal_logos] PRIMARY KEY ([seal_id]),
  CONSTRAINT [fk_seal_logos_seal_id] FOREIGN KEY ([seal_id]) REFERENCES [seals]([id])
);
GO

CREATE TABLE [seal_tombstones](
  [seal_id] BIGINT NOT NULL,
  [release_id] BIGINT NOT NULL,
  [release_name] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [customer] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [ts] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [approved_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [hash] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [prev_hash] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [deleted_at] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [requested_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [deleted_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [reason] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_seal_tombstones] PRIMARY KEY ([seal_id])
);
GO

CREATE TABLE [settings](
  [key] NVARCHAR(400) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [value] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_settings] PRIMARY KEY ([key])
);
GO

CREATE TABLE [update_runs](
  [id] BIGINT IDENTITY(1,1) NOT NULL,
  [ts] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [from_version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [to_version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [user] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  [ok] BIGINT NOT NULL,
  [message] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
  CONSTRAINT [pk_update_runs] PRIMARY KEY ([id])
);
GO

-- Unveränderliche Nachweise, wie bei SQLite mit Triggern. Löschen nur, wo vorher ein Platzhalter geschrieben wurde.
CREATE TRIGGER [audit_no_change] ON [audit] INSTEAD OF UPDATE, DELETE AS
BEGIN SET NOCOUNT ON; THROW 51001, N'Audit-Einträge sind unveränderlich', 1; END
GO
CREATE TRIGGER [seals_no_update] ON [seals] INSTEAD OF UPDATE AS
BEGIN SET NOCOUNT ON; THROW 51002, N'Versiegelte Fassungen sind unveränderlich', 1; END
GO
CREATE TRIGGER [seals_no_delete] ON [seals] INSTEAD OF DELETE AS
BEGIN
  SET NOCOUNT ON;
  IF EXISTS (SELECT 1 FROM deleted d WHERE NOT EXISTS
      (SELECT 1 FROM [seal_tombstones] t WHERE t.[seal_id]=d.[id] AND t.[hash]=d.[hash] AND t.[prev_hash]=d.[prev_hash]))
    THROW 51002, N'Versiegelte Fassungen sind unveränderlich', 1;
  DELETE s FROM [seals] s JOIN deleted d ON d.[id]=s.[id];
END
GO
CREATE TRIGGER [seal_logos_no_update] ON [seal_logos] INSTEAD OF UPDATE AS
BEGIN SET NOCOUNT ON; THROW 51002, N'Versiegelte Fassungen sind unveränderlich', 1; END
GO
CREATE TRIGGER [seal_logos_no_delete] ON [seal_logos] INSTEAD OF DELETE AS
BEGIN
  SET NOCOUNT ON;
  IF EXISTS (SELECT 1 FROM deleted d WHERE NOT EXISTS (SELECT 1 FROM [seal_tombstones] t WHERE t.[seal_id]=d.[seal_id]))
    THROW 51002, N'Versiegelte Fassungen sind unveränderlich', 1;
  DELETE l FROM [seal_logos] l JOIN deleted d ON d.[seal_id]=l.[seal_id];
END
GO
CREATE TRIGGER [release_checks_no_update] ON [release_checks] INSTEAD OF UPDATE AS
BEGIN SET NOCOUNT ON; THROW 51003, N'Versiegelte Soll/Ist-Nachweise sind unveränderlich', 1; END
GO
CREATE TRIGGER [release_checks_no_delete] ON [release_checks] INSTEAD OF DELETE AS
BEGIN
  SET NOCOUNT ON;
  IF EXISTS (SELECT 1 FROM deleted d WHERE NOT EXISTS (SELECT 1 FROM [seal_tombstones] t WHERE t.[release_id]=d.[release_id]))
    THROW 51003, N'Versiegelte Soll/Ist-Nachweise sind unveränderlich', 1;
  DELETE c FROM [release_checks] c JOIN deleted d ON d.[id]=c.[id];
END
GO
CREATE TRIGGER [seal_tombstones_no_change] ON [seal_tombstones] INSTEAD OF UPDATE, DELETE AS
BEGIN SET NOCOUNT ON; THROW 51004, N'Platzhalter gelöschter Fassungen sind unveränderlich', 1; END
GO
