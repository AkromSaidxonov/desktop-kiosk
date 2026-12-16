-- Kompyuter sahifasi: shu kompyuterga alohida ruxsat berilgan dasturlar, o'rnatilgan dasturlar ro'yxati, suhbat.
ALTER TABLE devices
  ADD COLUMN extra_apps        jsonb NOT NULL DEFAULT '[]'::jsonb,
  ADD COLUMN installed_apps    jsonb NOT NULL DEFAULT '[]'::jsonb,
  ADD COLUMN installed_apps_at timestamptz;

CREATE TABLE chat_messages (
  id         bigserial PRIMARY KEY,
  device_id  uuid NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
  sender     text NOT NULL CHECK (sender IN ('admin', 'device')),
  author     text NOT NULL DEFAULT '',
  body       text NOT NULL,
  created_at timestamptz NOT NULL DEFAULT now(),
  read_at    timestamptz
);
CREATE INDEX chat_device ON chat_messages (device_id, id);

-- Dasturlar ro'yxati bo'sh guruhlarga standart dasturlar (Excel, Word, PowerPoint, Chrome, Telegram) qo'shiladi.
UPDATE groups
SET policy = jsonb_set(policy, '{allowedApps}', '[
      {"id":"excel","name":"Excel","description":"Jadvallar","path":"excel.exe","args":"","icon":"table"},
      {"id":"word","name":"Word","description":"Hujjatlar","path":"winword.exe","args":"","icon":"document"},
      {"id":"powerpoint","name":"PowerPoint","description":"Taqdimotlar","path":"powerpnt.exe","args":"","icon":"slides"},
      {"id":"chrome","name":"Google Chrome","description":"Brauzer","path":"chrome.exe","args":"","icon":"globe"},
      {"id":"telegram","name":"Telegram","description":"Xabarlar","path":"telegram.exe","args":"","icon":"chat"}
    ]'::jsonb),
    policy_version = policy_version + 1
WHERE jsonb_array_length(COALESCE(policy -> 'allowedApps', '[]'::jsonb)) = 0;
