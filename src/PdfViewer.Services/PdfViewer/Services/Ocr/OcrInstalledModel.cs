using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PdfViewer.Services.Ocr;

public sealed record OcrInstalledModel(string Directory, OcrModelManifest Manifest)
{
	public string File(string name)
	{
		return Path.Combine(Directory, name);
	}

	public void VerifyFiles()
	{
		OcrModelFile[] files = Manifest.Files;
		foreach (OcrModelFile ocrModelFile in files)
		{
			if (!Regex.IsMatch(ocrModelFile.Name, "^[A-Za-z0-9][A-Za-z0-9_.-]{0,100}$") || ocrModelFile.Name.Contains(".."))
			{
				throw new IOException("模型文件名无效。");
			}
			FileInfo fileInfo = new FileInfo(File(ocrModelFile.Name));
			if (!fileInfo.Exists || fileInfo.Length != ocrModelFile.Size)
			{
				throw new IOException("模型文件缺失或大小不符：" + ocrModelFile.Name);
			}
			using FileStream source = fileInfo.OpenRead();
			if (!Convert.ToHexString(SHA256.HashData(source)).Equals(ocrModelFile.Sha256, StringComparison.OrdinalIgnoreCase))
			{
				throw new IOException("模型文件校验失败：" + ocrModelFile.Name);
			}
		}
	}
}
