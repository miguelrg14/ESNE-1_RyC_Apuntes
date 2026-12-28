using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Chat.Core;

namespace Chat.Core.Tests;

public sealed class TlsTests
{
    /// <summary>A self-signed certificate made in memory, so the repository has no certificate or key.</summary>
    private static X509Certificate2 NewCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

        // Windows cannot use the temporary key directly in TLS; loading it from PFX bytes makes it usable.
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), password: null);
    }

    [Fact]
    public async Task TrustedCertificate_Chats()
    {
        using X509Certificate2 certificate = NewCertificate();
        using var publicPart = X509CertificateLoader.LoadCertificate(certificate.RawData); // What a .cer file holds.
        await using var test = new TestServer(certificate: certificate);
        await using ChatClient ana = await test.JoinAsync("ana", publicPart);
        await using ChatClient ben = await test.JoinAsync("ben", publicPart);

        await ana.SendAsync("secret");

        await TestServer.WaitForAsync(ben, "ana: secret");
    }

    [Fact]
    public async Task UntrustedOrDifferentCertificate_IsRefused()
    {
        using X509Certificate2 certificate = NewCertificate();
        using X509Certificate2 other = NewCertificate(); // Same name, another key.
        await using var test = new TestServer(certificate: certificate);

        await Assert.ThrowsAsync<AuthenticationException>(
            () => ChatClient.ConnectAsync("127.0.0.1", test.Port, tls: true).WaitAsync(TestServer.Timeout));
        await Assert.ThrowsAsync<AuthenticationException>(
            () => ChatClient.ConnectAsync("127.0.0.1", test.Port, trusted: other).WaitAsync(TestServer.Timeout));
    }

    [Fact]
    public async Task SilentHandshake_TimesOut_WithoutBlockingOthers()
    {
        using X509Certificate2 certificate = NewCertificate();
        await using var test = new TestServer(
            new ChatServerOptions { TlsHandshakeTimeout = TimeSpan.FromSeconds(2) }, certificate);
        using RawClient silent = await test.ConnectRawAsync();
        Task<string?> silentClosed = silent.NextAsync();

        await using ChatClient ana = await test.JoinAsync("ana", certificate);
        Assert.False(silentClosed.IsCompleted); // ana got in while the other handshake was still waiting.

        Assert.Null(await silentClosed);
    }
}
