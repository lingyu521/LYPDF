// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using PdfViewer.WinUI.Dialogs;
using Xunit;
using Destination = PdfViewer.WinUI.Dialogs.AssemblyMergeDestination;

namespace PdfViewer.Tests;

public sealed class SaveTransactionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lypdf-transaction-");
    private static readonly byte[] Original = "%PDF-sample-a"u8.ToArray();
    private static readonly byte[] Edited = "%PDF-sample-b"u8.ToArray();
    private static readonly byte[] External = "%PDF-sample-c"u8.ToArray();
    private string Target => Path.Combine(_root.FullName, "保存 test.pdf");

    private Destination.Approval Begin()
    {
        File.WriteAllBytes(Target, Original);
        return Destination.Capture(Target, []);
    }

    private static IOException Failure(int code) => new("I/O", unchecked((int)0x80070000) | code);

    private void CheckOnlyTarget(byte[] bytes)
    {
        Assert.Equal(Target, Assert.Single(Directory.GetFiles(_root.FullName)));
        Assert.Equal(bytes, File.ReadAllBytes(Target));
    }

    [Theory]
    [InlineData(5, "AccessDenied")]
    [InlineData(19, "AccessDenied")]
    [InlineData(32, "InUse")]
    [InlineData(33, "InUse")]
    [InlineData(39, "NoSpace")]
    [InlineData(112, "NoSpace")]
    [InlineData(1295, "NoSpace")]
    [InlineData(3, "Unavailable")]
    [InlineData(53, "Unavailable")]
    [InlineData(67, "Unavailable")]
    [InlineData(64, "Interrupted")]
    [InlineData(121, "Interrupted")]
    [InlineData(1236, "Interrupted")]
    [InlineData(2, "Unknown")]
    [InlineData(183, "Unknown")]
    public void NativeAndManagedFailuresAgree(int code, string kind)
    {
        Assert.Equal(kind, SaveIoErrors.Classify(Failure(code)).ToString());
        Assert.Equal(kind, SaveIoErrors.Classify(new IOException("wrapped", new Win32Exception(code))).ToString());
    }

    [Theory]
    [InlineData(39)]
    [InlineData(112)]
    [InlineData(1295)]
    [InlineData(64)]
    public void FailedPartialWriteLeavesNoTemporaryFileAndCanRetry(int code)
    {
        if (!OperatingSystem.IsWindows()) return;
        var approval = Begin();
        var error = Assert.Throws<IOException>(() => Destination.PublishCore(approval, stream =>
        {
            stream.Write(Edited.AsSpan(0, 4));
            stream.Flush();
            throw Failure(code);
        }, default));
        Assert.Equal(code, SaveIoErrors.Code(error));
        CheckOnlyTarget(Original);
        Destination.Publish(approval, Edited, default);
        CheckOnlyTarget(Edited);
    }

    [Fact]
    public void LockedTargetCanBeRetriedOnlyAfterRelease()
    {
        if (!OperatingSystem.IsWindows()) return;
        var approval = Begin();
        using (File.Open(Target, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Assert.Throws<IOException>(() => Destination.Publish(approval, Edited, default));
            Assert.Equal(SaveIoFailure.InUse, SaveIoErrors.Classify(error));
            CheckOnlyTarget(Original);
        }
        Destination.Publish(approval, Edited, default);
        CheckOnlyTarget(Edited);
    }

    [Fact]
    public void SameIdentityAndLengthCannotBypassHashCheck()
    {
        if (!OperatingSystem.IsWindows()) return;
        var approval = Begin();
        Assert.Throws<Destination.VersionConflictException>(() =>
            Destination.Publish(approval, Edited, default, beforeCommit: () => File.WriteAllBytes(Target, External)));
        Assert.Equal(approval.Identity, Destination.ExistingIdentity(Target, Original.Length, forSave: true));
        CheckOnlyTarget(External);
    }

    [Fact]
    public void ReplacementOrRemovalCannotCreateANewOriginal()
    {
        if (!OperatingSystem.IsWindows()) return;
        var approval = Begin();
        var other = Path.Combine(_root.FullName, "removed.pdf");
        File.Move(Target, other);
        Assert.Null(Destination.ExistingIdentity(Target, forSave: true));
        Assert.Throws<Destination.VersionConflictException>(() => Destination.Publish(approval, Edited, default));
        Assert.False(File.Exists(Target));
        File.WriteAllBytes(Target, Original);
        Assert.Throws<Destination.VersionConflictException>(() => Destination.Publish(approval, Edited, default));
        Assert.Equal(Original, File.ReadAllBytes(other));
        Assert.Equal(Original, File.ReadAllBytes(Target));
    }

    [Fact]
    public void MissingDirectoryDoesNotMasqueradeAsMissingFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_root.FullName, "missing", "old.pdf");
        Assert.Null(Destination.ExistingIdentity(path));
        var error = Assert.Throws<IOException>(() => Destination.ExistingIdentity(path, forSave: true));
        Assert.Equal(SaveIoFailure.Unavailable, SaveIoErrors.Classify(error));
        Assert.Empty(_root.GetFileSystemInfos());
    }

    [Fact]
    public void ConfirmedBackupFollowedByCancelledWriteRestoresOriginal()
    {
        if (!OperatingSystem.IsWindows()) return;
        var approval = Begin();
        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() =>
            Destination.Publish(approval, Edited, stop.Token, afterBackup: stop.Cancel));
        CheckOnlyTarget(Original);
    }

    [Fact]
    public void OccupiedDuringRollbackRetainsBothVersions()
    {
        if (!OperatingSystem.IsWindows()) return;
        var approval = Begin();
        var error = Assert.Throws<Destination.RecoveryException>(() =>
            Destination.Publish(approval, Edited, default, afterBackup: () =>
            {
                File.WriteAllBytes(Target, External);
                throw new IOException("writer interrupted");
            }));
        Assert.Equal(Original, File.ReadAllBytes(error.BackupPath));
        Assert.Equal(External, File.ReadAllBytes(Target));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }

    [Theory]
    [InlineData("Backup")]
    [InlineData("Publish")]
    [InlineData("Restore")]
    public void InterruptedAcknowledgementNeverDeletesOrOverwritesEitherRevision(string step)
    {
        if (!OperatingSystem.IsWindows()) return;
        var approval = Begin();
        var phase = Enum.Parse<Destination.RenameStep>(step);
        var error = Assert.Throws<Destination.UnconfirmedSaveException>(() =>
            Destination.PublishCore(approval, stream => stream.Write(Edited), default,
                afterBackup: () => { if (phase == Destination.RenameStep.Restore) throw Failure(112); },
                beforeAcknowledgement: current => { if (phase == current) throw Failure(64); }));
        Assert.Equal(phase, error.Step);
        Assert.NotNull(error.PossibleBackup);
        Assert.Equal(Original, File.ReadAllBytes(phase == Destination.RenameStep.Restore ? Target : error.PossibleBackup));
        Assert.Equal(Edited, File.ReadAllBytes(phase == Destination.RenameStep.Publish ? Target : error.StagingPath));
        Assert.Equal(2, _root.GetFiles().Length);
    }

    [Fact]
    public void NewOutputRemainsReadableWhenConfirmationIsLost()
    {
        if (!OperatingSystem.IsWindows()) return;
        var error = Assert.Throws<Destination.UnconfirmedSaveException>(() =>
            Destination.PublishCore(Destination.Capture(Target, []), stream => stream.Write(Edited), default,
                beforeAcknowledgement: _ => throw Failure(121)));
        Assert.Null(error.PossibleBackup);
        CheckOnlyTarget(Edited);
    }

    public void Dispose()
    {
        foreach (var file in _root.GetFiles()) file.Delete();
        _root.Delete();
    }
}
