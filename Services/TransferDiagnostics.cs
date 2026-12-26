using System.IO;
using MiyaIsland.Services;

namespace MiyaIsland.Transfer;

// Read-only hints for the chosen adapter and this exact copy of the application.
// Neither a matching rule nor a local HTTP response proves phone reachability.
internal static class TransferDiagnostics
{
    internal static string Executable => typeof(TransferDiagnostics).Assembly.Location;

    internal static string Inspect(LocalNetwork local)
    {
        string category = L10n.T("网络类型未知", "Unknown network profile");
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            dynamic manager = Activator.CreateInstance(type!);
            foreach (dynamic connection in manager.GetNetworkConnections())
            {
                if ((Guid)connection.GetAdapterId() != Guid.Parse(local.Id)) continue;
                category = ((int)connection.GetNetwork().GetCategory()) switch
                {
                    0 => L10n.T("公用网络（专用规则不适用）", "Public network (Private rules do not apply)"),
                    1 => L10n.T("专用网络", "Private network"),
                    2 => L10n.T("域网络", "Domain network"),
                    _ => category
                };
                break;
            }
        }
        catch (Exception) { /* Network List Manager unavailable or adapter removed. */ }

        var label = $"{local.Label} · {category}\n";
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!);
            bool allow = false;
            foreach (dynamic rule in policy.Rules)
            {
                string? app = rule.ApplicationName;
                if (string.IsNullOrWhiteSpace(app) ||
                    !string.Equals(Environment.ExpandEnvironmentVariables(app!.Trim('"')), Executable,
                        StringComparison.OrdinalIgnoreCase)) continue;
                if (!(bool)rule.Enabled || (int)rule.Direction != 1 || ((int)rule.Profiles & 2) == 0 ||
                    (int)rule.Protocol is not (6 or 256)) continue;
                if ((int)rule.Action == 0) return label + L10n.T("发现当前程序的专用网络阻止规则。请核对防火墙权限。", "A Private network block rule exists for this app. Check firewall settings.");
                if ((int)rule.Action == 1) allow = true;
            }
            return label + (allow
                ? L10n.T("找到当前程序的专用网络允许规则，仍需检查 VPN 和路由器的设备隔离。", "Private network allow rule found. Check VPN settings and router client isolation.")
                : L10n.T("未找到当前程序的专用网络允许规则。升级后请核对程序路径。", "No Private network allow rule found for this app. Verify the app path after updating."));
        }
        catch (Exception) { return label + L10n.T("无法读取防火墙规则，请在 Windows 中查看。", "Unable to read firewall rules. Check Windows Security."); }
    }
}
