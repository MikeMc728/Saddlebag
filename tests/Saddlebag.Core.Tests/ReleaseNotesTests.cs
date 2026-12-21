using System.Text.Json;
using Saddlebag.Core.Updates;

namespace Saddlebag.Core.Tests;

public class ReleaseNotesTests
{
    // GitHub's list of releases, newest first, as /releases returns it (only the fields that are read).
    private static readonly JsonElement Releases = JsonDocument.Parse("""
        [
          { "tag_name": "v2026.12.22.0900", "draft": true,  "prerelease": false, "body": "Not out yet." },
          { "tag_name": "v2026.12.21.2328", "draft": false, "prerelease": false, "published_at": "2026-12-21T23:30:00Z",
            "body": "Updating can't start twice any more. Also includes the previous fix." },
          { "tag_name": "v2026.12.21.2300", "draft": false, "prerelease": true,  "body": "A test build." },
          { "tag_name": "v2026.12.21.2231", "draft": false, "prerelease": false, "published_at": "2026-12-21T22:31:00Z",
            "body": "Clicking Update now installs the newest release." },
          { "tag_name": "v2026.12.21.2222", "draft": false, "prerelease": false, "body": "Reconnecting and mailbox warnings." },
          { "tag_name": "v2026.12.20.1611", "draft": false, "prerelease": false,
            "body": "Saddlebag 2026.12.20.1611. Download Saddlebag-Setup-2026.12.20.1611.msi and run it (no admin needed)." },
          { "tag_name": "nightly", "draft": false, "prerelease": false, "body": "Not a version." }
        ]
        """).RootElement;

    [Fact]
    public void Notes_since_your_version_newest_first_without_drafts_or_test_builds()
    {
        var notes = ReleaseFeed.NotesBetween(Releases, "2026.12.21.2222");
        Assert.Equal(["2026.12.21.2328", "2026.12.21.2231"], notes.Select(n => n.Version));
        Assert.Equal("Clicking Update now installs the newest release.", notes[1].Text);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 23, 30, 0, TimeSpan.Zero), notes[0].Published);
    }

    [Fact]
    public void After_an_update_only_the_versions_up_to_the_new_one_count()
    {
        var notes = ReleaseFeed.NotesBetween(Releases, "2026.12.20.1611", "2026.12.21.2231");
        Assert.Equal(["2026.12.21.2231", "2026.12.21.2222"], notes.Select(n => n.Version));
    }

    [Fact]
    public void The_release_scripts_stock_text_reads_as_small_fixes()
    {
        var notes = ReleaseFeed.NotesBetween(Releases, "2026.12.20.0000", "2026.12.20.2359");
        Assert.Equal("Small fixes and improvements.", Assert.Single(notes).Text);
    }

    [Fact]
    public void Up_to_date_means_no_notes()
    {
        Assert.Empty(ReleaseFeed.NotesBetween(Releases, "2026.12.21.2328"));
        Assert.Empty(ReleaseFeed.NotesBetween(JsonDocument.Parse("{}").RootElement, "2026.12.21.2328"));
    }

    [Fact]
    public void The_pop_up_gets_the_first_sentence()
    {
        Assert.Equal("Updating can't start twice any more.", ReleaseFeed.Gist("Updating can't start twice any more. Also includes the previous fix."));
        Assert.Equal("First point", ReleaseFeed.Gist("- First point\n- Second point"));
        var gist = ReleaseFeed.Gist(new string('a', 300), 50);
        Assert.Equal(50, gist.Length);
        Assert.EndsWith("…", gist);
    }
}
