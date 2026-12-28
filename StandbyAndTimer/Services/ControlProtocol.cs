using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StandbyAndTimer.Services;

/// <summary>What another program may ask for: the tray menu's switches, and the pages of settings.</summary>
internal enum ControlCommand { Status, Purge, Timer, AutoPurge, GameMode, Page, Act }

/// <param name="On">The wanted state; always set for the three switches, never for the others.</param>
/// <param name="Page">The page to show (Page) or that has the row (Act).</param>
/// <param name="Item">Act: the row's id.</param>
/// <param name="Value">Act: the new value; null for a button.</param>
internal sealed record ControlRequest(
    ControlCommand Command, bool? On, string? Page = null, string? Item = null, string? Value = null)
{
    /// <summary>The client runs as administrator (the server asks Windows, not the client).</summary>
    public bool FromAdmin { get; init; }
}

/// <summary>One of the two, by the request.</summary>
internal sealed record ControlAnswer(ControlStatus? Status, ControlPage? Page = null);

internal sealed record ControlTimer(bool Active, double Ms, string Lock);
internal sealed record ControlPurge(DateTime At, string Kind, string Trigger, long FreedMb);
internal sealed record ControlStatus(
    string Version, ControlTimer Timer, bool AutoPurge, bool GameMode,
    IReadOnlyList<string> RunningGames, string PurgeKind, ControlPurge? LastPurge);

/// <summary>
/// One line of JSON each way. Requests: {"cmd":"status"}, {"cmd":"purge"},
/// {"cmd":"timer","on":true}, and the same for "autoPurge" and "gameMode".
/// The switches take the wanted state, not "toggle": a request sent twice
/// does no harm.
///
/// {"cmd":"page","page":"memory"} asks for a page of settings, and
/// {"cmd":"act","page":"memory","item":"kind","value":"Light"} changes one of
/// its rows (a button has no value). The page itself says which rows and
/// values there are, and anything else is ignored. No request carries a path
/// or a command line: games are named by an id, files are picked in a dialog
/// of this app.
/// </summary>
internal static class ControlProtocol
{
    internal const int Schema = 1;
    internal const int MaxRequestBytes = 1024;
    internal const int MaxIdLength     = 64;
    internal const int MaxValueLength  = 120;

    internal const string BadRequest = "bad_request";
    internal const string Failed     = "failed";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy   = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters             = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private sealed record Reply(int Schema, bool Ok, string? Error, ControlStatus? Status, ControlPage? Page);

    /// <summary>Null for anything that is not exactly one of the requests.</summary>
    internal static ControlRequest? Parse(ReadOnlyMemory<byte> line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 2 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("cmd", out var cmd) || cmd.ValueKind != JsonValueKind.String)
                return null;

            bool? on = null;
            if (root.TryGetProperty("on", out var value))
            {
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                on = value.GetBoolean();
            }

            ControlCommand? command = cmd.GetString() switch
            {
                "status"    => ControlCommand.Status,
                "purge"     => ControlCommand.Purge,
                "timer"     => ControlCommand.Timer,
                "autoPurge" => ControlCommand.AutoPurge,
                "gameMode"  => ControlCommand.GameMode,
                "page"      => ControlCommand.Page,
                "act"       => ControlCommand.Act,
                _           => null,
            };
            if (command is not { } known) return null;

            bool isSwitch = known is ControlCommand.Timer or ControlCommand.AutoPurge or ControlCommand.GameMode;
            if (isSwitch != on.HasValue) return null;

            if (!Text(root, "page", MaxIdLength, out string? page)
                || !Text(root, "item", MaxIdLength, out string? item)
                || !Text(root, "value", MaxValueLength, out string? text))
                return null;
            bool fits = known switch
            {
                ControlCommand.Page => page is not null && item is null && text is null,
                ControlCommand.Act  => page is not null && item is not null,
                _                   => page is null && item is null && text is null,
            };
            return fits ? new ControlRequest(known, on, page, item, text) : null;
        }
        // InvalidOperationException: a string with a broken surrogate pair.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // False: the field is there but is no short text.
    private static bool Text(JsonElement root, string name, int max, out string? text)
    {
        text = null;
        if (!root.TryGetProperty(name, out var value)) return true;
        if (value.ValueKind != JsonValueKind.String) return false;
        text = value.GetString();
        return text!.Length <= max;
    }

    internal static byte[] Success(ControlAnswer answer) => Line(new Reply(Schema, true, null, answer.Status, answer.Page));
    internal static byte[] Error(string error)           => Line(new Reply(Schema, false, error, null, null));

    private static byte[] Line(Reply reply) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, Options) + "\n");
}
