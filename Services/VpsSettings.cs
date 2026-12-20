using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MiyaIsland.Services;

// VPS 地址和令牌单独存一份，不混进 appearance.json：
// 恢复默认外观不该把服务器连接一起清掉，令牌也不该跟着外观文件到处复制。
// 令牌用 Windows DPAPI（当前用户）加密后才落盘，文件被拷走也解不开。
public sealed class VpsSettings
{
    public string Address { get; set; } = "";
    public string Token { get; set; } = "";
    // 剪贴板同步默认开，但只在钉住指纹的 https 上真跑（见 RelayService）。
    public bool ClipboardSync { get; set; } = true;
    // TOFU：第一次见到服务器自签证书时记住指纹和它属于哪个地址；
    // 之后指纹变了就拒绝剪贴板，绝不悄悄接受。指纹是公开信息，不用加密。
    public string PinnedFingerprint { get; set; } = "";
    public string PinnedFor { get; set; } = "";
    public bool Configured => Address.Trim().Length > 0 && Token.Trim().Length > 0;
}

public sealed class VpsSettingsService
{
    private readonly string _directory;
    private readonly string _file;

    public VpsSettingsService(string? dataDirectory = null)
    {
        _directory = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiyaIsland");
        _file = Path.Combine(_directory, "vps.json");
    }

    private sealed class Stored
    {
        public string? Address { get; set; }
        public string? TokenProtected { get; set; }
        public bool? ClipboardSync { get; set; }
        public string? PinnedFingerprint { get; set; }
        public string? PinnedFor { get; set; }
    }

    public VpsSettings Load()
    {
        try
        {
            if (!File.Exists(_file)) return new VpsSettings();
            var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(_file));
            if (stored == null) return new VpsSettings();
            var settings = new VpsSettings
            {
                Address = stored.Address ?? "",
                ClipboardSync = stored.ClipboardSync ?? true,
                PinnedFingerprint = stored.PinnedFingerprint ?? "",
                PinnedFor = stored.PinnedFor ?? ""
            };
            if (!string.IsNullOrEmpty(stored.TokenProtected))
                settings.Token = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(stored.TokenProtected), null, DataProtectionScope.CurrentUser));
            return settings;
        }
        catch
        {
            // 文件坏了或换了 Windows 账户（DPAPI 解不开）就当没配过，重新填一次即可。
            return new VpsSettings();
        }
    }

    public void Save(VpsSettings settings)
    {
        Directory.CreateDirectory(_directory);
        // 设置页手里的那份可能比后台刚钉住的指纹旧：手里是空的就保留盘上的，
        // 免得打几个字把 TOFU 记忆擦掉。真想忘掉走设置页的按钮（会连地址一起清）。
        var pin = settings.PinnedFingerprint;
        var pinFor = settings.PinnedFor;
        if (pin.Length == 0 && pinFor.Length == 0)
        {
            var existing = Load();
            pin = existing.PinnedFingerprint;
            pinFor = existing.PinnedFor;
        }
        var stored = new Stored
        {
            Address = settings.Address.Trim(), ClipboardSync = settings.ClipboardSync,
            PinnedFingerprint = pin, PinnedFor = pinFor
        };
        var token = settings.Token.Trim();
        if (token.Length > 0)
            stored.TokenProtected = Convert.ToBase64String(ProtectedData.Protect(
                Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
        File.WriteAllText(_file,
            JsonSerializer.Serialize(stored, new JsonSerializerOptions { WriteIndented = true }));
    }

    // 用户在设置里明确要求忘掉证书（比如重装过服务器）时才调用。
    public void ForgetPin()
    {
        var settings = Load();
        settings.PinnedFingerprint = "";
        settings.PinnedFor = "-"; // 非空，绕过 Save 里「保留盘上指纹」的保护
        Save(settings);
    }
}
