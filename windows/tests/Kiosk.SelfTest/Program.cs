// Kiosk.Core uchun tashqi kutubxonasiz o'z-o'zini tekshirish dasturi.
//   dotnet run --project tests/Kiosk.SelfTest
// Ixtiyoriy, server va imzolash vositasi bilan moslikni tekshirish uchun:
//   --pin <pin> <xesh>                 server yaratgan PIN xeshi shu PIN ga mos kelishi kerak
//   --verify <fayl> <imzo> <pem-fayl>  sign-release.mjs imzosi qabul qilinishi kerak
using System.Security.Cryptography;
using Kiosk.Core;

var failed = 0;
void Check(string name, bool ok)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}");
    if (!ok) failed++;
}

// ---- PIN ----
var hash = PinCrypto.Hash("4821");
Check("PIN: to'g'ri kod qabul qilinadi", PinCrypto.Verify("4821", hash));
Check("PIN: noto'g'ri kod rad etiladi", !PinCrypto.Verify("4822", hash));
Check("PIN: bo'sh yoki buzilgan xesh rad etiladi", !PinCrypto.Verify("4821", null) && !PinCrypto.Verify("4821", "1234") && !PinCrypto.Verify("4821", "@@:@@"));

// ---- Jarayon qoidalari ----
var policy = new Policy
{
    AllowedApps =
    {
        new AllowedApp { Id = "kassa", Name = "Kassa", Path = @"C:\Apps\Kassa\kassa.exe" },
        new AllowedApp { Id = "calc", Name = "Kalkulyator", Path = @"C:\Windows\System32\calc.exe" },
        new AllowedApp { Id = "root", Name = "Ildizdagi", Path = @"D:\tool.exe" },
        new AllowedApp { Id = "user", Name = "Profilda", Path = @"C:\Users\kiosk\Desktop\app.exe" },
        new AllowedApp { Id = "chrome", Name = "Brauzer", Path = "\"C:/Program Files/Google/Chrome/Application/chrome.exe\"" },
    },
    ExtraAllowedPaths = { @"C:\Program Files\Printer\", @"C:\Tools\scan.exe" },
};
var rules = new ProcessRules(policy, @"C:\Program Files\TimKiosk", @"C:\Windows");

Check("ruxsat etilgan dastur ochiladi", rules.IsAllowed(@"C:\Apps\Kassa\kassa.exe"));
Check("katta-kichik harf farq qilmaydi", rules.IsAllowed(@"c:\apps\kassa\KASSA.EXE"));
Check("dastur papkasidagi yordamchi jarayon ochiladi", rules.IsAllowed(@"C:\Apps\Kassa\bin\helper.exe"));
Check("qo'shni papkadagi dastur yopiladi", !rules.IsAllowed(@"C:\Apps\Boshqa\x.exe"));
Check("o'xshash nomli papka aldamaydi", !rules.IsAllowed(@"C:\Apps\Kassa2\x.exe"));
Check("System32 dagi ruxsat etilgan dastur ochiladi", rules.IsAllowed(@"C:\Windows\System32\calc.exe"));
Check("System32 dagi boshqa dastur (cmd) yopiladi", !rules.IsAllowed(@"C:\Windows\System32\cmd.exe"));
Check("powershell yopiladi", !rules.IsAllowed(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"));
Check("regedit va explorer yopiladi", !rules.IsAllowed(@"C:\Windows\regedit.exe") && !rules.IsAllowed(@"C:\Windows\explorer.exe"));
Check("Task Manager yopiladi", !rules.IsAllowed(@"C:\Windows\System32\Taskmgr.exe"));
Check("tizim jarayonlari (sihost, ctfmon, dwm) ishlaydi", rules.IsAllowed(@"C:\Windows\System32\sihost.exe") && rules.IsAllowed(@"C:\Windows\System32\ctfmon.exe") && rules.IsAllowed(@"C:\Windows\System32\dwm.exe"));
Check("tizim jarayoni nomi Windows papkasidan tashqarida ishlamaydi", !rules.IsAllowed(@"C:\Temp\svchost.exe"));
Check("disk ildizidagi dastur butun diskni ochmaydi", rules.IsAllowed(@"D:\tool.exe") && !rules.IsAllowed(@"D:\Games\game.exe"));
Check("profildagi dastur butun profilni ochmaydi", rules.IsAllowed(@"C:\Users\kiosk\Desktop\app.exe") && !rules.IsAllowed(@"C:\Users\kiosk\Downloads\virus.exe"));
Check("qo'shtirnoq va / belgili yo'l tushuniladi", rules.IsAllowed(@"C:\Program Files\Google\Chrome\Application\chrome.exe"));
Check("Chrome papkasi Program Files ni ochmaydi", !rules.IsAllowed(@"C:\Program Files\Other\other.exe"));
Check("qo'shimcha papka ichidagi dastur ochiladi", rules.IsAllowed(@"C:\Program Files\Printer\spool\p.exe"));
Check("qo'shimcha aniq fayl ochiladi, yonidagisi yo'q", rules.IsAllowed(@"C:\Tools\scan.exe") && !rules.IsAllowed(@"C:\Tools\other.exe"));
Check("kioskning o'z dasturlari ishlaydi", rules.IsAllowed(@"C:\Program Files\TimKiosk\Shell\Kiosk.Shell.exe"));
Check("WebView2 ishlaydi", rules.IsAllowed(@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\131.0\msedgewebview2.exe"));
Check("yo'li noma'lum jarayonga tegilmaydi", rules.IsAllowed(""));
Check("FindApp yordamchi jarayonni dasturiga bog'laydi", rules.FindApp(@"C:\Apps\Kassa\bin\helper.exe")?.Id == "kassa");
Check("FindApp begona jarayon uchun null", rules.FindApp(@"C:\Windows\System32\cmd.exe") is null);

// ---- Versiya ----
Check("1.10.0 > 1.2.0", UpdateVerifier.CompareVersions("1.10.0", "1.2.0") > 0);
Check("1.2.0 = 1.2.0+abc", UpdateVerifier.CompareVersions("1.2.0", "1.2.0+abc") == 0);
Check("0.9.9 < 1.0.0", UpdateVerifier.CompareVersions("0.9.9", "1.0.0") < 0);

// ---- Imzo ----
var tmp = Path.Combine(Path.GetTempPath(), $"kiosk-selftest-{Guid.NewGuid():N}.bin");
File.WriteAllBytes(tmp, RandomNumberGenerator.GetBytes(4096));
using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
{
    var pem = key.ExportSubjectPublicKeyInfoPem();
    var sig = Convert.ToBase64String(key.SignData(File.ReadAllBytes(tmp), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    Check("imzo: to'g'ri imzo qabul qilinadi", UpdateVerifier.VerifySignature(tmp, sig, pem));
    Check("imzo: bo'sh imzo rad etiladi", !UpdateVerifier.VerifySignature(tmp, "", pem));
    using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    Check("imzo: boshqa kalit rad etiladi", !UpdateVerifier.VerifySignature(tmp, sig, other.ExportSubjectPublicKeyInfoPem()));
    File.AppendAllText(tmp, "x");
    Check("imzo: o'zgartirilgan fayl rad etiladi", !UpdateVerifier.VerifySignature(tmp, sig, pem));
}
Check("sha256 64 belgili kichik hex", UpdateVerifier.Sha256Hex(tmp).Length == 64 && UpdateVerifier.Sha256Hex(tmp) == UpdateVerifier.Sha256Hex(tmp).ToLowerInvariant());
File.Delete(tmp);

// ---- JSON: server yuboradigan siyosat ----
var parsed = Json.Deserialize<Policy>("""{"companyName":"TIM","allowedApps":[{"id":"a","name":"A","path":"C:\\A\\a.exe","icon":"cash"}],"deleteMode":"recycle","recycleDays":14,"remoteAccess":"view","exitPinHash":null,"yangiMaydon":1}""");
Check("JSON: server siyosati o'qiladi, noma'lum maydon xalaqit bermaydi", parsed is { CompanyName: "TIM", DeleteMode: "recycle", RecycleDays: 14, RemoteAccess: "view", ExitPinHash: null } && parsed.AllowedApps[0].Icon == "cash");
Check("JSON: maydon kelmasa eng qattiq standart qoladi", Json.Deserialize<Policy>("{}") is { DeleteMode: "block", RemoteAccess: "control", RecycleDays: 30 });

Check("JSON: logo va fon rasmi ruxsati o'qiladi", Json.Deserialize<Policy>("""{"logo":"data:image/png;base64,AAAA","allowWallpaper":false}""") is { Logo: "data:image/png;base64,AAAA", AllowWallpaper: false }
    && Json.Deserialize<Policy>("{}") is { Logo: null, AllowWallpaper: true });

// ---- Dastur yo'lini qidirish (excel.exe -> haqiqiy yo'l) ----
{
    var disk = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE",
        @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
        @"C:\Users\kiosk\AppData\Roaming\Telegram Desktop\Telegram.exe",
        @"D:\Soft\Word\WINWORD.EXE",
    };
    var registry = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["winword.exe"] = "\"D:\\Soft\\Word\\WINWORD.EXE\"",
        ["powerpnt.exe"] = @"C:\Yoq\POWERPNT.EXE", // Registrda bor, diskda yo'q.
    };
    var resolver = new AppResolver(disk.Contains, name => registry.GetValueOrDefault(name),
        new[] { @"C:\Program Files", @"C:\Program Files (x86)", "" }, @"C:\Users\kiosk");
    Check("qidiruv: to'liq yo'l o'z holicha qoladi", resolver.Resolve(@"C:\Apps\Kassa\kassa.exe") == @"C:\Apps\Kassa\kassa.exe");
    Check("qidiruv: registrdagi yo'l (qo'shtirnoq bilan) topiladi", resolver.Resolve("winword.exe") == @"D:\Soft\Word\WINWORD.EXE");
    Check("qidiruv: Office papkasidan topiladi", resolver.Resolve("excel.exe") == @"C:\Program Files\Microsoft Office\root\Office16\excel.exe");
    Check("qidiruv: 32 bitli Program Files dan topiladi", resolver.Resolve("chrome.exe") == @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe");
    Check("qidiruv: kiosk profilidagi Telegram topiladi", resolver.Resolve("telegram.exe") == @"C:\Users\kiosk\AppData\Roaming\Telegram Desktop\telegram.exe");
    Check("qidiruv: o'rnatilmagan dastur null", resolver.Resolve("powerpnt.exe") is null && resolver.Resolve("nomalum.exe") is null && resolver.Resolve("") is null);

    var defaults = new Policy
    {
        ExitPinHash = "x:y",
        AllowedApps =
        {
            new AllowedApp { Id = "excel", Name = "Excel", Path = "excel.exe" },
            new AllowedApp { Id = "powerpoint", Name = "PowerPoint", Path = "powerpnt.exe" },
            new AllowedApp { Id = "telegram", Name = "Telegram", Path = "telegram.exe" },
        },
    };
    var applied = resolver.Apply(defaults);
    Check("qidiruv: siyosatda faqat topilgan dasturlar qoladi, qolgan sozlamalar saqlanadi",
        applied.AllowedApps.Select(a => a.Id).SequenceEqual(new[] { "excel", "telegram" }) && applied.ExitPinHash == "x:y" && defaults.AllowedApps.Count == 3);
    var resolvedRules = new ProcessRules(applied, @"C:\Program Files\TimKiosk", @"C:\Windows");
    Check("qidiruv: topilgan dastur va uning yordamchi jarayonlari ishlaydi",
        resolvedRules.IsAllowed(@"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE")
        && resolvedRules.IsAllowed(@"C:\Program Files\Microsoft Office\root\Office16\MSOSYNC.EXE")
        && resolvedRules.IsAllowed(@"C:\Users\kiosk\AppData\Roaming\Telegram Desktop\Updater.exe")
        && !resolvedRules.IsAllowed(@"C:\Program Files\Microsoft Office\root\Office16\..\..\..\boshqa.exe".Replace(@"root\Office16\..\..\..\", ""))
        && !resolvedRules.IsAllowed(@"C:\Users\kiosk\Downloads\virus.exe"));
}

// ---- "Windows ish stoli" rejimi ----
{
    var app = new AllowedApp { Id = "a", Name = "A", Path = @"C:\Apps\A\a.exe" };
    var kioskRules = new ProcessRules(new Policy { AllowedApps = { app } }, @"C:\Program Files\TimKiosk", @"C:\Windows");
    var desktopRules = new ProcessRules(new Policy { ShellMode = "desktop", AllowedApps = { app } }, @"C:\Program Files\TimKiosk", @"C:\Windows");
    Check("ish stoli: kiosk rejimida Explorer yopiladi, ish stoli rejimida ishlaydi",
        !kioskRules.IsAllowed(@"C:\Windows\explorer.exe") && desktopRules.IsAllowed(@"C:\Windows\explorer.exe"));
    Check("ish stoli: ruxsatsiz dastur va tizim vositalari baribir yopiladi",
        !desktopRules.IsAllowed(@"C:\Windows\System32\cmd.exe") && !desktopRules.IsAllowed(@"C:\Windows\regedit.exe")
        && !desktopRules.IsAllowed(@"C:\Windows\System32\Taskmgr.exe") && !desktopRules.IsAllowed(@"C:\Apps\Boshqa\x.exe")
        && !desktopRules.IsAllowed(@"C:\Users\kiosk\Downloads\explorer.exe") && desktopRules.IsAllowed(@"C:\Apps\A\a.exe"));
    Check("ish stoli: rejim JSON dan o'qiladi, kelmasa kiosk", Json.Deserialize<Policy>("""{"shellMode":"desktop"}""")!.ShellMode == "desktop" && Json.Deserialize<Policy>("{}")!.ShellMode == "kiosk");
}

// ---- Yorliq (.lnk) o'qish ----
{
    static byte[] Lnk(string target, bool unicode, bool withIdList, bool local = true)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0x4C);
        w.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
        w.Write((uint)((withIdList ? 1 : 0) | 2)); // HasLinkTargetIDList, HasLinkInfo
        w.Write(new byte[76 - 24]);
        if (withIdList)
        {
            w.Write((ushort)6);
            w.Write(new byte[] { 4, 0, 1, 2, 0, 0 });
        }
        var ansi = System.Text.Encoding.Latin1.GetBytes(target + "\0");
        var wide = System.Text.Encoding.Unicode.GetBytes(target + "\0");
        var header = unicode ? 0x24 : 0x1C;
        var size = header + ansi.Length + 1 + (unicode ? wide.Length + 2 : 0);
        w.Write(size);
        w.Write(header);
        w.Write((uint)(local ? 1 : 2));
        w.Write(0);                          // VolumeIDOffset
        w.Write(header);                     // LocalBasePathOffset
        w.Write(0);                          // CommonNetworkRelativeLinkOffset
        w.Write(header + ansi.Length);       // CommonPathSuffixOffset (bo'sh satr)
        if (unicode)
        {
            w.Write(header + ansi.Length + 1);               // LocalBasePathOffsetUnicode
            w.Write(header + ansi.Length + 1 + wide.Length); // CommonPathSuffixOffsetUnicode
        }
        w.Write(ansi);
        w.Write((byte)0);
        if (unicode)
        {
            w.Write(wide);
            w.Write((ushort)0);
        }
        w.Write(new byte[8]); // Keyingi bo'limlar (bizga kerak emas).
        return ms.ToArray();
    }
    Check("lnk: oddiy yorliq o'qiladi", LnkReader.ReadTarget(Lnk(@"C:\Program Files\App\app.exe", unicode: false, withIdList: true)) == @"C:\Program Files\App\app.exe");
    Check("lnk: Unicode yo'l o'qiladi", LnkReader.ReadTarget(Lnk(@"D:\Дастурлар\Ҳисоб\app.exe", unicode: true, withIdList: false)) == @"D:\Дастурлар\Ҳисоб\app.exe");
    Check("lnk: lokal bo'lmagan yoki buzilgan yorliq null", LnkReader.ReadTarget(Lnk(@"C:\a.exe", false, true, local: false)) is null
        && LnkReader.ReadTarget(new byte[10]) is null && LnkReader.ReadTarget(Lnk(@"C:\a.exe", false, true)[..90]) is null);
}

// ---- Korzinka (hard link ombori) ----
{
    var work = Path.Combine(Path.GetTempPath(), $"kiosk-vault-{Guid.NewGuid():N}");
    var root = Path.Combine(work, "data");
    var vaultDir = Path.Combine(work, "vault");
    var index = Path.Combine(work, "index.json");
    Directory.CreateDirectory(Path.Combine(root, "sub"));
    Directory.CreateDirectory(vaultDir);

    // Windows da haqiqiy fayl identifikatori; boshqa tizimlarda (sinov) inode raqami.
    string? Identity(string path)
    {
        if (OperatingSystem.IsWindows()) return NativeLinks.FileIdentity(path);
        if (!File.Exists(path)) return null;
        using var stat = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("stat") { ArgumentList = { "-c", "%d:%i", path }, RedirectStandardOutput = true })!;
        var output = stat.StandardOutput.ReadToEnd().Trim();
        stat.WaitForExit();
        return stat.ExitCode == 0 ? output : null;
    }
    bool WaitFor(Func<bool> condition, int ms = 4000)
    {
        for (var waited = 0; waited < ms; waited += 50)
        {
            if (condition()) return true;
            Thread.Sleep(50);
        }
        return condition();
    }
    RecycleVault NewVault() => new(index, _ => vaultDir, NativeLinks.CreateHardLink, Identity);
    string P(params string[] parts) => Path.Combine(new[] { root }.Concat(parts).ToArray());
    RecycleReportEntry? Find(RecycleVault v, string name, string kind = "deleted") => v.Report().Entries.FirstOrDefault(e => e.Name == name && e.Kind == kind);

    File.WriteAllText(P("a.txt"), "birinchi");
    File.WriteAllText(P("sub", "b.txt"), "ikkinchi");
    File.WriteAllText(P("~$lock.docx"), "vaqtinchalik");

    var vault = NewVault();
    var changes = 0;
    vault.Changed += () => Interlocked.Increment(ref changes);
    vault.Configure(new[] { root }, 30, 1024 * 1024);
    Check("korzinka: mavjud fayllar omborga ulanadi, vaqtinchalik fayllar yo'q", Directory.GetFiles(vaultDir).Length == 2 && vault.Report().TotalCount == 0);

    File.Delete(P("a.txt"));
    Check("korzinka: o'chirilgan fayl korzinkaga tushadi", WaitFor(() => Find(vault, "a.txt") is not null));
    var deleted = Find(vault, "a.txt");
    Check("korzinka: hajm va papka to'g'ri, xabar berildi", deleted is { Size: 8 } && deleted.Dir == root && changes > 0);
    Check("korzinka: ma'lumot diskda saqlangan", Directory.GetFiles(vaultDir).Any(f => File.ReadAllText(f) == "birinchi"));

    var restored = vault.Restore(deleted!.Id);
    Check("korzinka: tiklash faylni joyiga qaytaradi", restored.Ok && File.Exists(P("a.txt")) && File.ReadAllText(P("a.txt")) == "birinchi" && vault.Report().TotalCount == 0);
    Check("korzinka: noma'lum identifikator tiklanmaydi", !vault.Restore("yoq").Ok);

    // Joyida o'zgartirilgan fayl: o'chirilganda oxirgi holati tiklanadi.
    File.AppendAllText(P("a.txt"), "+qo'shimcha");
    File.Delete(P("a.txt"));
    Check("korzinka: tiklangan fayl qayta o'chirilsa yana tushadi", WaitFor(() => Find(vault, "a.txt") is not null));
    File.WriteAllText(P("a.txt"), "yangi fayl");
    WaitFor(() => Directory.GetFiles(vaultDir).Length == 3);
    var again = vault.Restore(Find(vault, "a.txt")!.Id);
    Check("korzinka: nom band bo'lsa '(tiklangan)' qo'shiladi", again.Ok && again.Message.EndsWith("a (tiklangan).txt") && File.ReadAllText(again.Message) == "birinchi+qo'shimcha");

    // Papka butunlay o'chirilsa, ichidagi fayllar saqlanadi.
    Directory.Delete(P("sub"), recursive: true);
    Check("korzinka: o'chirilgan papkadagi fayl saqlanadi", WaitFor(() => Find(vault, "b.txt") is not null));
    Check("korzinka: tiklashda papka qayta yaratiladi", vault.Restore(Find(vault, "b.txt")!.Id).Ok && File.ReadAllText(P("sub", "b.txt")) == "ikkinchi");

    // Ustidan yozish (vaqtinchalik fayl -> nomini o'zgartirish): eski versiya saqlanadi.
    File.WriteAllText(P("yangi.tmp"), "ikkinchi versiya");
    File.Move(P("yangi.tmp"), P("a.txt"), overwrite: true);
    Check("korzinka: ustidan yozilgan faylning eski versiyasi saqlanadi", WaitFor(() => Find(vault, "a.txt", "replaced") is not null));
    File.Delete(P("a.txt"));
    Check("korzinka: yangi versiya ham o'chirilganda saqlanadi", WaitFor(() => Find(vault, "a.txt") is not null)
        && Directory.GetFiles(vaultDir).Any(f => File.ReadAllText(f) == "ikkinchi versiya"));

    // Windows tartibi: ustidan yozishda avval "o'chirildi", keyin "nomi o'zgardi" hodisasi keladi.
    File.WriteAllText(P("c.txt"), "c eski");
    WaitFor(() => Directory.GetFiles(vaultDir).Any(f => File.ReadAllText(f) == "c eski"));
    File.WriteAllText(P("c.tmp"), "c yangi");
    File.Delete(P("c.txt"));
    File.Move(P("c.tmp"), P("c.txt"));
    Check("korzinka: o'chirish + nom o'zgartirish ham 'ustidan yozildi' deb belgilanadi",
        WaitFor(() => Find(vault, "c.txt", "replaced") is not null) && Find(vault, "c.txt") is null && File.ReadAllText(P("c.txt")) == "c yangi");

    // Word uslubidagi saqlash: asl -> vaqtinchalik nom, yangi -> asl nom, vaqtinchalik o'chiriladi.
    File.WriteAllText(P("hujjat.docx"), "eski matn");
    WaitFor(() => Directory.GetFiles(vaultDir).Any(f => File.ReadAllText(f) == "eski matn"));
    File.WriteAllText(P("~WRD0001.tmp"), "yangi matn");
    File.Move(P("hujjat.docx"), P("~WRL0002.tmp"));
    File.Move(P("~WRD0001.tmp"), P("hujjat.docx"));
    File.Delete(P("~WRL0002.tmp"));
    Check("korzinka: Word uslubidagi saqlashda eski versiya asl nomi bilan saqlanadi", WaitFor(() => Find(vault, "hujjat.docx", "replaced") is not null)
        && !vault.Report().Entries.Any(e => e.Name.EndsWith(".tmp")));

    var before = vault.Report().TotalCount;
    var victim = vault.Report().Entries[0];
    Check("korzinka: butunlay o'chirish ombordagi faylni ham o'chiradi", vault.Purge(victim.Id) && vault.Report().TotalCount == before - 1);

    // Agent ishlamay turganda o'chirilgan fayl ham keyingi ishga tushishda aniqlanadi.
    File.WriteAllText(P("oflayn.txt"), "agent o'chiq paytda o'chiriladi");
    WaitFor(() => Directory.GetFiles(vaultDir).Any(f => File.ReadAllText(f).StartsWith("agent")));
    vault.Reconcile(deep: false);
    vault.Dispose();
    File.Delete(P("oflayn.txt"));
    var vault2 = NewVault();
    vault2.Configure(new[] { root }, 30, 1024 * 1024);
    Check("korzinka: ro'yxat diskdan o'qiladi, oflayn o'chirish aniqlanadi", Find(vault2, "oflayn.txt") is not null && vault2.Report().TotalCount == before);

    // Saqlash muddati va joy chegarasi.
    vault2.UtcNow = () => DateTime.UtcNow.AddDays(8);
    vault2.Reconcile(deep: false);
    Check("korzinka: eski versiyalar 7 kundan keyin tozalanadi", !vault2.Report().Entries.Any(e => e.Kind == "replaced") && Find(vault2, "oflayn.txt") is not null);
    vault2.UtcNow = () => DateTime.UtcNow.AddDays(31);
    vault2.Reconcile(deep: false);
    Check("korzinka: 30 kundan keyin butunlay tozalanadi", vault2.Report().TotalCount == 0);

    vault2.UtcNow = () => DateTime.UtcNow;
    File.WriteAllBytes(P("katta1.bin"), new byte[700]);
    File.WriteAllBytes(P("katta2.bin"), new byte[700]);
    WaitFor(() => Directory.GetFiles(vaultDir).Count(f => new FileInfo(f).Length == 700) == 2);
    vault2.Configure(new[] { root }, 30, 1000); // 1000 bayt chegara
    File.Delete(P("katta1.bin"));
    WaitFor(() => Find(vault2, "katta1.bin") is not null);
    Thread.Sleep(20);
    File.Delete(P("katta2.bin"));
    WaitFor(() => Find(vault2, "katta2.bin") is not null);
    vault2.Reconcile(deep: false);
    Check("korzinka: joy chegarasidan oshsa eng eskisi o'chiriladi", Find(vault2, "katta1.bin") is null && Find(vault2, "katta2.bin") is not null);
    Check("korzinka: tozalash hammasini o'chiradi", vault2.Empty() == 1 && vault2.Report().TotalCount == 0);

    // Kuzatuvdan chiqarilgan papka: ombordagi nomlar olib tashlanadi, fayllarning o'zi qoladi.
    vault2.Configure(Array.Empty<string>(), 30, 1000);
    Check("korzinka: kuzatuv o'chirilganda ombor bo'shaydi, fayllar joyida", Directory.GetFiles(vaultDir).Length == 0 && File.Exists(P("hujjat.docx")));
    vault2.Dispose();
    Directory.Delete(work, recursive: true);
}

// ---- Tashqi moslik (ixtiyoriy) ----
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--pin" && i + 2 < args.Length)
    {
        Check("moslik: server yaratgan PIN xeshi", PinCrypto.Verify(args[i + 1], args[i + 2]) && !PinCrypto.Verify(args[i + 1] + "0", args[i + 2]));
        i += 2;
    }
    else if (args[i] == "--verify" && i + 3 < args.Length)
    {
        Check("moslik: sign-release.mjs imzosi", UpdateVerifier.VerifySignature(args[i + 1], args[i + 2], File.ReadAllText(args[i + 3])));
        i += 3;
    }
}

Console.WriteLine(failed == 0 ? "Hammasi o'tdi." : $"{failed} ta tekshiruv o'tmadi.");
return failed == 0 ? 0 : 1;
