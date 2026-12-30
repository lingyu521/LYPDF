// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace PdfViewer.Tests;

public sealed class ProtectedPdfStoreTests : IDisposable
{
	private readonly string _root = Directory.CreateTempSubdirectory("lypdf-storage-").FullName;
	private string Source => Path.Combine(_root, "sensitive-drawing.pdf");
	private ProtectedPdfStore Store => new(_root, (_, _) => false);
	private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
	private static byte[] Data(int size = 321) => RandomNumberGenerator.GetBytes(size);
	private string History(Guid id) => Path.Combine(_root, "Versions", id.ToString("N") + ".lyversion");

	private Guid Save(byte[] data, bool complete = true, string? path = null)
	{
		var id = Guid.NewGuid();
		using var stream = new MemoryStream(data);
		Assert.True(Store.PrepareHistory(id, path ?? Source, stream, Hash(data)));
		if (complete) Store.CommitHistory(id, path ?? Source, Hash(data));
		return id;
	}

	private LocalPdf Refresh(LocalPdf expected, byte[] data, bool original = false)
	{
		using var stream = new MemoryStream(data, writable: false);
		return Store.SaveRecoveryStream(expected.Id, Source, stream, original, expected);
	}

	[Fact]
	public void TimedHistoryVerifiesAllBlocksAndShortTail()
	{
		var data = Data(2 * 1024 * 1024 + 17);
		using var input = new MemoryStream(data);
		var timing = new ProtectedPdfStore.HistoryTiming();
		var id = Guid.NewGuid();
		Assert.True(Store.PrepareHistory(id, Source, input, Hash(data), timing));
		Store.CommitHistory(id, Source, Hash(data));
		Assert.Equal(data, Store.Read(Assert.Single(Store.List(LocalPdfKind.History).Files)));
		Assert.True(timing.EncodeMs > 0 && timing.ReadbackMs > 0);
		Assert.True(timing.ReadMs > 0 && timing.EncryptMs > 0 && timing.WriteMs > 0);
		Assert.True(timing.ReadMs + timing.EncryptMs + timing.WriteMs <= timing.EncodeMs);
	}

	[Fact]
	public void OnlyTheCurrentAuthenticatedGenerationCanBeReused()
	{
		var data = Data();
		var item = Store.SaveRecovery(Guid.NewGuid(), Source, data);
		Assert.Equal(item, Refresh(item, data));
		var newer = Store.SaveRecovery(item.Id, Source, data);
		Assert.NotEqual(item.Generation, newer.Generation);
		var restored = Refresh(item, data);
		Assert.NotEqual(newer.Generation, restored.Generation);
		Assert.NotEqual(item.Generation, restored.Generation);
		Store.Dismiss(restored);
		var visible = Refresh(restored, data);
		Assert.NotEqual(restored.Generation, visible.Generation);
		Assert.False(Store.Dismissed(visible));
		Store.Configure(new(Recovery: false));
		Assert.Throws<IOException>(() => Refresh(visible, data));
	}

	[Fact]
	public void SameLengthChangesAndDifferentSourcesMustReplaceTheSnapshot()
	{
		var data = Data();
		var first = Store.SaveRecovery(Guid.NewGuid(), Source, data);
		data[^1] ^= 1;
		var second = Refresh(first, data);
		Assert.NotEqual(first.Generation, second.Generation);
		Assert.Equal(data, Store.Read(second));
		var other = Store.SaveRecovery(first.Id, Source + ".other", data);
		var current = Refresh(other, data);
		Assert.Equal(Source, current.Source);
		Assert.NotEqual(other.Generation, current.Generation);
	}

	[Fact]
	public void CorruptOrMissingRecoveryMustBeRepublished()
	{
		var data = Data(1024 * 1024 + 17);
		var first = Store.SaveRecovery(Guid.NewGuid(), Source, data);
		var file = Directory.GetFiles(Path.Combine(_root, "Snapshots"), "*.lyfull").Single();
		var raw = File.ReadAllBytes(file);
		raw[^1] ^= 1;
		File.WriteAllBytes(file, raw);
		var repaired = Refresh(first, data);
		Assert.NotEqual(first.Generation, repaired.Generation);
		Assert.Equal(data, Store.Read(repaired));
		File.Delete(file);
		var replaced = Refresh(repaired, data);
		Assert.NotEqual(repaired.Generation, replaced.Generation);
		Assert.Equal(data, Store.Read(replaced));
	}

	[Fact]
	public void OriginalBackupNeverReusesTheSnapshotOrAnotherOriginal()
	{
		var data = Data();
		var item = Store.SaveRecovery(Guid.NewGuid(), Source, data);
		var backup = Refresh(item, data, original: true);
		Assert.Equal(LocalPdfKind.Original, backup.Kind);
		var next = Refresh(backup, data, original: true);
		Assert.NotEqual(backup.Generation, next.Generation);
		Assert.Equal(item, Refresh(item, data));
		Assert.Equal(data, Store.Read(next));
	}

	[Fact]
	public void StreamRecoveryAndHistoryPreserveBlockBoundaries()
	{
		var data = Data(2 * 1024 * 1024 + 7);
		using var input = new MemoryStream(data, false);
		input.Position = input.Length;
		var checkpoint = Store.SaveRecoveryStream(Guid.NewGuid(), Source, input);
		Assert.True(input.CanRead);
		Assert.Equal(data, Store.Read(checkpoint));
		var id = Save(data);
		var history = Assert.Single(Store.List(LocalPdfKind.History).Files);
		Assert.Equal(data, Store.Read(history));
		var encoded = File.ReadAllBytes(History(id));
		encoded[^1] ^= 1;
		File.WriteAllBytes(History(id), encoded);
		Assert.Throws<IOException>(() => Store.Read(history));
	}

	[Fact]
	public void ProtectedSettingsFailClosedAndSourceExclusionsApply()
	{
		var store = Store;
		Assert.Equal(new DocumentProtectionOptions(), store.Options());
		store.Configure(new(Excluded: [Source], SharedHistory: false));
		Assert.False(Store.Options().Includes(Source.ToUpperInvariant()));
		Assert.False(Store.PrepareHistory(Guid.NewGuid(), Source, new MemoryStream(Data()), ""));
		Assert.False(Store.PrepareHistory(Guid.NewGuid(), @"\\unconnected\share\file.pdf", new MemoryStream(Data()), ""));
		Assert.Throws<IOException>(() => Store.SaveRecovery(Guid.NewGuid(), Source, Data()));
		var prefs = Path.Combine(_root, "protection.settings");
		Assert.DoesNotContain("sensitive-drawing", Encoding.UTF8.GetString(File.ReadAllBytes(prefs)));
		File.WriteAllText(prefs, "broken");
		Assert.Throws<IOException>(() => Store.Options());
		Assert.Throws<IOException>(() => Store.PrepareHistory(Guid.NewGuid(), Source, new MemoryStream(Data()), ""));
	}

	[Fact]
	public void DirectoryExclusionUsesACompletePathSegment()
	{
		var path = Path.Combine(_root, "Private");
		Store.Configure(new(Excluded: [path + Path.DirectorySeparatorChar]));
		Assert.False(Store.Options().Includes(Path.Combine(path, "a", "drawing.pdf")));
		Assert.True(Store.Options().Includes(Path.Combine(path + "2", "drawing.pdf")));
		Assert.True(Store.Options().Includes(Source));
	}

	[Fact]
	public void IndependentTogglesAndCapacityBounds()
	{
		Assert.Throws<InvalidDataException>(() => Store.Configure(new(Versions: 0)));
		Store.Configure(new(Recovery: false));
		Assert.Throws<IOException>(() => Store.SaveRecovery(Guid.NewGuid(), Source, Data()));
		Save(Data());
		Store.Configure(new(History: false));
		Assert.False(Store.PrepareHistory(Guid.NewGuid(), Source, new MemoryStream(Data()), ""));
		Store.SaveRecovery(Guid.NewGuid(), "", Data());
		Assert.Single(Store.List(LocalPdfKind.Snapshot).Files);
	}

	[Fact]
	public void ActiveRecoveryIsPrivateAndOldReadsCannotRemoveNewerVersions()
	{
		Guid id = Guid.NewGuid();
		var first = Store.SaveRecovery(id, Source, Data());
		var other = new ProtectedPdfStore(_root, (_, _) => true);
		Assert.Empty(other.List(LocalPdfKind.Snapshot).Files);
		Assert.Throws<IOException>(() => other.Read(first));
		Assert.Throws<IOException>(() => other.Delete(first));
		Store.Dismiss(first);
		Assert.True(Store.Dismissed(first));
		var data = Data(2 * 1024 * 1024 + 93);
		var newer = Store.SaveRecovery(id, Source, data);
		Assert.False(Store.Dismissed(newer));
		Assert.Throws<InvalidDataException>(() => Store.Delete(first));
		Assert.Equal(data, Store.Read(newer));
		Store.Delete(newer);
		Assert.Empty(Store.List(LocalPdfKind.Snapshot).Files);
	}

	[Fact]
	public void FailedReplacementKeepsPreviousSnapshot()
	{
		var id = Guid.NewGuid();
		var data = Data();
		var first = Store.SaveRecovery(id, Source, data);
		var file = Directory.GetFiles(Path.Combine(_root, "Snapshots"), "*.lyfull").Single();
		using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
			Assert.True(Record.Exception(() => Store.SaveRecovery(id, Source, Data())) is IOException or UnauthorizedAccessException);
		Assert.Equal(data, Store.Read(first));
		Assert.Empty(Directory.GetFiles(_root, "*.writing", SearchOption.AllDirectories));
	}

	[Fact]
	public void CorruptEncryptedBlockNeverExports()
	{
		var data = Encoding.UTF8.GetBytes("%PDF-1.7\nsecret design text\n%%EOF");
		var id = Save(data);
		var entry = Store.List(LocalPdfKind.History).Files.Single();
		var bytes = File.ReadAllBytes(History(id));
		Assert.DoesNotContain("secret design", Encoding.UTF8.GetString(bytes));
		Assert.DoesNotContain("sensitive-drawing", Encoding.UTF8.GetString(bytes));
		bytes[^1] ^= 0x70;
		File.WriteAllBytes(History(id), bytes);
		Assert.Throws<IOException>(() => Store.Read(entry));
		File.WriteAllBytes(History(id), [1,2,3]);
		Assert.Equal(1, Store.List(LocalPdfKind.History).Unreadable);
		Assert.True(File.Exists(History(id)));
	}

	[Fact]
	public void HistoryRotatesOnlyAfterSuccessfulPublicationAndNeverRemovesRecovery()
	{
		var snapshot = Store.SaveRecovery(Guid.NewGuid(), Source, Data());
		var first = Save(Data());
		Save(Data()); Save(Data());
		var attempt = Save(Data(), false);
		Assert.True(File.Exists(History(first)));
		Store.AbortHistory(attempt);
		Assert.True(File.Exists(History(first)));
		var latest = Data();
		Save(latest);
		Assert.False(File.Exists(History(first)));
		Assert.Equal(3, Store.List(LocalPdfKind.History).Files.Length);
		Assert.Equal(latest, Store.Read(Store.List(LocalPdfKind.History).Files.First()));
		Save(Data(), path: Source + ".pdf");
		Assert.Equal(4, Store.Trim(DateTimeOffset.UtcNow.AddDays(15)));
		Assert.Equal(snapshot, Store.List(LocalPdfKind.Snapshot).Files.Single());
	}

	[Fact]
	public void GlobalBudgetIsSeparateFromSourceCount()
	{
		Store.Configure(new(CapacityMiB: 1));
		Save(Data(600000));
		var committed = Save(Data(700000), path: Source + ".pdf");
		Assert.Equal(committed, Store.List(LocalPdfKind.History).Files.Single().Id);
		Assert.Throws<IOException>(() => Save(Data(1048577)));
		Assert.Equal(committed, Store.List(LocalPdfKind.History).Files.Single().Id);
	}

	[Fact]
	public void MismatchedDigestDoesNotCreateOrEvictAVersion()
	{
		var original = Save(Data());
		Assert.Throws<InvalidDataException>(() => Store.PrepareHistory(Guid.NewGuid(), Source, new MemoryStream(Data()), Hash(Data())));
		Assert.Equal(original, Store.List(LocalPdfKind.History).Files.Single().Id);
		Assert.Empty(Directory.GetFiles(_root, "*.lypending", SearchOption.AllDirectories));
	}

	[Fact]
	public void SameNameDifferentDirectorySurvivesRetention()
	{
		Store.Configure(new(Versions: 1));
		var first = Save(Data());
		var other = Save(Data(), path: Path.Combine(_root, "other", Path.GetFileName(Source)));
		var current = Save(Data());
		Assert.False(File.Exists(History(first)));
		Assert.True(File.Exists(History(other)));
		Assert.True(File.Exists(History(current)));
	}

	[Fact]
	public void PendingOriginalIsNotRotatedOrExposedBeforeConfirmation()
	{
		var bytes = Data();
		var pending = Save(bytes, false);
		Assert.Empty(Store.List(LocalPdfKind.History).Files);
		Assert.Equal(0, Store.Trim(DateTimeOffset.UtcNow.AddDays(20)));
		Assert.Throws<InvalidDataException>(() => Store.CommitHistory(pending, Source, Hash(Data())));
		Store.CommitHistory(pending, Source, Hash(bytes));
		var verified = Store.List(LocalPdfKind.History).Files.Single();
		Assert.Equal(bytes, Store.Read(verified));
		Assert.Equal(0, Store.Trim(verified.Written.AddDays(13)));
		Assert.Equal(1, Store.Trim(verified.Written.AddDays(15)));
	}

	[Fact]
	public void PendingCopyRequiresMatchingInactiveSaveAndNewName()
	{
		var store = Store;
		var data = Data(1048590);
		var id = Save(data, false);
		using var process = System.Diagnostics.Process.GetCurrentProcess();
		var stamp = new SaveFileVersion("test", Hash(data), data.Length);
		var entry = new InterruptedSave(id, process.Id, process.StartTime.ToUniversalTime().Ticks,
			DateTimeOffset.Now, Source, stamp, stamp, null);
		Assert.True(store.HasPendingOriginal(entry));
		Assert.Throws<InvalidDataException>(() => new ProtectedPdfStore(_root, (_, _) => true).HasPendingOriginal(entry));
		Assert.Throws<InvalidDataException>(() => store.HasPendingOriginal(entry with { ProcessId = 0 }));
		Assert.Throws<InvalidDataException>(() => store.HasPendingOriginal(entry with { Target = Source + ".pdf" }));
		Assert.Throws<IOException>(() => store.CopyPendingOriginal(entry, Source));
		Assert.Throws<IOException>(() => store.CopyPendingOriginal(entry, entry.Backup));
		var copy = Path.Combine(_root, "copy.pdf");
		store.CopyPendingOriginal(entry, copy);
		Assert.Throws<IOException>(() => store.CopyPendingOriginal(entry, copy));
		Assert.Equal(data, File.ReadAllBytes(copy));
		Assert.True(store.HasPendingOriginal(entry));
		Assert.Empty(store.List(LocalPdfKind.History).Files);
		store.AbortHistory(id);
		Assert.False(store.HasPendingOriginal(entry));
	}

	public void Dispose() => Directory.Delete(_root, true);
}
