// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using PdfViewer.Annotations;

namespace PdfViewer.Services.Annotations;

// SpreadsheetML with inline text. No automation server, shared string table,
// formulas, embedded images or links. Only the selected snapshot is read.
public static class IssueWorkbook
{
	private const string SheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
	private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
	private const string PackageNs = "http://schemas.openxmlformats.org/package/2006/relationships";
	private const int MaxRows = 100000;
	private const int MaxCharacters = 16 * 1024 * 1024;
	private const int MaxCell = 32767;

	public static void Export(string path, IReadOnlyList<AnnotationIssueRow> issues, bool english = false,
		CancellationToken token = default, IProgress<int>? progress = null, Func<bool>? current = null)
	{
		token.ThrowIfCancellationRequested();
		string destination = Path.GetFullPath(path);
		if (!Path.GetExtension(destination).Equals(".xlsx", StringComparison.OrdinalIgnoreCase) ||
			Path.GetFileName(destination).Contains(':')) throw new ArgumentException(english ? "Choose an .xlsx file." : "请选择 .xlsx 文件。");
		if (File.Exists(destination) || Directory.Exists(destination)) throw Exists();
		string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".lypdf-{Guid.NewGuid():N}.tmp");
		bool owned = false;
		try
		{
			using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
			{
				owned = true;
				Write(file, issues, english, token, progress);
				file.Flush(flushToDisk: true);
			}
			token.ThrowIfCancellationRequested();
			if (current != null && !current()) throw new InvalidOperationException(english ?
				"The document changed. Reopen the issue list." : "文档已变化，请重新打开问题清单。");
			token.ThrowIfCancellationRequested();
			try { File.Move(temporary, destination, overwrite: false); }
			catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { throw Exists(); }
			owned = false;
		}
		finally { if (owned) File.Delete(temporary); }

		IOException Exists() => new(english ? "The destination exists. Choose a different file name." : "目标已存在，请改名后导出。");
	}

	private static void Write(Stream stream, IReadOnlyList<AnnotationIssueRow> issues, bool english,
		CancellationToken token, IProgress<int>? progress)
	{
		string T(string zh, string en) => english ? en : zh;
		InvalidDataException Limit() => new(T("导出超限，请缩小筛选范围或检查超长文本。", "Export limit exceeded. Narrow the filter or check long text."));
		if (issues.Count is 0 or > AnnotationIssueRegister.MaxIssues) throw Limit();
		int total = 0;
		foreach (var row in issues)
		{
			token.ThrowIfCancellationRequested();
			if (row.Issue is not { IsValid: true } issue) throw new InvalidDataException(T("问题记录无效。", "Invalid issue record."));
			total = checked(total + 1 + row.Members.Length + row.Replies.Length + issue.History.Length);
			if (total > MaxRows) throw Limit();
		}
		string[] states = english ? ["Pending", "Corrected", "Awaiting review", "Resolved"] : ["待整改", "已整改", "待复核", "已解决"];
		string[] sheets = english ? ["Issues", "Annotations and replies", "Review history"] : ["问题清单", "批注与回复", "复审历史"];
		int written = 0, remaining = MaxCharacters;
		progress?.Report(0);
		using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
		WritePart("[Content_Types].xml", """
			<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
			  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
			  <Default Extension="xml" ContentType="application/xml"/>
			  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
			  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
			  <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
			  <Override PartName="/xl/worksheets/sheet3.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
			  <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
			</Types>
			""");
		WritePart("_rels/.rels", $"""
			<Relationships xmlns="{PackageNs}"><Relationship Id="rId1" Type="{RelNs}/officeDocument" Target="xl/workbook.xml"/></Relationships>
			""");
		WritePart("xl/workbook.xml", $"""
			<workbook xmlns="{SheetNs}" xmlns:r="{RelNs}"><sheets>
			  <sheet name="{sheets[0]}" sheetId="1" r:id="rId1"/><sheet name="{sheets[1]}" sheetId="2" r:id="rId2"/>
			  <sheet name="{sheets[2]}" sheetId="3" r:id="rId3"/>
			</sheets></workbook>
			""");
		WritePart("xl/_rels/workbook.xml.rels", $"""
			<Relationships xmlns="{PackageNs}">
			  <Relationship Id="rId1" Type="{RelNs}/worksheet" Target="worksheets/sheet1.xml"/>
			  <Relationship Id="rId2" Type="{RelNs}/worksheet" Target="worksheets/sheet2.xml"/>
			  <Relationship Id="rId3" Type="{RelNs}/worksheet" Target="worksheets/sheet3.xml"/>
			  <Relationship Id="rId4" Type="{RelNs}/styles" Target="styles.xml"/>
			</Relationships>
			""");
		WritePart("xl/styles.xml", $"""
			<styleSheet xmlns="{SheetNs}">
			  <fonts count="2">
			    <font><sz val="10"/><name val="Microsoft YaHei UI"/></font>
			    <font><b/><color rgb="FFFFFFFF"/><sz val="10"/><name val="Microsoft YaHei UI"/></font>
			  </fonts>
			  <fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill>
			    <fill><patternFill patternType="solid"><fgColor rgb="FF20557A"/><bgColor indexed="64"/></patternFill></fill></fills>
			  <borders count="1"><border/></borders>
			  <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
			  <cellXfs count="3"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
			    <xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment vertical="center"/></xf>
			    <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf>
			  </cellXfs>
			  <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
			</styleSheet>
			""");
		Sheet(1, [18,10,18,16,18,54,18,23,12,14,18,30,38,40,38,18],
			english ? ["Drawing", "Page", "Status", "Discipline", "Assignee", "Description", "Author", "Created", "Replies",
				"Unresolved", "Reviewer", "Last review", "Issue ID", "Annotation ID", "Copy origin", "Page label"] :
				["图号", "页码", "状态", "专业", "责任人", "问题描述", "原作者", "创建时间", "回复数", "未解决", "复审人", "最近复审时间", "问题 ID", "批注 ID", "复制来源 ID", "页面标签"]);
		Sheet(2, [38,10,18,14,18,23,54,36,40,40],
			english ? ["Issue ID", "Page", "Drawing", "Type", "Author", "Created", "Text", "Note", "Annotation ID", "Parent ID"] :
				["问题 ID", "页码", "图号", "类型", "作者", "创建时间", "内容", "备注", "批注 ID", "父批注 ID"]);
		Sheet(3, [38,10,18,10,18,16,18,18,30,54,18],
			english ? ["Issue ID", "Page", "Drawing", "No.", "Status", "Discipline", "Assignee", "Reviewer", "Reviewed at", "Review note", "Drawing override"] :
				["问题 ID", "页码", "图号", "序号", "状态", "专业", "责任人", "复审人", "复审时间", "复审意见", "手填图号"]);

		void WritePart(string name, string body)
		{
			using var part = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
			part.Write(Encoding.UTF8.GetBytes(body));
		}

		void Sheet(int number, int[] widths, string[] header)
		{
			using var part = zip.CreateEntry($"xl/worksheets/sheet{number}.xml", CompressionLevel.Fastest).Open();
			using var xml = XmlWriter.Create(part, new XmlWriterSettings { Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize });
			void Start(string name) => xml.WriteStartElement(name, SheetNs);
			void Attribute(string name, string value) => xml.WriteAttributeString(name, value);
			void End() => xml.WriteEndElement();
			Start("worksheet");
			Start("sheetViews"); Start("sheetView"); Attribute("workbookViewId", "0");
			Start("pane"); Attribute("ySplit", "1"); Attribute("topLeftCell", "A2"); Attribute("activePane", "bottomLeft");
			Attribute("state", "frozen"); End(); End(); End();
			Start("cols");
			for (int i = 0; i < widths.Length; i++)
			{
				Start("col"); Attribute("min", Number(i + 1)); Attribute("max", Number(i + 1));
				Attribute("width", Number(widths[i])); Attribute("customWidth", "1"); End();
			}
			End();
			Start("sheetData");
			int line = 0;
			Row(header);
			foreach (var row in issues)
			{
				var issue = row.Issue!;
				var currentReview = issue.Current;
				string id = issue.Id.ToString("D");
				if (number == 1)
				{
					Row(row.DrawingNumber, row.Page + 1, states[(int)currentReview.Status], currentReview.Discipline, currentReview.Assignee,
						row.Description, row.Original.Author, Date(row.Original.Created), row.Replies.Length, row.Unresolved ? 1 : 0,
						currentReview.Reviewer, DateOffset(currentReview.RecordedAt), id, row.Anchor, issue.CopyOriginId?.ToString("D") ?? "", row.Label);
				}
				else if (number == 2)
				{
					foreach (var message in row.Members.Concat(row.Replies))
						Row(id, row.Page + 1, row.DrawingNumber, message.ParentId == null ? T("批注", "Annotation") : T("回复", "Reply"),
							message.Author, Date(message.Created), message.Text, message.Note, message.Id, message.ParentId ?? "");
				}
				else
				{
					int seq = 0;
					foreach (var entry in issue.History)
						Row(id, row.Page + 1, row.DrawingNumber, ++seq, states[(int)entry.Status], entry.Discipline,
							entry.Assignee, entry.Reviewer, DateOffset(entry.RecordedAt), entry.Note, entry.DrawingNumber);
				}
			}
			End();
			Start("autoFilter"); Attribute("ref", $"A1:{(char)('A' + widths.Length - 1)}{Number(line)}"); End();
			End();

			void Row(params object[] values)
			{
				token.ThrowIfCancellationRequested();
				Start("row"); Attribute("r", Number(++line));
				if (line == 1) { Attribute("ht", "24"); Attribute("customHeight", "1"); }
				for (int i = 0; i < values.Length; i++)
				{
					Start("c"); Attribute("r", ((char)('A' + i)) + Number(line)); Attribute("s", line == 1 ? "1" : "2");
					if (values[i] is int count) xml.WriteElementString("v", SheetNs, Number(count));
					else
					{
						string text = (string)values[i];
						if (text.Length > MaxCell || (remaining -= text.Length) < 0) throw Limit();
						Attribute("t", "inlineStr");
						Start("is"); Start("t"); xml.WriteAttributeString("xml", "space", null, "preserve");
						xml.WriteString(EscapeExcelText(text)); End(); End();
					}
					End();
				}
				End();
				if (line > 1 && (++written % 128 == 0 || written == total)) progress?.Report(written * 100 / total);
			}
		}

		static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
		static string Date(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
		static string DateOffset(DateTimeOffset time) => time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
	}

	// An XLSX consumer decodes _x000D_ and similar escapes even in inline text.
	// Quote literal escape prefixes; encode XML-forbidden controls without dropping them.
	private static string EscapeExcelText(string value)
	{
		StringBuilder? result = null;
		int start = 0;
		for (int i = 0; i < value.Length; i++)
		{
			char c = value[i];
			if (char.IsSurrogatePair(value, i)) { i++; continue; }
			bool prefix = c == '_' && i + 6 < value.Length && value[i + 1] is 'x' or 'X' && value[i + 6] == '_' &&
				ushort.TryParse(value.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);
			if (!prefix && XmlConvert.IsXmlChar(c)) continue;
			result ??= new StringBuilder(value.Length);
			result.Append(value, start, i - start).Append("_x").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append('_');
			start = i + 1;
		}
		return result?.Append(value, start, value.Length - start).ToString() ?? value;
	}
}
