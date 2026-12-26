// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Xunit;
using Destination = PdfViewer.WinUI.Dialogs.AssemblyMergeDestination;

namespace PdfViewer.Tests;

public sealed class SaveJournalTests : IDisposable
{
    private static readonly byte[] Original = "%PDF-source-A"u8.ToArray();
    private static readonly byte[] Candidate = "%PDF-edited-B"u8.ToArray();
    private static readonly byte[] External = "%PDF-writer-C"u8.ToArray();
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lypdf-intent-");
    private string Source => Path.Combine(_root.FullName, "测试文档.pdf");
    private string Output => Path.Combine(_root.FullName, "核对副本.pdf");
    private string Journal => Path.Combine(_root.FullName, "records");
    private bool _live;
    private SaveTransactionJournal Store => new(Journal, (_, _) => _live);
    private static IOException Fault(int code) => new("Fault", unchecked((int)0x80070000) | code);

    private Destination.Approval Open()
    {
        File.WriteAllBytes(Source, Original);
        return Destination.Capture(Source, []);
    }

    private InterruptedSave Interrupt(Destination.RenameStep stop)
    {
        var intent = new Destination.SaveIntent(Store, Guid.NewGuid());
        var error = Assert.Throws<Destination.UnconfirmedSaveException>(() =>
            Destination.PublishCore(Open(), f => f.Write(Candidate), default, intent: intent,
                afterBackup: () => { if (stop == Destination.RenameStep.Restore) throw Fault(112); },
                beforeAcknowledgement: step => { if (step == stop) throw Fault(64); }));
        Assert.Equal(stop, error.Step);
        Assert.Equal(error.StagingPath, intent.Entry!.Staging);
        Assert.Equal(error.PossibleBackup, intent.Entry.Backup);
        return intent.Entry;
    }

    [Theory]
    [InlineData("Backup", "NotPublished")]
    [InlineData("Publish", "Published")]
    [InlineData("Restore", "NotPublished")]
    public void VerifyLostReplyAndCopyWithoutChangingAnyArtifact(string phase, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        var record = Interrupt(Enum.Parse<Destination.RenameStep>(phase));
        Assert.Equal(record, Assert.Single(Store.Inactive()));
        var review = Destination.Review(Store, record);
        Assert.Equal(expected, review.Result.ToString());
        var before = Directory.GetFiles(_root.FullName).ToDictionary(p => p, File.ReadAllBytes);
        var versions = review.Versions().ToList();
        Assert.Equal(2, versions.Count);
        Destination.CopyVerified(Store, review, versions[0], Output);
        Assert.Equal(Candidate, File.ReadAllBytes(Output));
        string backup = Path.Combine(_root.FullName, "Before.pdf");
        Destination.CopyVerified(Store, review, versions[1], backup);
        Assert.Equal(Original, File.ReadAllBytes(backup));
        Assert.True(Store.Forget(record));
        Assert.Empty(Store.Inactive());
        Assert.False(Store.Forget(record));
        Assert.Throws<IOException>(() => Destination.Review(Store, record));
        foreach (var pair in before) Assert.Equal(pair.Value, File.ReadAllBytes(pair.Key));
        Assert.Equal(phase != "Backup", File.Exists(Source));
    }

    [Fact]
    public void SameProcessAndCorruptReceiptsAreNotOffered()
    {
        if (!OperatingSystem.IsWindows()) return;
        _live = true;
        var entry = Interrupt(Destination.RenameStep.Backup);
        Assert.Empty(Store.Inactive());
        Assert.False(Store.Forget(entry));
        Assert.Throws<IOException>(() => Destination.Review(Store, entry));
        _live = false;
        Assert.Single(Store.Inactive());
        var path = Directory.GetFiles(Journal).Single();
        byte[] raw = File.ReadAllBytes(path);
        Assert.DoesNotContain(entry.Target, Encoding.UTF8.GetString(raw));
        File.Copy(path, Path.Combine(Journal, Guid.NewGuid().ToString("N") + ".lysave"));
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(entry));
        Assert.Empty(Store.Inactive());
        Assert.False(Store.Forget(entry));
        raw[^1] ^= 7;
        File.WriteAllBytes(path, raw);
        Assert.Empty(Store.Inactive());
        Assert.Equal(Original, File.ReadAllBytes(entry.Backup));
        Assert.Equal(Candidate, File.ReadAllBytes(entry.Staging));
    }

    [Fact]
    public void ConflictDuringRollbackPreservesAllThreeVersions()
    {
        if (!OperatingSystem.IsWindows()) return;
        var intent = new Destination.SaveIntent(Store, null);
        Assert.Throws<Destination.RecoveryException>(() => Destination.PublishCore(Open(),
            f => f.Write(Candidate), default, afterBackup: () =>
            {
                File.WriteAllBytes(Source, External);
                throw Fault(112);
            }, intent: intent));
        var record = Assert.Single(Store.Inactive());
        var review = Destination.Review(Store, record);
        Assert.Equal(Destination.Outcome.Conflict, review.Result);
        Assert.Equal(Original, File.ReadAllBytes(record.Backup));
        Assert.Equal(External, File.ReadAllBytes(Source));
        Assert.Equal(Candidate, File.ReadAllBytes(record.Staging));
        Destination.CopyVerified(Store, review, review.Versions().First(), Output);
        Assert.Equal(Candidate, File.ReadAllBytes(Output));
        Assert.Throws<IOException>(() => Destination.CopyVerified(Store, review, review.Versions().Last(), Output));
        Assert.Equal(Candidate, File.ReadAllBytes(Output));
    }

    [Fact]
    public void StaleReviewCannotPublishAfterSameLengthExternalEditOrReplacement()
    {
        if (!OperatingSystem.IsWindows()) return;
        var record = Interrupt(Destination.RenameStep.Backup);
        var review = Destination.Review(Store, record);
        var chosen = review.Versions().First();
        Assert.Throws<IOException>(() => Destination.CopyVerified(Store, review, chosen, Source));
        Assert.Throws<IOException>(() => Destination.CopyVerified(Store, review, (Output, chosen.Version), Output));
        File.WriteAllBytes(record.Staging, External);
        var changed = Destination.Review(Store, record);
        Assert.Equal(Destination.Outcome.Conflict, changed.Result);
        Assert.Equal(Destination.Evidence.Original, Assert.Single(changed.Versions()).Version);
        Assert.Throws<IOException>(() => Destination.CopyVerified(Store, review, chosen, Output));
        File.Move(record.Staging, record.Staging + ".moved");
        File.WriteAllBytes(record.Staging, Candidate);
        Assert.Equal(Destination.Outcome.Conflict, Destination.Review(Store, record).Result);
        Assert.Throws<IOException>(() => Destination.CopyVerified(Store, review, chosen, Output));
        Assert.False(File.Exists(Output));
        Assert.False(File.Exists(Source));
    }

    [Fact]
    public void BlockedInspectionNeverMeansTheFileIsAbsent()
    {
        if (!OperatingSystem.IsWindows()) return;
        var record = Interrupt(Destination.RenameStep.Publish);
        using (File.Open(Source, FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(record.Backup, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var review = Destination.Review(Store, record);
            Assert.Equal(Destination.Evidence.Unreadable, review.Target);
            Assert.Equal(Destination.Outcome.Unconfirmed, review.Result);
            Assert.Empty(review.Versions());
        }
        Assert.Equal(Destination.Outcome.Published, Destination.Review(Store, record).Result);
    }

    [Fact]
    public void UnwritableReceiptStopsBeforeRenaming()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(Journal, "file blocks directory");
        var intent = new Destination.SaveIntent(Store, null);
        Assert.Throws<Destination.JournalWriteException>(() =>
            Destination.PublishCore(Open(), f => f.Write(Candidate), default, intent: intent));
        Assert.Equal(Original, File.ReadAllBytes(Source));
        Assert.Empty(_root.GetFiles(".lypdf-*"));
    }

    [Fact]
    public void ConfirmedRollbackAndSuccessfulCompletionRetireOnlyTheirOwnRecords()
    {
        if (!OperatingSystem.IsWindows()) return;
        var approval = Open();
        var first = new Destination.SaveIntent(Store, null);
        Assert.Throws<IOException>(() => Destination.PublishCore(approval, f => f.Write(Candidate), default,
            afterBackup: () => throw Fault(112), intent: first));
        Assert.Empty(Store.Inactive());
        Assert.Equal(Original, File.ReadAllBytes(Source));
        var second = new Destination.SaveIntent(Store, null);
        Destination.PublishCore(approval, f => f.Write(Candidate), default, intent: second);
        Assert.Equal(Destination.Outcome.Published, Destination.Review(Store, Assert.Single(Store.Inactive())).Result);
        second.Retire();
        Assert.Empty(Store.Inactive());
        Assert.Equal(Candidate, File.ReadAllBytes(Source));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
