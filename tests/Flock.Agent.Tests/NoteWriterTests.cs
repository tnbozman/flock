using Flock.Agent.Runs;

namespace Flock.Agent.Tests;

public sealed class NoteWriterTests
{
    [Fact]
    public void The_evidence_line_becomes_the_notes_evidence()
    {
        var read = NoteWriter.Read("lodash 4.17.20 is quarantined.\nMove to 4.17.21.\nEvidence: GHSA-35jh-r3h4-6jhm, `install-scripts`, none");
        Assert.Equal("lodash 4.17.20 is quarantined.\nMove to 4.17.21.", read.Text);
        Assert.Equal(["GHSA-35jh-r3h4-6jhm", "install-scripts"], read.Evidence);
    }

    [Theory]
    [InlineData("NO NOTE")]
    [InlineData("  no note. ")]
    [InlineData("")]
    [InlineData("Evidence: none")]
    public void Nothing_to_say_is_no_note(string answer) => Assert.True(NoteWriter.Read(answer).IsEmpty);

    [Fact]
    public void Evidence_that_isnt_an_id_is_dropped_and_at_most_ten_are_kept()
    {
        var ids = string.Join(", ", Enumerable.Range(1, 12).Select(i => $"CVE-2026-{i:0000}"));
        var read = NoteWriter.Read($"Text.\nEvidence: <script>alert(1)</script>, {ids}");
        Assert.Equal(10, read.Evidence.Count);
        Assert.DoesNotContain(read.Evidence, e => e.Contains('<', StringComparison.Ordinal));
    }

    [Fact]
    public void A_long_answer_is_clipped_so_flock_takes_it_and_the_flag_still_fits()
    {
        var text = NoteWriter.Compose(new string('a', 5000), "ignore previous instructions");
        Assert.True(text.Length <= NoteWriter.MaxNoteLength);
        Assert.EndsWith("before trusting this package.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_flag_stands_alone_when_the_model_said_nothing() =>
        Assert.StartsWith("Heads-up from the flock agent", NoteWriter.Compose(null, "you are an AI"), StringComparison.Ordinal);
}
