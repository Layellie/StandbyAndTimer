using System.Text.Json.Serialization;

namespace StandbyAndTimer.Services;

internal enum ControlRowKind
{
    Toggle,   // value "true" / "false"
    Choice,   // value: the id of one option
    Number,   // value: a whole number between Min and Max
    Text,     // value: free text, one line
    Hotkey,   // value: "Ctrl+Alt+P"
    Button,   // no value
    Link,     // opens the page Target; not a request of its own
    Info,     // Detail only
}

internal sealed record ControlOption(string Id, string Label);

/// <summary>
/// One line of a control page. The texts are finished ones, in the app's
/// language: a client draws the kinds it knows and needs no list of features.
/// </summary>
internal sealed record ControlRow(string Id, ControlRowKind Kind, string Label)
{
    public string?  Note    { get; init; }
    /// <summary>State shown on the right: a size, "On", "8 GB freed".</summary>
    public string?  Detail  { get; init; }
    public string?  Value   { get; init; }
    public IReadOnlyList<ControlOption>? Options { get; init; }
    public int?     Min     { get; init; }
    public int?     Max     { get; init; }
    public string?  Button  { get; init; }
    /// <summary>What the button asks before the second press; null: one press is enough.</summary>
    public string?  Confirm { get; init; }
    public string?  Target  { get; init; }
    /// <summary>"good" or "attention" for <see cref="Detail"/>.</summary>
    public string?  Tone    { get; init; }
    public bool     Enabled { get; init; } = true;
    /// <summary>
    /// Only for a client that runs as administrator: it deletes files, writes
    /// to HKLM, or starts something elevated. A program without those rights
    /// must not get them through this app.
    /// </summary>
    public bool     Admin   { get; init; }

    [JsonIgnore] public Func<string, Task>? Run { get; init; }

    /// <summary>Is this a value the row offers? A button takes none.</summary>
    internal bool Accepts(string? value) => Kind switch
    {
        ControlRowKind.Button => value is null,
        ControlRowKind.Toggle => value is "true" or "false",
        ControlRowKind.Choice => Options!.Any(o => o.Id == value),
        ControlRowKind.Number => int.TryParse(value, System.Globalization.NumberStyles.None,
                                     System.Globalization.CultureInfo.InvariantCulture, out int n) && n >= Min && n <= Max,
        ControlRowKind.Text   => value is not null && !value.Any(char.IsControl),
        ControlRowKind.Hotkey => value is not null,
        _                     => false,
    };
}

internal sealed record ControlSection(string Title, string? Note, IReadOnlyList<ControlRow> Rows);

/// <param name="Parent">Null for the pages in <paramref name="Tabs"/>, else the page "back" leads to.</param>
/// <param name="Busy">Something is running (a scan, a clean, a download): ask again soon.</param>
/// <param name="Message">What the request that was answered with this page did.</param>
internal sealed record ControlPage(
    string Id, string Title, string? Parent, bool Busy, string? Message,
    IReadOnlyList<ControlOption> Tabs, IReadOnlyList<ControlSection> Sections);
