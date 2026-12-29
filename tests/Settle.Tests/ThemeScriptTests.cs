using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Settle.Tests;

// Runs wwwroot/site.js under node against the fake DOM in Scripts/site-harness.js.
[Trait("Requires", "node")]
public sealed class ThemeScriptTests
{
    private sealed record Snapshot(string? Theme, string? Pressed, string? Stored, string? MenuOpen, string? Expanded, bool MenuFocused,
        string? ColorScheme = null);

    private sealed record Skip(bool Prevented, bool MainFocused, string Location);

    private sealed record Run(string? BeforeReady, string? ColorSchemeBeforeReady, Snapshot Initial, Snapshot[] Steps, Skip[] Skips);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static string RepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Settle.sln")))
                return Path.Combine([dir.FullName, .. parts]);
        }
        throw new InvalidOperationException("Could not find the repository root (Settle.sln) above the test output.");
    }

    private static string Node()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "node.exe", "node.cmd" } : ["node"];
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return candidate;
            }
        }
        throw new InvalidOperationException("These tests need Node.js on PATH to run wwwroot/site.js. Install node or filter out Requires=node.");
    }

    private static Run Execute(object scenario)
    {
        var start = new ProcessStartInfo(Node())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(RepoFile("tests", "Settle.Tests", "Scripts", "site-harness.js"));
        start.ArgumentList.Add(RepoFile("src", "Settle.Web", "wwwroot", "site.js"));
        start.ArgumentList.Add(JsonSerializer.Serialize(scenario, Json));
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(30)), "node did not finish");
        Assert.True(process.ExitCode == 0, error.Result);
        return JsonSerializer.Deserialize<Run>(output.Result, Json)!;
    }

    [Theory]
    [InlineData("dark", false, "dark")]
    [InlineData("light", true, "light")]
    [InlineData("blue", true, "dark")]
    [InlineData("", false, "light")]
    [InlineData(null, true, "dark")]
    [InlineData(null, false, "light")]
    public void A_valid_stored_theme_wins_otherwise_the_system_preference_applies(string? stored, bool systemDark, string expected)
    {
        var run = Execute(new { stored, systemDark });

        Assert.Equal(expected, run.BeforeReady);
        Assert.Equal(expected, run.Initial.Theme);
        Assert.Equal(expected == "dark" ? "true" : "false", run.Initial.Pressed);
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("missing")]
    public void Blocked_storage_falls_back_to_the_system_and_still_toggles(string storage)
    {
        var run = Execute(new { storage, systemDark = true, steps = new[] { "click", "click" } });

        Assert.Equal("dark", run.BeforeReady);
        Assert.Equal(["light", "dark"], run.Steps.Select(s => s.Theme));
        Assert.All(run.Steps, s => Assert.Null(s.Stored));
    }

    [Fact]
    public void Clicking_the_toggle_switches_persists_and_survives_a_reload()
    {
        var run = Execute(new { systemDark = false, steps = new[] { "click", "reload", "click" } });

        Assert.Equal(new Snapshot("dark", "true", "dark", null, "false", false, "dark"), run.Steps[0]);
        Assert.Equal("dark", run.Steps[1].Theme);
        Assert.Equal("true", run.Steps[1].Pressed);
        Assert.Equal(("light", "light"), (run.Steps[2].Theme, run.Steps[2].Stored));
    }

    // book.css has not loaded yet, so the canvas must already use the chosen scheme, not the OS one.
    [Theory]
    [InlineData("light", true)]
    [InlineData("dark", false)]
    public void The_canvas_color_scheme_matches_the_theme_before_the_stylesheet(string stored, bool systemDark)
    {
        var run = Execute(new { stored, systemDark, steps = new[] { "click" } });

        Assert.Equal(stored, run.ColorSchemeBeforeReady);
        Assert.Equal(stored, run.Initial.ColorScheme);
        Assert.Equal(run.Steps[0].Theme, run.Steps[0].ColorScheme);
        Assert.NotEqual(stored, run.Steps[0].ColorScheme);
    }

    [Fact]
    public void System_changes_are_followed_until_a_manual_choice()
    {
        var run = Execute(new { systemDark = false, steps = new[] { "os-dark", "os-light", "click", "os-light", "os-dark" } });

        Assert.Equal(["dark", "light", "dark", "dark", "dark"], run.Steps.Select(s => s.Theme));
        Assert.Equal("dark", run.Steps[^1].Stored);
    }

    [Fact]
    public void A_stored_choice_ignores_system_changes()
    {
        var run = Execute(new { stored = "light", systemDark = false, steps = new[] { "os-dark" } });

        Assert.Equal("light", run.Steps[0].Theme);
    }

    [Fact]
    public void Menu_button_opens_the_project_menu_and_escape_closes_it_returning_focus()
    {
        var run = Execute(new { steps = new[] { "menu", "escape", "menu", "menu" } });

        Assert.Equal(("true", "true"), (run.Steps[0].MenuOpen, run.Steps[0].Expanded));
        Assert.Equal(("false", "false", true), (run.Steps[1].MenuOpen, run.Steps[1].Expanded, run.Steps[1].MenuFocused));
        Assert.Equal("true", run.Steps[2].MenuOpen);
        Assert.Equal(("false", "false"), (run.Steps[3].MenuOpen, run.Steps[3].Expanded));
    }

    // <base href="/"> would turn href="#main" into "/#main" and leave the expense form.
    [Fact]
    public void Skip_link_focuses_main_on_a_nested_page_without_navigating()
    {
        var run = Execute(new { path = "/groups/1/new", steps = new[] { "skip", "skip" } });

        Assert.All(run.Skips, s => Assert.Equal(new Skip(true, true, "/groups/1/new"), s));
    }

    [Fact]
    public void A_modified_click_on_the_skip_link_is_left_to_the_browser()
    {
        var run = Execute(new { path = "/groups/1/new", steps = new[] { "skip-modified" } });

        Assert.Equal(new Skip(false, false, "/groups/1/new"), run.Skips[0]);
    }
}
