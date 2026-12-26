using System;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace PdfViewer.Services.Updates;

public sealed record UpdatePreferenceSnapshot(bool Automatic, bool HasLegacyToken, UpdateChannel? Channel = null)
{
	public UpdateChannel ChannelFor(UpdateBuild? installed) =>
		Channel ?? installed?.DefaultChannel ?? UpdateChannel.StableOnly;
}

public sealed class UpdatePreferences
{
	private sealed record SavedSettings
	{
		public SavedSettings() { }
		// A private-beta opt-in must not start public checks after an upgrade.
		public bool PublicAutomatic { get; init; }
		// Missing on existing installations. Resolve the default from the installed product.
		public string? Channel { get; init; }
		// Opaque migration field. Never decrypt or send the old credential.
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
		return new(state.PublicAutomatic, state.ProtectedToken != null, state.Channel switch
		{
			null => null,
			"beta" => UpdateChannel.IncludeBeta,
			_ => UpdateChannel.StableOnly
		});
	}

	public void SetChannel(UpdateChannel channel)
	{
		string value = channel switch
		{
			UpdateChannel.StableOnly => "stable",
			UpdateChannel.IncludeBeta => "beta",
			_ => throw new ArgumentOutOfRangeException(nameof(channel))
		};
		using var gate = EnterWriteGate();
		var state = Read();
		if (state.Channel != value)
			Write(state with { Channel = value });
	}

	public void SetAutomatic(bool automatic)
	{
		using var gate = EnterWriteGate();
		var state = Read();
		if (state.PublicAutomatic != automatic)
			Write(state with { PublicAutomatic = automatic });
	}

	public void RemoveLegacyToken()
	{
		using var gate = EnterWriteGate();
		var state = Read();
		if (state.ProtectedToken != null)
			Write(state with { ProtectedToken = null });
	}

	public bool TryClaimAutomaticCheck(DateTimeOffset now)
	{
		if (!CanCheck(Read(), now))
			return false;
		using var gate = EnterWriteGate();
		var state = Read();
		if (!CanCheck(state, now))
			return false;
		Write(state with { LastAutomaticCheckUtc = now });
		return true;
	}

	private static bool CanCheck(SavedSettings state, DateTimeOffset now) =>
		state.PublicAutomatic && (state.LastAutomaticCheckUtc == null ||
			now - state.LastAutomaticCheckUtc >= TimeSpan.FromDays(1));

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
