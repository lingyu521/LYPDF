using PdfViewer.Automation;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AutomationPathPolicyTests : IDisposable
{
    // The build output is the local fixture volume. Sandboxed system temp can
    // permit creation but forbid publish-by-handle, exercised separately below.
    private readonly DirectoryInfo _root = Directory.CreateDirectory(
        Path.Combine(AppContext.BaseDirectory, "lypdf-path-" + Guid.NewGuid().ToString("N")));
    private readonly string _input;
    private readonly string _output;
    private readonly AutomationGrant _grant;
    private readonly AutomationPathPolicy _policy;

    public AutomationPathPolicyTests()
    {
        _input = _root.CreateSubdirectory("源图纸").FullName;
        _output = _root.CreateSubdirectory("授权输出").FullName;
        _grant = new AutomationGrant
        {
            Enabled = true,
            AllowCreateOutputs = true,
            WorkspaceRoots = [_input],
            OutputRoots = [_output]
        };
        _policy = new AutomationPathPolicy(_grant);
    }

    [Fact]
    public async Task AuthorizedReadStageAndCommitPreserveBytes()
    {
        string source = Path.Combine(_input, "一号图.pdf");
        string stage = Path.Combine(_output, "一号图.lypdf-tmp");
        string target = Path.Combine(_output, "一号图.pdf");
        byte[] contents = "%PDF-1.7\n%test\n"u8.ToArray();
        File.WriteAllBytes(source, contents);
        using (_policy.PinInputDirectory(_input))
        using (_policy.PinOutputDirectory(stage))
        await using (var read = _policy.OpenInputFile(source))
        await using (var write = _policy.CreateOutputFile(stage))
            await read.CopyToAsync(write);

        Assert.Equal(target, _policy.CommitNewOutput(stage, target));
        Assert.False(File.Exists(stage));
        Assert.Equal(contents, File.ReadAllBytes(source));
        Assert.Equal(contents, File.ReadAllBytes(target));
    }

    [Fact]
    public void TemporaryVolumeCommitPublishesExactlyOnceOrReturnsSpecificPermissionError()
    {
        var temp = Directory.CreateTempSubdirectory("lypdf-path-");
        try
        {
            var policy = new AutomationPathPolicy(_grant with { OutputRoots = [temp.FullName] });
            string stage = Path.Combine(temp.FullName, "temp.lypdf-tmp");
            string target = Path.Combine(temp.FullName, "temp.pdf");
            using (var file = policy.CreateOutputFile(stage))
                file.WriteByte(32);
            try
            {
                policy.CommitNewOutput(stage, target);
                Assert.Equal(new byte[] { 32 }, File.ReadAllBytes(target));
                Assert.False(File.Exists(stage));
            }
            catch (AutomationException ex) when (ex.Code == "OUTPUT_COMMIT_DENIED")
            {
                var cause = Assert.IsType<System.ComponentModel.Win32Exception>(ex.InnerException);
                Assert.Equal(5, cause.NativeErrorCode);
                Assert.False(File.Exists(target));
                Assert.Equal(new byte[] { 32 }, File.ReadAllBytes(stage));
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void PinningFutureSubdirectoryDoesNotCreateOrGrantItsParent()
    {
        string future = Path.Combine(_output, "图纸", "一层");
        using (_policy.PinOutputDirectoryTree(future))
            Assert.False(Directory.Exists(future));
        Assert.Equal("DIRECTORY_NOT_FOUND", Assert.Throws<AutomationException>(() =>
            _policy.CreateOutputFile(Path.Combine(future, "drawing.pdf"))).Code);
        Assert.Equal("PATH_NOT_AUTHORIZED", Assert.Throws<AutomationException>(() =>
            _policy.PinOutputDirectoryTree(_root.FullName)).Code);
    }

    [Fact]
    public void OutputPermissionIsIndependentAndCheckedAgainAtCommit()
    {
        string stage = Path.Combine(_output, "staged.pdf");
        string target = Path.Combine(_output, "new.pdf");
        using (var file = _policy.CreateOutputFile(stage))
            file.WriteByte(42);
        var revoked = new AutomationPathPolicy(_grant with { AllowCreateOutputs = false });
        Assert.Equal("OUTPUT_NOT_AUTHORIZED", Assert.Throws<AutomationException>(() =>
            revoked.CommitNewOutput(stage, target)).Code);
        Assert.Equal("PATH_NOT_AUTHORIZED", Assert.Throws<AutomationException>(() =>
            _policy.OpenInputFile(stage)).Code);
        Assert.Equal("ACCESS_DISABLED", Assert.Throws<AutomationException>(() =>
            new AutomationPathPolicy(_grant with { Enabled = false }).CreateOutputFile(target)).Code);
        Assert.False(File.Exists(target));
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(stage));
    }

    [Fact]
    public void NewTargetAppearingAfterPreflightIsNeverOverwritten()
    {
        string target = _policy.ResolveOutputFile(Path.Combine(_output, "copy.pdf"));
        string stage = Path.Combine(_output, "copy.lypdf-tmp");
        using (var stream = _policy.CreateOutputFile(stage))
            stream.WriteByte(1);
        File.WriteAllBytes(target, [2]);
        Assert.Equal("OUTPUT_EXISTS", Assert.Throws<AutomationException>(() =>
            _policy.CreateOutputFile(target)).Code);
        Assert.Equal("OUTPUT_EXISTS", Assert.Throws<AutomationException>(() =>
            _policy.CommitNewOutput(stage, target)).Code);
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(target));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(stage));
    }

    [Fact]
    public void SimilarRootNameDoesNotMatchAndCannotActAsStage()
    {
        string sibling = _root.CreateSubdirectory("授权输出2").FullName;
        string outside = Path.Combine(sibling, "outside.pdf");
        string target = Path.Combine(_output, "new.pdf");
        Assert.Equal("PATH_NOT_AUTHORIZED", Assert.Throws<AutomationException>(() =>
            _policy.CreateOutputFile(outside)).Code);
        Assert.False(File.Exists(outside));
        File.WriteAllBytes(outside, [9]);
        Assert.Equal("PATH_NOT_AUTHORIZED", Assert.Throws<AutomationException>(() =>
            _policy.CommitNewOutput(outside, target)).Code);
        Assert.False(File.Exists(target));
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(outside));
    }

    [Theory]
    [InlineData("..", "PATH_TRAVERSAL")]
    [InlineData(".", "PATH_TRAVERSAL")]
    [InlineData("drawing.pdf:stream", "INVALID_PATH")]
    [InlineData("CON.pdf", "INVALID_PATH")]
    [InlineData("drawing. ", "INVALID_PATH")]
    public void InvalidSegmentsAreRejectedBeforeCreation(string segment, string code)
    {
        Assert.Equal(code, Assert.Throws<AutomationException>(() =>
            _policy.CreateOutputFile(Path.Combine(_output, segment))).Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_output));
    }

    [Theory]
    [InlineData(@"\/network\drawings\plan.pdf")]
    [InlineData(@"/\network\drawings\plan.pdf")]
    public void MixedSeparatorsCannotTurnAnAuthorizedLocalPathIntoANetworkPath(string path)
    {
        Assert.Equal("PATH_NOT_LOCAL", Assert.Throws<AutomationException>(() =>
            AutomationPathPolicy.ValidatePath(path)).Code);
    }

    [Fact]
    public void AReadOnlyGrantCannotPinOutputOrCreateAnOutputSubtree()
    {
        var readOnly = new AutomationPathPolicy(_grant with { AllowCreateOutputs = false });
        string future = Path.Combine(_output, "new");
        Assert.Equal("OUTPUT_NOT_AUTHORIZED", Assert.Throws<AutomationException>(() =>
            readOnly.PinOutputDirectoryTree(future)).Code);
        Assert.Equal("OUTPUT_NOT_AUTHORIZED", Assert.Throws<AutomationException>(() =>
            readOnly.PinOutputDirectory(Path.Combine(_output, "new.pdf"))).Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_output));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
