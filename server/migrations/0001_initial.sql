-- A repository is known by its host's own number, so a new repository that takes an old name does not get its data.
CREATE TABLE projects (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  provider TEXT NOT NULL,
  external_id TEXT NOT NULL,
  owner_id TEXT NOT NULL,
  name TEXT NOT NULL,
  public INTEGER NOT NULL DEFAULT 0,
  created_at INTEGER NOT NULL,
  updated_at INTEGER NOT NULL,
  UNIQUE (provider, external_id)
);
CREATE UNIQUE INDEX projects_name ON projects (provider, name COLLATE NOCASE);

-- One record for each commit and workflow. The document is in R2 under its digest. `history` is 1 for a commit on a
-- branch whose records are kept, and 0 for a candidate such as a pull request.
CREATE TABLE records (
  project_id INTEGER NOT NULL REFERENCES projects (id) ON DELETE CASCADE,
  commit_id TEXT NOT NULL,
  workflow TEXT NOT NULL,
  digest TEXT NOT NULL,
  history INTEGER NOT NULL,
  ref TEXT NOT NULL,
  pull_request INTEGER,
  subject TEXT,
  time INTEGER NOT NULL,
  received_at INTEGER NOT NULL,
  PRIMARY KEY (project_id, commit_id, workflow)
) WITHOUT ROWID;
CREATE INDEX records_time ON records (project_id, history, time DESC, commit_id);

-- The latest result for each commit.
CREATE TABLE results (
  project_id INTEGER NOT NULL REFERENCES projects (id) ON DELETE CASCADE,
  commit_id TEXT NOT NULL,
  digest TEXT NOT NULL,
  history INTEGER NOT NULL,
  ref TEXT NOT NULL,
  pull_request INTEGER,
  subject TEXT,
  attention TEXT NOT NULL,
  findings INTEGER NOT NULL,
  datasets INTEGER NOT NULL,
  run_url TEXT,
  time INTEGER NOT NULL,
  received_at INTEGER NOT NULL,
  PRIMARY KEY (project_id, commit_id)
) WITHOUT ROWID;
CREATE INDEX results_time ON results (project_id, history, time DESC, commit_id);
CREATE INDEX results_pull ON results (project_id, pull_request, time DESC);

-- A dataset's totals at each commit of the history, so that a trend reads one table and no documents.
CREATE TABLE points (
  project_id INTEGER NOT NULL REFERENCES projects (id) ON DELETE CASCADE,
  part TEXT NOT NULL,
  dataset TEXT NOT NULL,
  dimensions TEXT NOT NULL,
  field TEXT NOT NULL,
  time INTEGER NOT NULL,
  commit_id TEXT NOT NULL,
  value TEXT NOT NULL,
  PRIMARY KEY (project_id, part, dataset, dimensions, field, time, commit_id)
) WITHOUT ROWID;
CREATE INDEX points_commit ON points (project_id, commit_id);

-- Whether a credential may read a private project, asked of its host and kept for a few minutes.
CREATE TABLE permissions (
  subject TEXT NOT NULL,
  project_id INTEGER NOT NULL REFERENCES projects (id) ON DELETE CASCADE,
  allowed INTEGER NOT NULL,
  expires_at INTEGER NOT NULL,
  PRIMARY KEY (subject, project_id)
) WITHOUT ROWID;
CREATE INDEX permissions_project ON permissions (project_id);
