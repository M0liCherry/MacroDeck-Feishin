namespace Feishin;

/// <summary>
/// Connection settings for the Feishin remote-control server.
/// Defaults match Feishin's own defaults (local app, port 4333, username "feishin").
/// </summary>
internal sealed record FeishinOptions(string Host, int Port, string Username, string Password)
{
	public static FeishinOptions Default { get; } = new("127.0.0.1", 4333, "feishin", "");

	public Uri WebSocketUri => new($"ws://{Host}:{Port}");

	public string BasicAuth =>
		Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{Username}:{Password}"));

	// Records format every property in ToString(); a password must never reach a log or an
	// exception message, so mask it here rather than relying on nobody logging this object.
	public override string ToString() =>
		$"FeishinOptions {{ Host = {Host}, Port = {Port}, Username = {Username}, Password = {(string.IsNullOrEmpty(Password) ? "<empty>" : "<set>")} }}";

	public static async Task<FeishinOptions> LoadAsync(MacroDeck.Sdk.ConfigFlow.IIntegrationConfig config, CancellationToken ct)
	{
		// Prefer saved plugin config (set in Macro Deck UI). Fall back to env vars / defaults.
		var entries = await config.GetEntriesAsync(ct);
		var entry = entries.Count > 0 ? entries[0] : null;
		if (entry is not null)
		{
			var host = await config.GetStringAsync(entry.Id, "host", ct) ?? Default.Host;
			var portText = await config.GetStringAsync(entry.Id, "port", ct);
			var user = await config.GetStringAsync(entry.Id, "username", ct) ?? Default.Username;
			var pass = await config.GetSecretAsync(entry.Id, "password", ct) ?? "";
			var port = int.TryParse(portText, out var p) && p > 0 && p <= 65535 ? p : Default.Port;
			if (string.IsNullOrWhiteSpace(host)) host = Default.Host;
			if (string.IsNullOrWhiteSpace(user)) user = Default.Username;
			return new FeishinOptions(host.Trim(), port, user.Trim(), pass);
		}

		// Backward-compatible env vars (useful for local dev/testing).
		var envHost = Environment.GetEnvironmentVariable("FEISHIN_HOST");
		var envPort = Environment.GetEnvironmentVariable("FEISHIN_PORT");
		var envUser = Environment.GetEnvironmentVariable("FEISHIN_USER");
		var envPass = Environment.GetEnvironmentVariable("FEISHIN_PASS");
		return new FeishinOptions(
			string.IsNullOrWhiteSpace(envHost) ? Default.Host : envHost.Trim(),
			int.TryParse(envPort, out var ep) && ep > 0 && ep <= 65535 ? ep : Default.Port,
			string.IsNullOrWhiteSpace(envUser) ? Default.Username : envUser.Trim(),
			envPass ?? Default.Password);
	}
}
