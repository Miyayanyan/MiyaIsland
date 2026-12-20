using MiyaIsland.Transfer;

namespace MiyaIsland.Core.Tests;

// VPS 中转的纯逻辑：地址/提取码解析和格式化。网络部分靠真机验。
public class VpsRelayTests
{
    [Theory]
    [InlineData("http://1.2.3.4:8765", "http://1.2.3.4:8765")]
    [InlineData("http://1.2.3.4:8765/", "http://1.2.3.4:8765")]
    [InlineData("  1.2.3.4:8765  ", "http://1.2.3.4:8765")]
    [InlineData("https://vps.example.com/relay/", "https://vps.example.com/relay")]
    public void NormalizeBaseAcceptsWhatPeoplePaste(string input, string expected) =>
        Assert.Equal(expected, VpsText.NormalizeBase(input));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://1.2.3.4")]
    [InlineData("http://1.2.3.4:8765/?token=secret")]
    [InlineData("http://user:pass@1.2.3.4:8765")]
    [InlineData("not a host")]
    public void NormalizeBaseRejectsTheRest(string input) =>
        Assert.Null(VpsText.NormalizeBase(input));

    [Theory]
    [InlineData("Ab3dEf7h", "Ab3dEf7h")]
    [InlineData("  Ab3dEf7h  ", "Ab3dEf7h")]
    [InlineData("http://1.2.3.4:8765/d/Ab3dEf7h", "Ab3dEf7h")]
    [InlineData("http://1.2.3.4:8765/d/Ab3dEf7h?x=1", "Ab3dEf7h")]
    public void ExtractCodeTakesCodesAndLinks(string input, string expected) =>
        Assert.Equal(expected, VpsText.ExtractCode(input));

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("../../etc/passwd")]
    [InlineData("has space in it")]
    public void ExtractCodeRejectsJunk(string input) => Assert.Null(VpsText.ExtractCode(input));

    [Fact]
    public void FormattingStaysReadable()
    {
        Assert.Equal("0 B", VpsText.FormatBytes(0));
        Assert.Equal("1.50 KB", VpsText.FormatBytes(1536));
        Assert.Equal("2.50 GB", VpsText.FormatBytes(2684354560));
        Assert.Equal(50, VpsText.Percent(1, 2));
        Assert.Equal(0, VpsText.Percent(5, 0));
        Assert.Equal(100, VpsText.Percent(9, 2));
        Assert.Equal("已运行 3 天 4 小时", VpsText.FormatUptime(3 * 86400 + 4 * 3600 + 60));
        Assert.Equal("已运行 5 分钟", VpsText.FormatUptime(300));
        var now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        Assert.Equal("剩 5 小时", VpsText.FormatExpiry(1_000_000 + 5 * 3600, now));
        Assert.Equal("已过期", VpsText.FormatExpiry(999_999, now));
    }

    [Fact]
    public void ServerFileNamesCannotEscapeTheFolder()
    {
        Assert.Equal("passwd", VpsText.SafeFileName("../../etc/passwd", "x"));
        Assert.Equal("兜底.bin", VpsText.SafeFileName("   ", "兜底.bin"));
        Assert.Equal("照片.jpg", VpsText.SafeFileName("\"照片.jpg\"", "x"));
    }

    [Fact]
    public void ClipboardHashAndFingerprints()
    {
        // SHA256("abc")，和服务器 hashlib.sha256(...).hexdigest() 必须一致
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            VpsText.ClipboardHash("abc"));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            VpsText.NormalizeFingerprint("BA:78:16:BF:8F:01:CF:EA:41:41:40:DE:5D:AE:22:23:B0:03:61:A3:96:17:7A:9C:B4:10:FF:61:F2:00:15:AD"));
        Assert.Null(VpsText.NormalizeFingerprint("abc"));
        Assert.Null(VpsText.NormalizeFingerprint(null));
        Assert.Null(VpsText.NormalizeFingerprint(new string('g', 64)));
    }

    [Fact]
    public void TlsBaseOnlyForPlainHttpHosts()
    {
        Assert.Equal("https://1.2.3.4:8766", VpsText.TlsBase("http://1.2.3.4:8765", 8766));
        Assert.Null(VpsText.TlsBase("https://vps.example.com", 8766));
        Assert.Null(VpsText.TlsBase("http://1.2.3.4:8765/relay", 8766));
        Assert.Null(VpsText.TlsBase("http://1.2.3.4:8765", null));
        Assert.Null(VpsText.TlsBase("http://1.2.3.4:8765", 0));
        Assert.True(VpsText.IsHttps("https://1.2.3.4"));
        Assert.False(VpsText.IsHttps("http://1.2.3.4:8765"));
    }
}
