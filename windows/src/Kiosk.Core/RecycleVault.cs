namespace Kiosk.Core;

/// <summary>Omborda kuzatilayotgan bitta fayl. Kind bo'sh: fayl joyida; "deleted"/"replaced": korzinkada.</summary>
public sealed class VaultEntry
{
    public string Id { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public string VaultPath { get; set; } = "";
    public long Size { get; set; }
    public DateTime TrackedAtUtc { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
    public string Kind { get; set; } = "";
    /// <summary>Fayl vaqtinchalik nomga o'zgartirilgan bo'lsa (dasturlarning "saqlash" usuli), uning asl yo'li.</summary>
    public string? TempOf { get; set; }
}

/// <summary>
/// "Korzinka": himoyalangan papkalardagi har bir fayl uchun yashirin omborda ikkinchi nom (NTFS hard link) saqlanadi.
/// Foydalanuvchi faylni o'chirsa, faqat uning nomi yo'qoladi: ma'lumot ombordagi nom orqali diskda qoladi va tiklanadi.
/// Hard link nusxa emas, shuning uchun qo'shimcha joy olmaydi; faqat bitta disk ichida ishlaydi.
/// Cheklov: faylning ichi joyida o'zgartirilsa, ombordagi nom ham o'sha o'zgargan faylni ko'rsatadi.
/// Fayl tizimiga bog'liq amallar (link yaratish, fayl identifikatori) tashqaridan beriladi, shuning uchun
/// bu sinf istalgan OT da sinaladi.
/// </summary>
public sealed class RecycleVault : IDisposable
{
    public delegate bool LinkFunc(string newLinkPath, string existingFile);

    private const int MaxReplacedPerFile = 3;
    private const int ReplacedDays = 7;

    private static readonly StringComparison Cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly StringComparer Comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly object _lock = new();
    private readonly string _indexFile;
    private readonly Func<string, string?> _vaultDirFor;
    private readonly LinkFunc _createLink;
    private readonly Func<string, string?> _identity;
    private readonly Action<string> _log;
    private readonly Dictionary<string, VaultEntry> _live = new(Comparer);
    private readonly List<VaultEntry> _deleted = new();
    private readonly HashSet<string> _pending = new(Comparer);
    private readonly List<FileSystemWatcher> _watchers = new();
    private List<string> _roots = new();
    private string _rootsKey = "";
    private int _days = 30;
    private long _maxBytes = 10L * 1024 * 1024 * 1024;
    private bool _dirty;
    private bool _changed;
    private bool _needsScan;

    /// <summary>Korzinka tarkibi o'zgardi (fayl tushdi, tiklandi yoki tozalandi).</summary>
    public event Action? Changed;

    /// <summary>Sinovda vaqtni surish uchun.</summary>
    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <param name="indexFile">Kuzatuv ro'yxati saqlanadigan JSON fayl.</param>
    /// <param name="vaultDirFor">Fayl yo'li bo'yicha o'sha diskdagi ombor papkasi; qo'llab bo'lmasa null.</param>
    /// <param name="createLink">Mavjud faylga yangi nom (hard link) yaratadi.</param>
    /// <param name="fileIdentity">Faylning disk ichidagi yagona identifikatori (ikki nom bitta faylmi, shuni bilish uchun).</param>
    public RecycleVault(string indexFile, Func<string, string?> vaultDirFor, LinkFunc createLink, Func<string, string?> fileIdentity, Action<string>? log = null)
    {
        _indexFile = indexFile;
        _vaultDirFor = vaultDirFor;
        _createLink = createLink;
        _identity = fileIdentity;
        _log = log ?? (_ => { });
        Load();
    }

    // ---------- Sozlash ----------

    /// <summary>Kuzatiladigan papkalar va saqlash qoidalarini o'rnatadi. Bir xil qiymat bilan qayta chaqirish arzon.</summary>
    public void Configure(IEnumerable<string> roots, int retentionDays, long maxBytes)
    {
        var wanted = roots.Select(NormalizeDir).Where(r => r.Length > 0 && Directory.Exists(r)).Distinct(Comparer).OrderBy(r => r, Comparer).ToList();
        Run(() =>
        {
            _days = Math.Max(1, retentionDays);
            _maxBytes = Math.Max(0, maxBytes);
            var key = string.Join("|", wanted);
            if (key == _rootsKey) return;
            _rootsKey = key;
            _roots = wanted;

            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers.Clear();

            // Kuzatuvdan chiqqan papkalardagi fayllarning ombordagi nomlari kerak emas (fayllarning o'zi joyida qoladi).
            foreach (var entry in _live.Values.Where(e => !IsTracked(e.OriginalPath)).ToList())
            {
                _live.Remove(entry.OriginalPath);
                DeleteVaultFile(entry);
                _dirty = true;
            }

            foreach (var root in wanted)
            {
                try
                {
                    var watcher = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 64 * 1024,
                    };
                    watcher.Created += (_, e) => Run(() => OnCreated(e.FullPath));
                    watcher.Changed += (_, e) => Run(() => OnChanged(e.FullPath));
                    watcher.Deleted += (_, e) => Run(() => OnDeleted(e.FullPath));
                    watcher.Renamed += (_, e) => Run(() => OnRenamed(e.OldFullPath, e.FullPath));
                    watcher.Error += (_, _) => { lock (_lock) _needsScan = true; };
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    _log($"Papkani kuzatib bo'lmadi: {root}: {ex.Message}");
                }
            }
            ReconcileCore(deep: true);
        });
    }

    /// <summary>
    /// Davriy tekshiruv. Yengil: yo'qolgan fayllarni topadi va saqlash muddatini qo'llaydi.
    /// Chuqur: papkalarni qayta ko'zdan kechiradi va ustidan yozilgan fayllarni aniqlaydi (kuzatuvchi hodisani o'tkazib yuborgan bo'lsa).
    /// </summary>
    public void Reconcile(bool deep) => Run(() => ReconcileCore(deep));

    private void ReconcileCore(bool deep)
    {
        if (_needsScan)
        {
            deep = true;
            _needsScan = false;
        }
        foreach (var entry in _live.Values.ToList())
        {
            if (!File.Exists(entry.OriginalPath)) MoveToDeleted(entry, "deleted");
            else if (deep && IsReplaced(entry)) { MoveToDeleted(entry, "replaced"); TrackFile(entry.OriginalPath); }
        }
        foreach (var path in _pending.ToList()) TrackFile(path);
        if (deep) foreach (var root in _roots) ScanDirectory(root);
        ApplyRetention();
        if (_dirty) Save();
    }

    // ---------- Korzinka bilan ishlash ----------

    public RecycleReport Report(int maxEntries = 300)
    {
        lock (_lock)
        {
            return new RecycleReport
            {
                TotalCount = _deleted.Count,
                TotalBytes = _deleted.Sum(e => e.Size),
                Entries = _deleted
                    .OrderByDescending(e => e.DeletedAtUtc)
                    .Take(maxEntries)
                    .Select(e => new RecycleReportEntry
                    {
                        Id = e.Id,
                        // Server sxemasidagi uzunlik chegaralari: 260 va 400 belgi.
                        Name = Truncate(Path.GetFileName(e.OriginalPath), 260),
                        Dir = Truncate(Path.GetDirectoryName(e.OriginalPath) ?? "", 400),
                        Size = e.Size,
                        DeletedAt = (e.DeletedAtUtc ?? UtcNow()).ToString("yyyy-MM-ddTHH:mm:ssZ"),
                        Kind = e.Kind == "replaced" ? "replaced" : "deleted",
                    })
                    .ToList(),
            };
        }
    }

    /// <summary>Faylni avvalgi joyiga qaytaradi. O'sha nomda fayl bo'lsa, nomiga "(tiklangan)" qo'shiladi.</summary>
    public (bool Ok, string Message) Restore(string id)
    {
        (bool, string) result = (false, "Fayl korzinkada topilmadi.");
        Run(() =>
        {
            var entry = _deleted.FirstOrDefault(e => e.Id == id);
            if (entry is null) return;
            if (!File.Exists(entry.VaultPath))
            {
                _deleted.Remove(entry);
                _dirty = _changed = true;
                result = (false, "Fayl omborda topilmadi.");
                return;
            }
            var target = UniquePath(entry.OriginalPath);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result = (false, $"Papkani yaratib bo'lmadi: {ex.Message}");
                return;
            }
            if (!_createLink(target, entry.VaultPath))
            {
                result = (false, "Faylni tiklab bo'lmadi.");
                return;
            }
            _deleted.Remove(entry);
            entry.OriginalPath = target;
            entry.DeletedAtUtc = null;
            entry.Kind = "";
            entry.TempOf = null;
            _live[target] = entry;
            _dirty = _changed = true;
            Save();
            result = (true, target);
        });
        return result;
    }

    /// <summary>Faylni korzinkadan butunlay o'chiradi (qaytarib bo'lmaydi).</summary>
    public bool Purge(string id)
    {
        var done = false;
        Run(() =>
        {
            var entry = _deleted.FirstOrDefault(e => e.Id == id);
            if (entry is null) return;
            PurgeEntry(entry);
            Save();
            done = true;
        });
        return done;
    }

    public int Empty()
    {
        var count = 0;
        Run(() =>
        {
            count = _deleted.Count;
            foreach (var entry in _deleted.ToList()) PurgeEntry(entry);
            Save();
        });
        return count;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers.Clear();
            if (_dirty) Save();
        }
    }

    // ---------- Fayl tizimi hodisalari (hammasi _lock ostida) ----------

    private void OnCreated(string path)
    {
        if (Directory.Exists(path)) ScanDirectory(path); // Ichida fayllari bor papka ko'chirib kelingan bo'lishi mumkin.
        else TrackFile(path);
    }

    private void OnChanged(string path)
    {
        // Kuzatilayotgan fayl uchun hech narsa qilinmaydi; faqat hali ulanmagan (band bo'lgan) fayl qayta uriniladi.
        if (!_live.ContainsKey(path) && File.Exists(path)) TrackFile(path);
    }

    private void OnDeleted(string path)
    {
        _pending.Remove(path);
        if (_live.TryGetValue(path, out var entry))
        {
            MoveToDeleted(entry, "deleted");
            return;
        }
        // Papka o'chirilgan bo'lishi mumkin: ichidagi barcha fayllar korzinkaga tushadi.
        var prefix = path + Path.DirectorySeparatorChar;
        foreach (var inside in _live.Values.Where(e => e.OriginalPath.StartsWith(prefix, Cmp)).ToList()) MoveToDeleted(inside, "deleted");
    }

    private void OnRenamed(string oldPath, string newPath)
    {
        _pending.Remove(oldPath);
        if (Directory.Exists(newPath))
        {
            var prefix = oldPath + Path.DirectorySeparatorChar;
            foreach (var inside in _live.Values.Where(e => e.OriginalPath.StartsWith(prefix, Cmp)).ToList())
            {
                _live.Remove(inside.OriginalPath);
                inside.OriginalPath = newPath + Path.DirectorySeparatorChar + inside.OriginalPath[prefix.Length..];
                _live[inside.OriginalPath] = inside;
            }
            _dirty = true;
            ScanDirectory(newPath);
            return;
        }

        // Windows ustidan yozishni ikki hodisa qilib beradi: avval eski fayl "o'chirildi", keyin nom o'zgardi.
        // Shu yo'lda hozirgina "o'chirilgan" deb yozilgan fayl aslida ustidan yozilgan eski versiya.
        if (!IsIgnored(newPath)) PromoteRecentDelete(newPath);

        // Yangi nom ustida boshqa fayl turgan bo'lsa, u ustidan yozildi: eski versiya korzinkaga tushadi.
        if (_live.TryGetValue(newPath, out var overwritten) && IsReplaced(overwritten)) MoveToDeleted(overwritten, "replaced");

        if (_live.Remove(oldPath, out var entry))
        {
            // Ko'p dasturlar saqlashda asl faylni vaqtinchalik nomga o'tkazib, keyin o'chiradi: asl yo'lni eslab qolamiz.
            if (IsIgnored(newPath) && !IsIgnored(oldPath)) entry.TempOf ??= oldPath;
            else if (!IsIgnored(newPath)) entry.TempOf = null;
            entry.OriginalPath = newPath;
            _live[newPath] = entry;
            _dirty = true;
        }
        else
        {
            TrackFile(newPath);
        }
    }

    private void TrackFile(string path)
    {
        if (IsIgnored(path) || !IsTracked(path))
        {
            _pending.Remove(path);
            return;
        }
        if (!File.Exists(path))
        {
            _pending.Remove(path);
            return;
        }
        if (_live.TryGetValue(path, out var existing))
        {
            if (!IsReplaced(existing))
            {
                _pending.Remove(path);
                return;
            }
            MoveToDeleted(existing, "replaced");
        }
        var vaultDir = _vaultDirFor(path);
        if (vaultDir is null) return;
        var id = Guid.NewGuid().ToString("N");
        var vaultPath = Path.Combine(vaultDir, id);
        if (!_createLink(vaultPath, path))
        {
            _pending.Add(path); // Fayl hozir band bo'lishi mumkin: keyingi tekshiruvda qayta uriniladi.
            return;
        }
        _pending.Remove(path);
        _live[path] = new VaultEntry { Id = id, OriginalPath = path, VaultPath = vaultPath, Size = SafeLength(path), TrackedAtUtc = UtcNow() };
        _dirty = true;
    }

    private void ScanDirectory(string directory)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in Directory.EnumerateFiles(directory, "*", options))
            {
                if (!_live.ContainsKey(file)) TrackFile(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"Papkani o'qib bo'lmadi: {directory}: {ex.Message}");
        }
    }

    /// <summary>Kuzatilgan yo'ldagi fayl endi boshqa fayl ekanini (ustidan yozilganini) aniqlaydi.</summary>
    private bool IsReplaced(VaultEntry entry)
    {
        var current = _identity(entry.OriginalPath);
        var stored = _identity(entry.VaultPath);
        return current is not null && stored is not null && current != stored;
    }

    private void MoveToDeleted(VaultEntry entry, string kind)
    {
        _live.Remove(entry.OriginalPath);
        _dirty = true;
        if (!File.Exists(entry.VaultPath)) return;
        if (entry.TempOf is not null)
        {
            // Vaqtinchalik nom ostida o'chirilgan: aslida bu saqlashdan oldingi versiya.
            entry.OriginalPath = entry.TempOf;
            entry.TempOf = null;
            kind = "replaced";
        }
        entry.Size = SafeLength(entry.VaultPath);
        if (entry.Size == 0)
        {
            DeleteVaultFile(entry); // Bo'sh faylni saqlashning ma'nosi yo'q.
            return;
        }
        entry.DeletedAtUtc = UtcNow();
        entry.Kind = kind;
        _deleted.Add(entry);
        _changed = true;

        if (kind == "replaced") TrimReplaced(entry.OriginalPath);
    }

    private void PromoteRecentDelete(string path)
    {
        var now = UtcNow();
        var entry = _deleted.LastOrDefault(e => e.Kind == "deleted" && e.OriginalPath.Equals(path, Cmp)
                                                && e.DeletedAtUtc is { } at && (now - at).Duration() < TimeSpan.FromSeconds(5));
        if (entry is null) return;
        entry.Kind = "replaced";
        _dirty = _changed = true;
        TrimReplaced(path);
    }

    private void TrimReplaced(string path)
    {
        var versions = _deleted.Where(e => e.Kind == "replaced" && e.OriginalPath.Equals(path, Cmp)).OrderByDescending(e => e.DeletedAtUtc).Skip(MaxReplacedPerFile).ToList();
        foreach (var old in versions) PurgeEntry(old);
    }

    private void ApplyRetention()
    {
        var now = UtcNow();
        foreach (var entry in _deleted.ToList())
        {
            var days = entry.Kind == "replaced" ? Math.Min(_days, ReplacedDays) : _days;
            if (entry.DeletedAtUtc is { } at && now - at > TimeSpan.FromDays(days)) PurgeEntry(entry);
        }
        var total = _deleted.Sum(e => e.Size);
        foreach (var entry in _deleted.OrderBy(e => e.DeletedAtUtc).ToList())
        {
            if (total <= _maxBytes) break;
            total -= entry.Size;
            PurgeEntry(entry);
        }
    }

    private void PurgeEntry(VaultEntry entry)
    {
        DeleteVaultFile(entry);
        _deleted.Remove(entry);
        _dirty = _changed = true;
    }

    private void DeleteVaultFile(VaultEntry entry)
    {
        try
        {
            if (!File.Exists(entry.VaultPath)) return;
            var attributes = File.GetAttributes(entry.VaultPath);
            if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(entry.VaultPath, attributes & ~FileAttributes.ReadOnly);
            File.Delete(entry.VaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"Ombordagi faylni o'chirib bo'lmadi: {entry.VaultPath}: {ex.Message}");
        }
    }

    // ---------- Yordamchilar ----------

    /// <summary>Amalni qulf ostida bajaradi; korzinka o'zgargan bo'lsa, qulfdan chiqqach xabar beradi.</summary>
    private void Run(Action action)
    {
        bool fire;
        lock (_lock)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log($"Korzinka amali bajarilmadi: {ex.Message}");
            }
            fire = _changed;
            _changed = false;
        }
        if (fire) Changed?.Invoke();
    }

    private bool IsTracked(string path) => _roots.Any(root => path.StartsWith(root + Path.DirectorySeparatorChar, Cmp));

    /// <summary>Dasturlarning vaqtinchalik va xizmat fayllari kuzatilmaydi.</summary>
    private static bool IsIgnored(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("~$", StringComparison.Ordinal)
               || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
               || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
               || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static string NormalizeDir(string path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(path) ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"')));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "";
        }
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var n = 1; ; n++)
        {
            var candidate = Path.Combine(dir, n == 1 ? $"{name} (tiklangan){ext}" : $"{name} (tiklangan {n}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    /// <summary>Hajmni fayl ochib o'qiydi: NTFS da boshqa nom orqali ko'rilgan hajm eskirgan bo'lishi mumkin.</summary>
    private static long SafeLength(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return stream.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                return new FileInfo(path).Length;
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_indexFile)) return;
            var index = Json.Deserialize<Index>(File.ReadAllText(_indexFile));
            foreach (var entry in index?.Entries ?? new List<VaultEntry>())
            {
                if (entry.Id.Length == 0 || !File.Exists(entry.VaultPath)) continue;
                if (entry.DeletedAtUtc is null) _live[entry.OriginalPath] = entry;
                else _deleted.Add(entry);
            }
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            _log($"Korzinka ro'yxati o'qilmadi: {ex.Message}");
        }
    }

    private void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_indexFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _indexFile + ".tmp";
            File.WriteAllText(tmp, Json.Serialize(new Index { Entries = _live.Values.Concat(_deleted).ToList() }));
            File.Move(tmp, _indexFile, overwrite: true);
            _dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"Korzinka ro'yxati yozilmadi: {ex.Message}");
        }
    }

    private sealed class Index
    {
        public List<VaultEntry> Entries { get; set; } = new();
    }
}
