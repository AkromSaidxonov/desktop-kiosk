CREATE EXTENSION IF NOT EXISTS pgcrypto;

CREATE TABLE admins (
  id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  username      text NOT NULL UNIQUE,
  password_hash text NOT NULL,
  created_at    timestamptz NOT NULL DEFAULT now()
);

-- Siyosat (ruxsat etilgan dasturlar, cheklovlar) guruhga biriktiriladi.
CREATE TABLE groups (
  id             uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  name           text NOT NULL UNIQUE,
  channel        text NOT NULL DEFAULT 'stable' CHECK (channel IN ('stable', 'test')),
  policy         jsonb NOT NULL,
  policy_version integer NOT NULL DEFAULT 1,
  is_default     boolean NOT NULL DEFAULT false,
  created_at     timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX groups_one_default ON groups (is_default) WHERE is_default;

CREATE TABLE devices (
  id                uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  name              text NOT NULL,
  location          text NOT NULL DEFAULT '',
  group_id          uuid NOT NULL REFERENCES groups(id),
  token_hash        text NOT NULL UNIQUE,
  hostname          text NOT NULL DEFAULT '',
  os                text NOT NULL DEFAULT '',
  agent_version     text NOT NULL DEFAULT '',
  status            jsonb NOT NULL DEFAULT '{}'::jsonb,
  help_requested_at timestamptz,
  last_seen_at      timestamptz,
  created_at        timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX devices_group ON devices (group_id);

CREATE TABLE enrollment_keys (
  id         uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  key_hash   text NOT NULL UNIQUE,
  note       text NOT NULL DEFAULT '',
  group_id   uuid NOT NULL REFERENCES groups(id) ON DELETE CASCADE,
  expires_at timestamptz,
  used_count integer NOT NULL DEFAULT 0,
  created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE commands (
  id          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  device_id   uuid NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
  type        text NOT NULL,
  payload     jsonb NOT NULL DEFAULT '{}'::jsonb,
  status      text NOT NULL DEFAULT 'queued'
              CHECK (status IN ('queued', 'sent', 'done', 'failed', 'expired')),
  result      text NOT NULL DEFAULT '',
  created_by  text NOT NULL DEFAULT '',
  created_at  timestamptz NOT NULL DEFAULT now(),
  expires_at  timestamptz NOT NULL,
  sent_at     timestamptz,
  finished_at timestamptz
);
CREATE INDEX commands_device_created ON commands (device_id, created_at DESC);
CREATE INDEX commands_queued ON commands (device_id) WHERE status = 'queued';

CREATE TABLE schedules (
  id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  name          text NOT NULL,
  group_id      uuid NOT NULL REFERENCES groups(id) ON DELETE CASCADE,
  type          text NOT NULL,
  payload       jsonb NOT NULL DEFAULT '{}'::jsonb,
  time_of_day   text NOT NULL CHECK (time_of_day ~ '^[0-2][0-9]:[0-5][0-9]$'),
  days          integer[] NOT NULL DEFAULT '{0,1,2,3,4,5,6}',
  enabled       boolean NOT NULL DEFAULT true,
  last_run_date date,
  created_at    timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE releases (
  id         uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  version    text NOT NULL CHECK (version ~ '^[0-9]+\.[0-9]+\.[0-9]+$'),
  channel    text NOT NULL CHECK (channel IN ('stable', 'test')),
  file_name  text NOT NULL,
  size       bigint NOT NULL,
  sha256     text NOT NULL,
  signature  text NOT NULL,
  notes      text NOT NULL DEFAULT '',
  created_at timestamptz NOT NULL DEFAULT now(),
  UNIQUE (version, channel)
);

CREATE TABLE audit_log (
  id         bigserial PRIMARY KEY,
  actor      text NOT NULL,
  action     text NOT NULL,
  target     text NOT NULL DEFAULT '',
  details    jsonb NOT NULL DEFAULT '{}'::jsonb,
  created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX audit_created ON audit_log (created_at DESC);
