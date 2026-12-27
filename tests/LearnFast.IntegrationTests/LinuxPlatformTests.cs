using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>使用临时 D-Bus 和独立 GNOME Keyring，禁止将测试项写入日常钥匙串。</summary>
public sealed class LinuxPlatformTests
{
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
