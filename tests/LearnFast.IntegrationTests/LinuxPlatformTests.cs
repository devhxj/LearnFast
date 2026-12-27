using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>使用临时 D-Bus 和独立 GNOME Keyring，禁止将测试项写入日常钥匙串。</summary>
public sealed class LinuxPlatformTests
{
    [Theory]
    [InlineData(LearnFast.Contracts.LearnFastDomainConstants.LmsPlatforms.Moodle)]
    [InlineData(LearnFast.Contracts.LearnFastDomainConstants.LmsPlatforms.Canvas)]
    public void SchoolBrowserOnlyReceivesPublicOrigin(string platform)
    {
        static Uri Origin(string platform, string url) => LearnFast.Infrastructure.Lms.DesktopSchoolBrowser.GetSchoolOrigin(platform, url);
        Assert.Equal("https://school.example.org/", Origin(platform, "https://school.example.org/course/2?download=1#lesson").AbsoluteUri);
        Assert.Throws<InvalidDataException>(() => Origin(platform, "https://localhost/course"));
        Assert.Throws<InvalidDataException>(() => Origin(platform, "http://school.example.org/course"));
    }

    [Fact]
    public async Task AlsaCaptureAndPlaybackUseIsolatedNullDevice()
    {
        // 只有验证进程明确指定独立的 ALSA 配置时才能启动录音，禁止使用开发机的真实麦克风。
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("LEARNFAST_ISOLATED_ALSA") != "1") return;
        var config = Environment.GetEnvironmentVariable("ALSA_CONFIG_PATH");
        Assert.NotNull(config);
        Assert.Equal("pcm.!default { type null }", File.ReadAllText(config).Trim());
        var ct = TestContext.Current.CancellationToken;
        using var capture = LearnFast.Infrastructure.Speech.DesktopAudio.Start();
        var pcm = new byte[3200];
        await capture.Samples.ReadExactlyAsync(pcm, ct);
        capture.Finish();
        await capture.Samples.CopyToAsync(Stream.Null, ct);
        using var wav = new MemoryStream();
        using (var writer = new BinaryWriter(wav, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + pcm.Length);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(16000);
            writer.Write(32000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(pcm.Length);
            writer.Write(pcm);
        }
        wav.Position = 0;
        await LearnFast.Infrastructure.Speech.DesktopAudio.PlayAsync(wav, ct);
    }

    [Fact]
    public async Task SecretServiceRestoresEncryptedConfigInNewSession()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("LEARNFAST_ISOLATED_KEYRING") != "1") return;
        var path = Directory.CreateTempSubdirectory("learnfast-keyring-");
        try
        {
            var file = Path.Combine(path.FullName, "test.enc");
            var data = "LearnFast test"u8.ToArray();
            var ct = TestContext.Current.CancellationToken;
            using (var first = new LinuxSecretServiceKeyProvider(path.FullName))
                await new EncryptedConfigStore(first).SaveEncryptedAsync(file, data, ct);
            using var second = new LinuxSecretServiceKeyProvider(path.FullName);
            Assert.Equal(data, await new EncryptedConfigStore(second).LoadDecryptedAsync(file, ct));
            using var other = new LinuxSecretServiceKeyProvider(Path.Combine(path.FullName, "other"));
            await Assert.ThrowsAnyAsync<System.Security.Cryptography.CryptographicException>(
                () => new EncryptedConfigStore(other).LoadDecryptedAsync(file, ct));
        }
        finally { path.Delete(true); }
    }
}
