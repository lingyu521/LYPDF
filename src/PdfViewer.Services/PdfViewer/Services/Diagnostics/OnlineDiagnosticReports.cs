using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace PdfViewer.Services.Diagnostics;

public sealed class OnlineDiagnosticReports : IDisposable
{
	public static Uri PublicEndpoint { get; } = new("https://www.ruiyuzhishu.cn/api/v1/diagnostics/events");
	public static Uri DeletionPage { get; } = new("https://www.ruiyuzhishu.cn/diagnostics/#delete");

	private const int MaximumLocalBytes = 64 * 1024;
	private const int MaximumReceiptBytes = 4096;
	private const int MaximumStoredReports = 256;
	private const int MaximumMemoryReports = 16;
	// LogPlatform applies these bounds to occurredAt using its own clock.
	private const int MaximumEventAgeDays = 7;
	private const int MaximumFutureMinutes = 5;
	private const string FailureStep = "wait_cad_worker_result";
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
	{
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		AllowDuplicateProperties = false,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		WriteIndented = true
	};

	private readonly string _folder;
	private readonly string _version;
	private readonly string _build;
	private readonly string _os;
	private readonly Uri _endpoint;
	private readonly HttpClient _http;
	private readonly object _gate = new();
	private readonly Dictionary<Guid, Report> _unwritten = [];
	private readonly SemaphoreSlim _sending = new(1);

	private OnlineDiagnosticReports(string folder, string version, string build, string os, Uri endpoint, X509Certificate2? isolatedAuthority)
	{
		_folder = folder;
		_version = version;
		_build = build;
		_os = os;
		_endpoint = endpoint;
		var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
		if (isolatedAuthority != null)
		{
			// Per-connection trust for the local acceptance server. The Windows trust store is untouched.
			var policy = new X509ChainPolicy
			{
				TrustMode = X509ChainTrustMode.CustomRootTrust,
				RevocationMode = X509RevocationMode.NoCheck
			};
			policy.CustomTrustStore.Add(isolatedAuthority);
			handler.SslOptions.CertificateChainPolicy = policy;
			handler.UseProxy = false;
		}
		_http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
	}

	public static OnlineDiagnosticReports? OpenPublishedReader(string directory, string? storageDirectory = null,
		Uri? isolatedEndpoint = null, X509Certificate2? isolatedAuthority = null)
	{
		if (!OperatingSystem.IsWindows() || RuntimeInformation.OSArchitecture != Architecture.X64
			|| RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
		if ((isolatedAuthority != null && isolatedEndpoint == null) || (isolatedEndpoint != null
			&& (!isolatedEndpoint.IsAbsoluteUri || isolatedEndpoint.Scheme != Uri.UriSchemeHttps || !isolatedEndpoint.IsLoopback
			|| isolatedEndpoint.UserInfo.Length != 0 || isolatedEndpoint.Query.Length != 0 || isolatedEndpoint.Fragment.Length != 0)))
			throw new ArgumentException("The diagnostics test endpoint must be local HTTPS.", nameof(isolatedEndpoint));

		try
		{
			using JsonDocument manifest = JsonDocument.Parse(ReadBounded(Path.Combine(directory, "artifact.json")));
			JsonElement root = manifest.RootElement;
			string? version = root.GetProperty("version").GetString();
			string? build = root.GetProperty("buildId").GetString();
			if (root.GetProperty("configuration").GetString() != "Release" || ProductInfo.Version != version
				|| !ValidIdentity(version, build) || !MatchesPublishedAssemblies(directory, root)) return null;

			storageDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
				"LYPDF", "OnlineDiagnostics");
			return new OnlineDiagnosticReports(storageDirectory, version!, build!, WindowsVersion(),
				isolatedEndpoint ?? PublicEndpoint, isolatedAuthority);
		}
		catch (Exception error) when (IsLocalError(error) || error is InvalidOperationException or KeyNotFoundException)
		{
			return null;
		}
	}

	public void RecordCadWorkerExit(int exitCode, DateTimeOffset occurredAt)
	{
		if (exitCode == 0) return;
		var id = Guid.NewGuid();
		var report = new Report(id, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),
			SerializeReport(id, _version, _build, _os, occurredAt.ToUniversalTime(), WindowsExitCode(exitCode)), null) { NeverSubmitted = true };
		lock (_gate)
		{
			try
			{
				using var lease = new StorageLease();
				Store(report, creating: true);
			}
			catch (Exception error) when (IsLocalError(error))
			{
				// Never evict an earlier report or its withdrawal credential for a new crash.
				if (_unwritten.Count < MaximumMemoryReports) _unwritten[id] = report;
			}
		}
	}

	public ReportList Read()
	{
		lock (_gate)
		{
			var reports = new Dictionary<Guid, Report>(_unwritten);
			bool storageIssue = _unwritten.Count > 0;
			int storedCount = 0;
			try
			{
				foreach (string path in Directory.EnumerateFiles(_folder, "*.report"))
				{
					try
					{
						storedCount++;
						using var lease = new StorageLease();
						Report report = Unseal(path);
						if (IsExpired(path, report))
						{
							File.Delete(path);
							storedCount--;
						}
						else
							reports[report.EventId] = report;
					}
					catch (Exception error) when (IsLocalError(error)) { storageIssue = true; }
				}
			}
			catch (DirectoryNotFoundException) { }
			catch (Exception error) when (IsLocalError(error)) { storageIssue = true; }
			return new ReportList(reports.Values.OrderByDescending(report => report.OccurredAt).ToArray(), storageIssue)
			{
				CapacityReached = storedCount >= MaximumStoredReports || _unwritten.Count >= MaximumMemoryReports
			};
		}
	}

	// Serialize only local state changes, never an HTTP request. A record loses
	// its expiry flag *before* any transmission, including one with a lost reply.
	private sealed class StorageLease : IDisposable
	{
		private readonly Mutex _mutex = new(false, @"Local\LYPDF.OnlineDiagnosticStorage");

		internal StorageLease()
		{
			try
			{
				if (!_mutex.WaitOne(TimeSpan.FromSeconds(2))) throw new IOException("Diagnostic storage is busy.");
			}
			catch (AbandonedMutexException) { }
			catch { _mutex.Dispose(); throw; }
		}

		public void Dispose() { _mutex.ReleaseMutex(); _mutex.Dispose(); }
	}

	private static bool IsExpired(string path, Report record) =>
		record.NeverSubmitted && !record.Delivered && File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-30)
		&& (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

	public void PruneExpired()
	{
		if (!Directory.Exists(_folder)) return;
		lock (_gate)
		{
			try
			{
				foreach (string path in Directory.EnumerateFiles(_folder, "*.report"))
				{
					try
					{
						if (File.GetLastWriteTimeUtc(path) >= DateTime.UtcNow.AddDays(-30)) continue;
						using var lease = new StorageLease();
						if (IsExpired(path, Unseal(path))) File.Delete(path);
					}
					catch (Exception error) when (IsLocalError(error)) { }
				}
			}
			catch (Exception error) when (IsLocalError(error)) { }
		}
	}

	public bool RemoveLocal(Report preview)
	{
		if (!_sending.Wait(0)) return false;
		try
		{
			lock (_gate)
			{
				using var lease = new StorageLease();
				string path = ReportPath(preview.EventId);
				bool memoryOnly = _unwritten.TryGetValue(preview.EventId, out var report);
				report ??= Unseal(path);
				if (report.Body != preview.Body || report.DeletionKey != preview.DeletionKey ||
					report.Delivered != preview.Delivered || report.NeverSubmitted != preview.NeverSubmitted) return false;
				if (memoryOnly) return _unwritten.Remove(preview.EventId);
				File.Delete(path);
				return true;
			}
		}
		catch (Exception error) when (IsLocalError(error)) { return false; }
		finally { _sending.Release(); }
	}

	// Call only after the user has confirmed the exact preview body.
	public async Task<ReportSendResult> SendConfirmedAsync(Report preview, CancellationToken cancellationToken = default)
	{
		await _sending.WaitAsync(cancellationToken).ConfigureAwait(false);
		FileStream? inFlight = null;
		try
		{
			Report pending;
			lock (_gate)
			{
				try
				{
					using var lease = new StorageLease();
					pending = _unwritten.TryGetValue(preview.EventId, out var unwritten) ? unwritten : Unseal(ReportPath(preview.EventId));
					if (pending.Body != preview.Body || pending.DeletionKey != preview.DeletionKey)
						return ReportSendResult.LocalStorageFailed;
					if (pending.Delivered) return ReportSendResult.Delivered;
					if (!pending.WithinSubmissionWindow) return ReportSendResult.OutsideSubmissionWindow;
					if (unwritten != null || pending.NeverSubmitted)
					{
						pending = new Report(pending.EventId, pending.DeletionKey, pending.Body, null);
						Store(pending, creating: unwritten != null);
						_unwritten.Remove(pending.EventId);
					}
					// Protect only this credential during HTTP. Other windows can still
					// work with unrelated reports. Windows closes the handle on exit.
					inFlight = new FileStream(ReportPath(pending.EventId), FileMode.Open, FileAccess.Read, FileShare.None);
				}
				catch (Exception error) when (IsLocalError(error)) { return ReportSendResult.LocalStorageFailed; }
			}

			Receipt? receipt;
			using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			deadline.CancelAfter(TimeSpan.FromSeconds(15));
			try
			{
				using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
				request.Headers.Add("X-Report-Deletion-Key", pending.DeletionKey);
				request.Content = new StringContent(pending.Body, Encoding.UTF8, "application/json");
				using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
				if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
					return ReportSendResult.ServerRejected;
				using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
				var bytes = new byte[MaximumReceiptBytes + 1];
				int count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, deadline.Token).ConfigureAwait(false);
				if (count > MaximumReceiptBytes) return ReportSendResult.InvalidReceipt;
				receipt = JsonSerializer.Deserialize<Receipt>(bytes.AsSpan(0, count), Json);
				if (!ValidReceipt(receipt, pending.EventId)) return ReportSendResult.InvalidReceipt;
			}
			catch (JsonException) { return ReportSendResult.InvalidReceipt; }
			catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
			{
				return ReportSendResult.NetworkFailed;
			}

			lock (_gate)
			{
				try
				{
					using var lease = new StorageLease();
					inFlight.Dispose();
					inFlight = null;
					Report current = Unseal(ReportPath(pending.EventId));
					if (current.Body != pending.Body || current.DeletionKey != pending.DeletionKey || current.NeverSubmitted)
						return ReportSendResult.ReceiptStorageFailed;
					if (current.Delivered) return ReportSendResult.Delivered;
					Store(new Report(pending.EventId, pending.DeletionKey, pending.Body, receipt));
				}
				catch (Exception error) when (IsLocalError(error)) { return ReportSendResult.ReceiptStorageFailed; }
			}
			return ReportSendResult.Delivered;
		}
		finally
		{
			try { inFlight?.Dispose(); }
			finally { _sending.Release(); }
		}
	}

	private static bool ValidReceipt(Receipt? receipt, Guid expectedId) =>
		receipt != null && receipt.EventId == expectedId && HasHexDigits(receipt.GroupId, 64)
		&& receipt.ReceivedAt is string received && Regex.IsMatch(received, @"(?:Z|[+-]\d{2}:\d{2})\z")
		&& DateTimeOffset.TryParseExact(received, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture,
			DateTimeStyles.None, out _);

	private void Store(Report report, bool creating = false)
	{
		Directory.CreateDirectory(_folder);
		if (creating && Directory.EnumerateFiles(_folder, "*.report").Take(MaximumStoredReports).Count() >= MaximumStoredReports)
			throw new IOException("Local diagnostic report limit reached.");
		string temporary = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".tmp");
		byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(
			new StoredReport(report.EventId, report.Body, report.DeletionKey, report.ServerReceipt,
				report.NeverSubmitted ? true : null), Json);
		try
		{
			byte[] encrypted = CurrentUserReportProtection.Protect(plaintext);
			using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
			{
				stream.Write(encrypted);
				stream.Flush(flushToDisk: true);
			}
			File.Move(temporary, ReportPath(report.EventId), overwrite: !creating);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(plaintext);
			try { File.Delete(temporary); }
			catch (Exception error) when (IsLocalError(error)) { }
		}
	}

	private Report Unseal(string path)
	{
		byte[] plaintext = CurrentUserReportProtection.Unprotect(ReadBounded(path));
		try
		{
			StoredReport? data = JsonSerializer.Deserialize<StoredReport>(plaintext, Json);
			if (data == null || data.EventId == Guid.Empty || Path.GetFileName(path) != data.EventId.ToString("N") + ".report"
				|| !HasHexDigits(data.DeletionKey, 64) || data.Body == null
				|| data.Receipt != null && !ValidReceipt(data.Receipt, data.EventId))
				throw new InvalidDataException("The protected diagnostic record is invalid.");

			EventPayload? body = JsonSerializer.Deserialize<EventPayload>(data.Body, Json);
			if (body == null || !ValidIdentity(body.Version, body.Build) || !ValidOs(body.Os)
				|| body.OccurredAt == default || body.SystemErrorCode != null && !AllowedExitMarker(body.SystemErrorCode)
				|| data.Body != SerializeReport(data.EventId, body.Version, body.Build, body.Os, body.OccurredAt, body.SystemErrorCode))
				throw new InvalidDataException("The protected diagnostic report does not match its schema.");
			return new Report(data.EventId, data.DeletionKey, data.Body, data.Receipt)
				{ NeverSubmitted = data.NeverSubmitted == true && data.Receipt == null };
		}
		finally { CryptographicOperations.ZeroMemory(plaintext); }
	}

	private string ReportPath(Guid id) => Path.Combine(_folder, id.ToString("N") + ".report");

	private static bool MatchesPublishedAssemblies(string directory, JsonElement manifest)
	{
		JsonElement hashes = manifest.GetProperty("managedSha256");
		foreach (string name in new[] { "LYPDF.WinUI.dll", "PdfViewer.Services.dll" })
		{
			using var input = File.OpenRead(Path.Combine(directory, name));
			if (!string.Equals(Convert.ToHexString(SHA256.HashData(input)), hashes.GetProperty(name).GetString(),
				StringComparison.OrdinalIgnoreCase)) return false;
		}
		return true;
	}

	private static byte[] ReadBounded(string path)
	{
		using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
		if (input.Length is <= 0 or > MaximumLocalBytes) throw new InvalidDataException("Unexpected diagnostic file size.");
		var data = new byte[(int)input.Length];
		input.ReadExactly(data);
		return data;
	}

	private static string SerializeReport(Guid id, string version, string build, string os, DateTimeOffset time, string? code) =>
		JsonSerializer.Serialize(new EventPayload(1, "prototype-v1", id, "lypdf", "preview", version, build, os, "x64", time,
			"cad_export_worker_failed", "cad-export", "error", "CadExportWorkerError",
			"CAD export worker exited unexpectedly", [], FailureStep, code), Json);

	private static string? WindowsExitCode(int value)
	{
		string marker = $"ntstatus:0x{unchecked((uint)value):X8}";
		return AllowedExitMarker(marker) ? marker : null;
	}

	private static bool AllowedExitMarker(string value) => value is
		"ntstatus:0xC0000005" or "ntstatus:0xC000001D" or "ntstatus:0xC0000094" or
		"ntstatus:0xC00000FD" or "ntstatus:0xC0000374" or "ntstatus:0xC0000409";

	private static bool HasHexDigits(string? value, int count) =>
		value?.Length == count && value.All(char.IsAsciiHexDigit);

	private static bool ValidIdentity(string? version, string? build) =>
		version is { Length: <= 40 } && Regex.IsMatch(version, @"\A[0-9][A-Za-z0-9.-]+\z")
		&& build is { Length: > 9 and <= 64 } && Regex.IsMatch(build, @"\A[0-9]{8}-[A-Za-z0-9-]+\z");

	private static bool ValidOs(string? os) =>
		os is not null && Regex.IsMatch(os, @"\AWindows (?:10|11)(?: [0-9]{2}H[12])?\z");

	private static string WindowsVersion()
	{
		string os = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Windows 11" : "Windows 10";
		try
		{
			string? version = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
				"DisplayVersion", null) as string;
			string candidate = $"{os} {version}";
			return ValidOs(candidate) ? candidate : os;
		}
		catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
		{
			return os;
		}
	}

	private static bool IsLocalError(Exception error) =>
		error is IOException or UnauthorizedAccessException or System.Security.SecurityException or
			JsonException or InvalidDataException or CryptographicException or Win32Exception;

	public void Dispose()
	{
		_http.Dispose();
		_sending.Dispose();
	}

	public sealed class Report
	{
		internal Report(Guid eventId, string deletionKey, string body, Receipt? receipt)
		{
			EventId = eventId;
			DeletionKey = deletionKey;
			Body = body;
			ServerReceipt = receipt;
			using JsonDocument document = JsonDocument.Parse(body);
			OccurredAt = document.RootElement.GetProperty("occurredAt").GetDateTimeOffset();
		}

		public Guid EventId { get; }
		public string Body { get; }
		public DateTimeOffset OccurredAt { get; }
		public bool Delivered => ServerReceipt != null;
		public bool DeliveryUnknown => !NeverSubmitted && !Delivered;
		public bool WithinSubmissionWindow
		{
			get
			{
				DateTimeOffset now = DateTimeOffset.UtcNow;
				return OccurredAt >= now.AddDays(-MaximumEventAgeDays) && OccurredAt <= now.AddMinutes(MaximumFutureMinutes);
			}
		}
		internal bool NeverSubmitted { get; init; }
		internal string DeletionKey { get; }
		internal Receipt? ServerReceipt { get; }
		public string GetDeletionKey() => DeletionKey;
	}

	public sealed record ReportList(IReadOnlyList<Report> Reports, bool StorageIssue)
	{
		public bool CapacityReached { get; init; }
	}

	internal sealed record Receipt(Guid EventId, string? GroupId, string? ReceivedAt);
	private sealed record StoredReport(Guid EventId, string Body, string DeletionKey, Receipt? Receipt, bool? NeverSubmitted = null);

	private sealed record EventPayload(int SchemaVersion, string ConsentVersion, Guid EventId, string ProductId,
		string Environment, string Version, string Build, string Os, string Architecture, DateTimeOffset OccurredAt,
		string ErrorCode, string Module, string Severity, string ExceptionType, string Summary, string[] StackFrames,
		string FailureStep, string? SystemErrorCode);
}

public enum ReportSendResult
{
	Delivered,
	LocalStorageFailed,
	NetworkFailed,
	ServerRejected,
	InvalidReceipt,
	ReceiptStorageFailed,
	OutsideSubmissionWindow
}

