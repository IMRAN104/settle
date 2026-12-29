using System.Diagnostics;
using System.Text.Json;
using Settle.Web.Components;
using Xunit;

namespace Settle.Tests;

// Runs the category picker's inline keydown handler under node against the fake DOM in
// Scripts/picker-harness.js. The handler is read from the rendered form while picker.js fails
// to import, so these prove the key defaults do not depend on that module.
[Trait("Requires", "node")]
public sealed class PickerScriptTests : IDisposable
{
    private sealed record Press(string Target, string Key, bool Expanded = false, bool Composing = false);

    private sealed record Outcome(bool Prevented, bool Submits);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly TempDatabase db = new("settle-picker-script");

    public void Dispose() => db.Dispose();

    private async Task<string> RenderedHandler()
    {
        await db.CreateStore().Initialize();
        var js = new FailingImportJsRuntime();
        await using var host = db.CreateHost(new TestNavigationManager("http://localhost/groups/1/new"), js);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");
        var wrapper = await host.GetAttributesAsync(rootId, "category-picker");
        Assert.True(js.Imports > 0);
        Assert.Empty(host.UnhandledExceptions);
        Assert.NotNull(wrapper);
        return Assert.IsType<string>(wrapper["onkeydown"]);
    }

    private async Task<Outcome[]> Run(params Press[] presses)
    {
        var handler = await RenderedHandler();
        var node = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(dir => (OperatingSystem.IsWindows() ? new[] { "node.exe", "node.cmd" } : ["node"]).Select(n => Path.Combine(dir, n)))
            .FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("These tests need Node.js on PATH to run the picker's key handler. Install node or filter out Requires=node.");
        var start = new ProcessStartInfo(node) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(RepoFiles.Path("tests", "Settle.Tests", "Scripts", "picker-harness.js"));
        start.ArgumentList.Add(JsonSerializer.Serialize(new { handler, presses }, Json));
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(30)), "node did not finish");
        Assert.True(process.ExitCode == 0, error.Result);
        return JsonSerializer.Deserialize<Outcome[]>(output.Result, Json)!;
    }

    // One place cancels key defaults; picker.js keeps only layout work.
    [Fact]
    public void Picker_js_no_longer_listens_for_keys()
    {
        var script = File.ReadAllText(RepoFiles.Path("src", "Settle.Web", "wwwroot", "picker.js"));
        Assert.DoesNotContain("keydown", script);
        Assert.DoesNotContain("preventDefault", script);
    }

    [Fact]
    public async Task Enter_on_a_closed_category_field_is_left_to_the_form_so_it_submits()
    {
        Assert.Equal([new Outcome(false, true)], await Run(new Press("combo", "Enter", Expanded: false)));
    }

    [Fact]
    public async Task Enter_on_an_open_list_chooses_a_row_instead_of_submitting_even_without_picker_js()
    {
        Assert.Equal([new Outcome(true, false)], await Run(new Press("combo", "Enter", Expanded: true)));
    }

    [Fact]
    public async Task Enter_in_the_new_category_field_adds_the_name_instead_of_submitting()
    {
        Assert.Equal([new Outcome(true, false)], await Run(new Press("custom", "Enter")));
    }

    [Fact]
    public async Task Arrow_and_escape_keys_are_still_kept_from_scrolling_or_leaving_the_page()
    {
        Assert.Equal([true, true, true, true], (await Run(
            new Press("combo", "ArrowDown"), new Press("combo", "ArrowUp", Expanded: true),
            new Press("combo", "Escape", Expanded: true), new Press("custom", "Escape"))).Select(o => o.Prevented));
    }

    [Fact]
    public async Task Ime_composition_and_other_fields_are_left_alone()
    {
        Assert.Equal([false, false, false, false], (await Run(
            new Press("combo", "Enter", Expanded: true, Composing: true), new Press("custom", "Enter", Composing: true),
            new Press("other", "Enter"), new Press("combo", "a", Expanded: true))).Select(o => o.Prevented));
    }
}
