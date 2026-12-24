using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace StandbyAndTimer.Tests;

// The first-run tour names buttons and cards: it has to use the words that
// are on them, in both languages.
public class WelcomeTextTests
{
    internal static Dictionary<string, string> Strings(string culture)
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "StandbyAndTimer.slnx")))
            dir = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("Repository not found");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        return XDocument.Load(Path.Combine(dir, "StandbyAndTimer", "Views", "Strings", $"Strings.{culture}.xaml"))
            .Root!.Elements().Where(e => e.Attribute(x + "Key") is not null)
            .ToDictionary(e => e.Attribute(x + "Key")!.Value, e => e.Value);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    public void The_tour_uses_the_words_on_the_buttons(string culture)
    {
        var s = Strings(culture);
        string body = s["Str_Wizard_Body"];

        foreach (string key in new[] { "Str_Card_TimerUnlocked", "Str_Card_AutoPurgeLabel", "Str_Purge_Recommend",
                                       "Str_Card_GameModeTitle", "Str_Game_Scan", "Str_Game_Add" })
            Assert.Matches($@"(?<!\w){Regex.Escape(s[key])}(?!\w)", body);
    }
}
