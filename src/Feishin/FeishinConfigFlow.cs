using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.ConfigFlow;
using MacroDeck.Localization;

namespace Feishin;

internal sealed class FeishinConfigFlow(FeishinOptions current) : IConfigFlow
{
    public Task<ConfigFlowResult> StartAsync(IConfigFlowContext context, CancellationToken cancellationToken)
    {
        return Task.FromResult(ConfigFlowResult.Step(BuildStep()));
    }

    public Task<ConfigFlowResult> SubmitAsync(string stepId, IReadOnlyDictionary<string, object?> input, IConfigFlowContext context, CancellationToken cancellationToken)
    {
        var host = GetString(input, "host", current.Host);
        var portStr = GetString(input, "port", current.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var username = GetString(input, "username", current.Username);
        var password = GetString(input, "password", current.Password);

        var errors = new Dictionary<string, LocalizedText>();
        if (string.IsNullOrWhiteSpace(host)) errors["host"] = LocalizedText.FromLiteral("Host is required.");
        if (!int.TryParse(portStr, out var port) || port <= 0 || port > 65535) errors["port"] = LocalizedText.FromLiteral("Port must be a number between 1 and 65535.");
        if (string.IsNullOrWhiteSpace(username)) errors["username"] = LocalizedText.FromLiteral("Username is required.");

        if (errors.Count > 0)
            return Task.FromResult(ConfigFlowResult.Error(BuildStep(host, portStr, username), LocalizedText.FromLiteral("Please fix the highlighted fields."), errors));

        return Task.FromResult(ConfigFlowResult.Complete("Feishin", new Dictionary<string, ConfigFlowValue>
        {
            ["host"] = ConfigFlowValue.Plain(host.Trim()),
            ["port"] = ConfigFlowValue.Plain(port.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ["username"] = ConfigFlowValue.Plain(username.Trim()),
            ["password"] = ConfigFlowValue.Secret(password ?? "")
        }));
    }

    private ConfigFlowStep BuildStep(string? host = null, string? port = null, string? username = null)
    {
        return new ConfigFlowStep
        {
            StepId = "connection",
            Title = LocalizedText.FromLiteral("Connect to Feishin"),
            Description = LocalizedText.FromLiteral("Enter your Feishin remote-control server details. In Feishin desktop, enable Remote Control and copy the port, username, and password."),
            Fields =
            [
                ActionParameter.Text("host", LocalizedText.FromLiteral("Host"), LocalizedText.FromLiteral("Feishin PC IP/hostname (use 127.0.0.1 if Macro Deck runs on the same PC)."), defaultValue: host ?? current.Host, required: true),
                ActionParameter.Text("port", LocalizedText.FromLiteral("Port"), LocalizedText.FromLiteral("Feishin remote-control port (default 4333)."), defaultValue: port ?? current.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), required: true),
                ActionParameter.Text("username", LocalizedText.FromLiteral("Username"), LocalizedText.FromLiteral("Feishin remote-control username."), defaultValue: username ?? current.Username, required: true),
                ActionParameter.Password("password", LocalizedText.FromLiteral("Password"), LocalizedText.FromLiteral("Feishin remote-control password (leave blank to keep the saved one)."), required: false)
            ]
        };
    }

    private static string GetString(IReadOnlyDictionary<string, object?> input, string key, string fallback)
    {
        if (!input.TryGetValue(key, out var value) || value is null) return fallback;
        var s = value.ToString();
        return string.IsNullOrWhiteSpace(s) ? fallback : s;
    }
}
