using System.Diagnostics;
using Kiosk.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kiosk.Agent;

/// <summary>
/// Korzinka xizmati: siyosatda deleteMode = "recycle" bo'lsa, himoyalangan papkalardagi fayllarni
/// yashirin omborga hard link bilan ulab turadi (mantiq Kiosk.Core/RecycleVault da).
/// Ombor har bir diskning ildizida: X:\TimKiosk.Vault, faqat SYSTEM va Administrators kira oladi.
/// </summary>
public sealed class RecycleService : BackgroundService
{
    private const string VaultFolderName = "TimKiosk.Vault";

    private readonly AgentState _state;
    private readonly ILogger<RecycleService> _log;
    private readonly RecycleVault _vault;
    private readonly HashSet<string> _preparedVaults = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unsupportedLogged = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _reportDue = true;

    public RecycleService(AgentState state, ILogger<RecycleService> log)
    {
        _state = state;
        _log = log;
        _vault = new RecycleVault(Path.Combine(AgentOptions.DataDir, "recycle-index.json"), VaultDirFor,
            NativeLinks.CreateHardLink, NativeLinks.FileIdentity, message => _log.LogWarning("{Message}", message));
        _vault.Changed += () => _reportDue = true;
        _state.RecycleReportProvider = () => _vault.Report();
    }

    public (bool Ok, string Message) Restore(string id) => _vault.Restore(id);

    public bool Purge(string id) => _vault.Purge(id);

    public int Empty() => _vault.Empty();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastLight = DateTime.MinValue;
        var lastDeep = DateTime.UtcNow;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var policy = _state.Policy;
                    var roots = policy.DeleteMode == "recycle"
                        ? policy.ProtectedPaths.Select(ProcessRules.Normalize).Where(DeleteGuard.IsSafeTarget).ToList()
                        : new List<string>();
                    // Bir xil sozlama bilan qayta chaqirish arzon; papka keyinroq paydo bo'lsa ham shu yerda ilinadi.
                    _vault.Configure(roots, policy.RecycleDays, (long)(policy.RecycleMaxGb * 1024 * 1024 * 1024));

                    var now = DateTime.UtcNow;
                    if (now - lastDeep > TimeSpan.FromMinutes(10))
                    {
                        lastDeep = lastLight = now;
                        _vault.Reconcile(deep: true);
                    }
                    else if (now - lastLight > TimeSpan.FromSeconds(15))
                    {
                        lastLight = now;
                        _vault.Reconcile(deep: false);
                    }
                    if (_reportDue)
                    {
                        _reportDue = false;
                        _state.RaiseRecycleChanged();
                    }
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Korzinka xizmatida xatolik");
                }
                await Task.Delay(3000, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _vault.Dispose();
        }
    }

    /// <summary>Fayl turgan diskdagi ombor papkasi. Hard link faqat NTFS da va bitta disk ichida ishlaydi.</summary>
    private string? VaultDirFor(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) return null;
        var vault = Path.Combine(root, VaultFolderName);
        if (_preparedVaults.Contains(vault)) return vault;
        try
        {
            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            {
                if (_unsupportedLogged.Add(root)) _log.LogWarning("Korzinka {Root} diskida ishlamaydi: faqat lokal NTFS disklar qo'llanadi", root);
                return null;
            }
            Directory.CreateDirectory(vault);
            File.SetAttributes(vault, FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System);
            // Faqat papkaning o'ziga (rekursiyasiz): ichidagi hard linklar foydalanuvchi fayllari bilan bitta huquqlarni bo'lishadi,
            // ularni o'zgartirish foydalanuvchining asl fayllariga ham ta'sir qilgan bo'lardi.
            using var icacls = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "icacls.exe"),
                Arguments = $"\"{vault}\" /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F",
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (icacls is null || !icacls.WaitForExit(30_000) || icacls.ExitCode != 0)
            {
                _log.LogError("Ombor papkasini yopib bo'lmadi: {Vault}. Korzinka bu diskda ishlatilmaydi.", vault);
                return null;
            }
            _preparedVaults.Add(vault);
            return vault;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            _log.LogWarning("Ombor papkasi tayyorlanmadi: {Vault}: {Message}", vault, ex.Message);
            return null;
        }
    }
}
