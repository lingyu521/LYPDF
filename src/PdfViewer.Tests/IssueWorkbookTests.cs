// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Xml.Linq;
using PdfViewer.Annotations;
using PdfViewer.Services.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class IssueWorkbookTests : IDisposable
{
	private readonly string _folder = Directory.CreateTempSubdirectory("issue-tests-").FullName;
	private string FileName => Path.Combine(_folder, "issues.xlsx");
	public void Dispose()
	{
		File.Delete(FileName);
		Directory.Delete(_folder);
	}

	private static AnnotationIssueRow Sample()
	{
		var page = AnnotationIssueTests.Items();
		page[0].Author = "+设计甲";
		page[0].IssueDescription = "=1+1";
		page[0].Note = "-原始备注";
		page[2].Text = "@SUM(A1)\n<二层> & \t留白";
		page[0].TrackingIssue = AnnotationIssue.Record(page[0].TrackingIssue,
			AnnotationIssueTests.Entry(AnnotationIssueStatus.AwaitingReview, "=HYPERLINK(\"sample\")"));
		return AnnotationIssueRegister.Read(new Dictionary<int,List<AnnotSpec>> { [1] = page }, _ => "A-101").Single();
	}

	[Fact]
	public void ThreeRealWorksheetsUseTextCellsAndKeepParentLinksAndHistory()
	{
		var sample = Sample();
		IssueWorkbook.Export(FileName, [sample]);
		using var workbook = ZipFile.OpenRead(FileName);
		Assert.NotNull(workbook.GetEntry("[Content_Types].xml"));
		Assert.NotNull(workbook.GetEntry("_rels/.rels"));
		Assert.NotNull(workbook.GetEntry("xl/_rels/workbook.xml.rels"));
		XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
		XDocument Part(string path)
		{
			using var stream = workbook.GetEntry(path)!.Open();
			return XDocument.Load(stream);
		}
		Assert.Equal(["问题清单", "批注与回复", "复审历史"], Part("xl/workbook.xml")
			.Descendants(ns + "sheet").Select(sheet => (string?)sheet.Attribute("name")));
		var sheets = Enumerable.Range(1,3).Select(i => Part($"xl/worksheets/sheet{i}.xml")).ToArray();
		Assert.Equal([2,5,3], sheets.Select(sheet => sheet.Descendants(ns + "row").Count()));
		Assert.All(sheets, sheet => Assert.Empty(sheet.Descendants(ns + "f")));
		var textCells = sheets.SelectMany(s => s.Descendants(ns + "c").Where(c => (string?)c.Attribute("t") == "inlineStr"))
			.Select(c => c.Value).ToArray();
		Assert.Contains(sample.Issue!.Id.ToString("D"), textCells);
		Assert.Contains("=1+1", textCells);
		Assert.Contains("+设计甲", textCells);
		Assert.Contains("-原始备注", textCells);
		Assert.Contains("@SUM(A1)\n<二层> & \t留白", textCells);
		Assert.Contains("=HYPERLINK(\"sample\")", textCells);
		Assert.Contains("待复核", textCells);
		Assert.Equal("r", sheets[1].Descendants(ns + "row").Last().Elements().Last().Value);
		if (Environment.GetEnvironmentVariable("LYPDF_ISSUE_OUTPUT") is { Length: > 0 } output)
			File.Copy(FileName, Path.Combine(output, "issue-sample.xlsx"), overwrite: false);
	}

	private sealed class OnProgress(Action<int> action) : IProgress<int>
	{
		public void Report(int value) => action(value);
	}

	[Fact]
	public void ExistingOrRacingDestinationIsNeverOverwritten()
	{
		File.WriteAllText(FileName, "preserve");
		Assert.Throws<IOException>(() => IssueWorkbook.Export(FileName, [Sample()]));
		Assert.Equal("preserve", File.ReadAllText(FileName));
		File.Delete(FileName);
		Assert.Throws<IOException>(() => IssueWorkbook.Export(FileName, [Sample()], progress:
			new OnProgress(done => { if (done == 100) File.WriteAllText(FileName, "won race"); })));
		Assert.Equal("won race", File.ReadAllText(FileName));
		Assert.Single(Directory.GetFiles(_folder));
	}

	[Fact]
	public void CancellationAndSourceInvalidationLeaveNoPartialOutput()
	{
		using var stop = new CancellationTokenSource();
		var row = Sample();
		Assert.Throws<OperationCanceledException>(() => IssueWorkbook.Export(FileName, Enumerable.Repeat(row, 100).ToArray(),
			token: stop.Token, progress: new OnProgress(p => { if (p > 0) stop.Cancel(); })));
		Assert.Empty(Directory.GetFiles(_folder));
		Assert.Throws<InvalidOperationException>(() => IssueWorkbook.Export(FileName, [row], current: () => false));
		Assert.Empty(Directory.GetFiles(_folder));
	}

	[Fact]
	public void InvalidExtensionRangeAndCellLimitAreRejectedBeforePublication()
	{
		var row = Sample();
		Assert.Throws<ArgumentException>(() => IssueWorkbook.Export(FileName + ".pdf", [row]));
		Assert.Throws<InvalidDataException>(() => IssueWorkbook.Export(FileName, []));
		Assert.Throws<InvalidDataException>(() => IssueWorkbook.Export(FileName, [row with { Label = new string('x', 32768) }]));
		Assert.Throws<InvalidDataException>(() => IssueWorkbook.Export(FileName, Enumerable.Repeat(row, 18000).ToArray()));
		Assert.Empty(Directory.GetFiles(_folder));
	}
}
