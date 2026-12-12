using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using PdfViewer.Services.Diagnostics;

namespace PdfViewer.Services.Updates;

public sealed record UpdatePreferenceSnapshot(bool Automatic, bool HasToken);

public sealed class UpdatePreferences
{
	private sealed record SavedSettings
	{
		public SavedSettings() { }
		public bool Automatic { get; init; }
		public string? ProtectedToken { get; init; }
		public DateTimeOffset? LastAutomaticCheckUtc { get; init; }
	}

	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
	private readonly string _directory;
	private readonly string _settingsPath;

	public UpdatePreferences(string? directory = null)
	{
		_directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "Updates");
		_settingsPath = Path.Combine(_directory, "settings.json");
	}

	public UpdatePreferenceSnapshot Snapshot()
	{
		var state = Read();
		return new(state.Automatic, state.ProtectedToken != null);
	}

	public string? SavedToken() => Decrypt(Read());

	public void SetAutomatic(bool automatic)
	{
		using var gate = EnterWriteGate();
		var state = Read();
		if (state.Automatic != automatic)
			Write(state with { Automatic = automatic });
	}

	public void SetToken(string? token)
	{
		if (token != null && !IsValidToken(token))
			throw new ArgumentException("Invalid token syntax.", nameof(token));
		string? protectedToken = null;
		if (token != null)
		{
			byte[] bytes = Encoding.ASCII.GetBytes(token);
			try
			{
				protectedToken = Convert.ToBase64String(CurrentUserReportProtection.Protect(bytes));
			}
			finally
			{
				CryptographicOperations.ZeroMemory(bytes);
			}
		}

		using var gate = EnterWriteGate();
		var state = Read();
		Write(state with { ProtectedToken = protectedToken, LastAutomaticCheckUtc = null });
	}

	public string? ClaimAutomaticCheck(DateTimeOffset now)
	{
		if (!CanCheck(Read(), now))
			return null;
		using var gate = EnterWriteGate();
		var state = Read();
		if (!CanCheck(state, now) || Decrypt(state) is not { } token)
			return null;
		Write(state with { LastAutomaticCheckUtc = now });
		return token;
	}

	internal static bool IsValidToken(string token) => token.Length is >= 12 and <= 512 &&
		token.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');

	private static bool CanCheck(SavedSettings state, DateTimeOffset now) =>
		state.Automatic && state.ProtectedToken != null && (state.LastAutomaticCheckUtc == null ||
			now - state.LastAutomaticCheckUtc >= TimeSpan.FromDays(1));

	private static string? Decrypt(SavedSettings state)
	{
		if (state.ProtectedToken == null)
			return null;
		try
		{
			byte[] bytes = CurrentUserReportProtection.Unprotect(Convert.FromBase64String(state.ProtectedToken));
			try
			{
				string token = Encoding.ASCII.GetString(bytes);
				return IsValidToken(token) ? token : null;
			}
			finally
			{
				CryptographicOperations.ZeroMemory(bytes);
			}
		}
		catch (Exception exception) when (exception is Win32Exception or FormatException)
		{
			return null;
		}
	}

	private SavedSettings Read()
	{
		try
		{
			if (!File.Exists(_settingsPath) || new FileInfo(_settingsPath).Length > 16384)
				return new();
			using var input = new FileStream(_settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			return JsonSerializer.Deserialize<SavedSettings>(input, Json) ?? new();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			return new();
		}
	}

	private FileStream EnterWriteGate()
	{
		Directory.CreateDirectory(_directory);
		string path = Path.Combine(_directory, "settings.lock");
		for (int attempt = 0; ; attempt++)
		{
			try
			{
				return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
			}
			catch (IOException) when (attempt < 3)
			{
				Thread.Sleep(25);
			}
		}
	}

	private void Write(SavedSettings state) => AtomicFile.Write(_settingsPath, JsonSerializer.SerializeToUtf8Bytes(state, Json));
}
