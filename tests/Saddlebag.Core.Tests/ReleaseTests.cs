using System.Text;
using System.Text.Json;
using Saddlebag.Core.Security;
using Saddlebag.Core.Updates;

namespace Saddlebag.Core.Tests;

public class ReleaseTests
{
    private static MemoryStream Data(string s) => new(Encoding.UTF8.GetBytes(s));

    [Fact]
    public void A_signed_file_verifies_with_its_public_key()
    {
        var (pem, pub) = ReleaseSignature.NewKey();
        var sig = ReleaseSignature.Sign(Data("installer bytes"), pem);
        Assert.True(ReleaseSignature.Verify(Data("installer bytes"), sig, pub));
        Assert.Equal(pub, ReleaseSignature.PublicKeyOf(pem));
    }

    [Fact]
    public void An_altered_file_is_refused()
    {
        var (pem, pub) = ReleaseSignature.NewKey();
        var sig = ReleaseSignature.Sign(Data("installer bytes"), pem);
        Assert.False(ReleaseSignature.Verify(Data("installer bytez"), sig, pub));
    }

    [Fact]
    public void A_file_signed_by_someone_else_is_refused()
    {
        var (pem, _) = ReleaseSignature.NewKey();
        var (_, otherPub) = ReleaseSignature.NewKey();
        var sig = ReleaseSignature.Sign(Data("installer bytes"), pem);
        Assert.False(ReleaseSignature.Verify(Data("installer bytes"), sig, otherPub));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64 !!")]
    [InlineData("AAAA")]
    public void A_broken_signature_is_refused_without_throwing(string sig)
    {
        var (_, pub) = ReleaseSignature.NewKey();
        Assert.False(ReleaseSignature.Verify(Data("x"), sig, pub));
    }

    private static JsonElement Release(string tag, bool draft = false, bool pre = false, bool withSig = true)
    {
        var assets = new List<object> { new { name = $"Saddlebag-Setup-{tag.TrimStart('v')}.msi", browser_download_url = "https://example.com/a.msi" } };
        if (withSig) assets.Add(new { name = $"Saddlebag-Setup-{tag.TrimStart('v')}.msi.sig", browser_download_url = "https://example.com/a.msi.sig" });
        var json = JsonSerializer.Serialize(new { tag_name = tag, draft, prerelease = pre, html_url = "https://example.com/rel", assets });
        return JsonDocument.Parse(json).RootElement;
    }

    private const string Current = "2026.12.20.1130";

    [Fact]
    public void A_newer_signed_release_is_offered()
    {
        var r = ReleaseFeed.Parse(Release("v2026.12.21.0900"), Current, "x");
        Assert.NotNull(r);
        Assert.Equal("2026.12.21.0900", r.Version);
        Assert.EndsWith(".msi", r.MsiUrl);
        Assert.EndsWith(".sig", r.SignatureUrl);
        Assert.Equal("https://example.com/rel", r.PageUrl);
    }

    [Theory]
    [InlineData("v2026.12.20.1130")] // the same
    [InlineData("v2026.12.19.2359")] // older
    [InlineData("v1.2.3")]           // not a Saddlebag version
    [InlineData("latest")]
    public void Same_older_or_odd_versions_are_not_offered(string tag) =>
        Assert.Null(ReleaseFeed.Parse(Release(tag), Current, "x"));

    [Fact]
    public void Drafts_prereleases_and_unsigned_releases_are_not_offered()
    {
        Assert.Null(ReleaseFeed.Parse(Release("v2026.12.21.0900", draft: true), Current, "x"));
        Assert.Null(ReleaseFeed.Parse(Release("v2026.12.21.0900", pre: true), Current, "x"));
        Assert.Null(ReleaseFeed.Parse(Release("v2026.12.21.0900", withSig: false), Current, "x"));
    }
}
