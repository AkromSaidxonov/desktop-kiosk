-- Agent yuboradigan korzinka holati (o'chirilgan, lekin diskda saqlanayotgan fayllar ro'yxati).
ALTER TABLE devices
  ADD COLUMN recycle jsonb NOT NULL DEFAULT '{"totalCount":0,"totalBytes":0,"entries":[]}'::jsonb,
  ADD COLUMN recycle_updated_at timestamptz;
