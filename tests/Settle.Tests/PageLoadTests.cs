using Microsoft.AspNetCore.Components;
using Settle.Web.Components.Pages;
using Xunit;

namespace Settle.Tests;

public sealed class PageLoadTests : IDisposable
{
    private readonly TempDatabase db = new("settle-pages");

    public void Dispose() => db.Dispose();

    [Fact]
    public async Task Edit_discards_older_read_that_finishes_after_a_newer_group_load()
    {
        var secondId = await db.SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(db.Factory);
        var (_, firstGate) = gated.EnqueueGate();
        var (_, secondGate) = gated.EnqueueGate();

        await using var host = db.CreateHost(factory: gated);
        var (id, firstRender) = await host.BeginMountAsync<Edit>(new Dictionary<string, object?> { ["GroupId"] = 1 });
        Assert.Contains("Loading...", await host.GetTextAsync(id));

        var secondRender = await host.BeginRenderAsync(id, new Dictionary<string, object?> { ["GroupId"] = secondId });

        var afterSecondDisplay = host.WaitForNextDisplayAsync();
        secondGate.SetResult();
        await afterSecondDisplay;

        var afterSecond = await host.GetTextAsync(id);
        Assert.Contains("Dhanmondi flat", afterSecond);
        Assert.Contains("Tania", afterSecond);
        Assert.DoesNotContain("Imran", afterSecond);

        firstGate.SetResult();
        await Task.WhenAll(firstRender, secondRender);

        var afterSuperseded = await host.GetTextAsync(id);
        Assert.Contains("Dhanmondi flat", afterSuperseded);
        Assert.Contains("Tania", afterSuperseded);
        Assert.DoesNotContain("Mirpur Mess", afterSuperseded);
        Assert.DoesNotContain("Imran", afterSuperseded);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Edit_stays_loading_when_superseded_read_finishes_before_current_read()
    {
        var secondId = await db.SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(db.Factory);
        var (_, firstGate) = gated.EnqueueGate();
        var (_, secondGate) = gated.EnqueueGate();

        await using var host = db.CreateHost(factory: gated);
        var (id, firstRender) = await host.BeginMountAsync<Edit>(new Dictionary<string, object?> { ["GroupId"] = 1 });
        var secondRender = await host.BeginRenderAsync(id, new Dictionary<string, object?> { ["GroupId"] = secondId });

        var afterFirstDisplay = host.WaitForNextDisplayAsync();
        firstGate.SetResult();
        await afterFirstDisplay;

        var whileSecondPending = await host.GetTextAsync(id);
        Assert.Contains("Loading...", whileSecondPending);
        Assert.DoesNotContain("Mirpur Mess", whileSecondPending);
        Assert.DoesNotContain("Imran", whileSecondPending);

        secondGate.SetResult();
        await Task.WhenAll(firstRender, secondRender);

        var afterSecond = await host.GetTextAsync(id);
        Assert.Contains("Dhanmondi flat", afterSecond);
        Assert.Contains("Tania", afterSecond);
        Assert.DoesNotContain("Mirpur Mess", afterSecond);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Group_discards_older_read_that_finishes_last()
    {
        var secondId = await db.SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(db.Factory);
        var (_, firstGate) = gated.EnqueueGate();
        var (_, secondGate) = gated.EnqueueGate();

        await using var host = db.CreateHost(factory: gated);
        var (id, firstRender) = await host.BeginMountAsync<Group>(new Dictionary<string, object?> { ["Id"] = 1 });
        var secondRender = await host.BeginRenderAsync(id, new Dictionary<string, object?> { ["Id"] = secondId });

        var afterSecondDisplay = host.WaitForNextDisplayAsync();
        secondGate.SetResult();
        await afterSecondDisplay;
        firstGate.SetResult();
        await Task.WhenAll(firstRender, secondRender);

        var text = await host.GetTextAsync(id);
        Assert.Contains("Dhanmondi flat", text);
        Assert.Contains("Tania", text);
        Assert.DoesNotContain("Mirpur Mess", text);
        Assert.DoesNotContain("Imran", text);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Explain_discards_older_read_that_finishes_last()
    {
        var secondId = await db.SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(db.Factory);
        var (_, firstGate) = gated.EnqueueGate();
        var (_, secondGate) = gated.EnqueueGate();

        await using var host = db.CreateHost(factory: gated);
        var (id, firstRender) = await host.BeginMountAsync<Explain>(new Dictionary<string, object?>
        {
            ["Id"] = 1, ["Member"] = 2
        });
        var secondRender = await host.BeginRenderAsync(id, new Dictionary<string, object?>
        {
            ["Id"] = secondId, ["Member"] = 1
        });

        var afterSecondDisplay = host.WaitForNextDisplayAsync();
        secondGate.SetResult();
        await afterSecondDisplay;
        firstGate.SetResult();
        await Task.WhenAll(firstRender, secondRender);

        var text = await host.GetTextAsync(id);
        Assert.Contains("Dhanmondi flat", text);
        Assert.Contains("Tania's balance", text);
        Assert.DoesNotContain("Mirpur Mess", text);
        Assert.DoesNotContain("Rafi's balance", text);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Renderer_propagates_synchronous_mount_and_render_setup_failures()
    {
        await using var host = db.CreateHost();

        var mountFailure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.BeginMountAsync<FailingAttachComponent>(new Dictionary<string, object?>()));
        Assert.Equal("Attach failed.", mountFailure.Message);

        var (id, firstRender) = await host.BeginMountAsync<FailingRenderComponent>(new Dictionary<string, object?>());
        await firstRender;

        var renderFailure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.BeginRenderAsync(id, new Dictionary<string, object?> { ["Fail"] = true }));
        Assert.Equal("Render setup failed.", renderFailure.Message);
        Assert.Empty(host.UnhandledExceptions);
    }

    private sealed class FailingAttachComponent : IComponent
    {
        public void Attach(RenderHandle renderHandle) => throw new InvalidOperationException("Attach failed.");
        public Task SetParametersAsync(ParameterView parameters) => Task.CompletedTask;
    }

    private sealed class FailingRenderComponent : IComponent
    {
        public void Attach(RenderHandle renderHandle) { }
        public Task SetParametersAsync(ParameterView parameters)
        {
            if (parameters.TryGetValue<bool>("Fail", out var fail) && fail)
                throw new InvalidOperationException("Render setup failed.");
            return Task.CompletedTask;
        }
    }
}
