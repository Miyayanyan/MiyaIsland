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
    }

    public VpsSettings Load()
    {
        try
        {
            if (!File.Exists(_file)) return new VpsSettings();
            var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(_file));
            if (stored == null) return new VpsSettings();
            var settings = new VpsSettings { Address = stored.Address ?? "" };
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
        var stored = new Stored { Address = settings.Address.Trim() };
        var token = settings.Token.Trim();
        if (token.Length > 0)
            stored.TokenProtected = Convert.ToBase64String(ProtectedData.Protect(
                Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
        File.WriteAllText(_file,
            JsonSerializer.Serialize(stored, new JsonSerializerOptions { WriteIndented = true }));
    }
}
