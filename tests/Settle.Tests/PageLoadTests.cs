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
    public async Task Group_stays_loading_when_superseded_read_finishes_before_current_read()
    {
        var secondId = await db.SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(db.Factory);
        var (_, firstGate) = gated.EnqueueGate();
        var (_, secondGate) = gated.EnqueueGate();

        await using var host = db.CreateHost(factory: gated);
        var (id, firstRender) = await host.BeginMountAsync<Group>(new Dictionary<string, object?> { ["Id"] = 1 });
        var secondRender = await host.BeginRenderAsync(id, new Dictionary<string, object?> { ["Id"] = secondId });

        var afterFirstDisplay = host.WaitForNextDisplayAsync();
        firstGate.SetResult();
        await afterFirstDisplay;

        var whilePending = await host.GetTextAsync(id);
        Assert.Contains("Loading...", whilePending);
        Assert.DoesNotContain("Mirpur Mess", whilePending);

        secondGate.SetResult();
        await Task.WhenAll(firstRender, secondRender);

        Assert.Contains("Dhanmondi flat", await host.GetTextAsync(id));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Explain_stays_loading_when_superseded_read_finishes_before_current_read()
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

        var afterFirstDisplay = host.WaitForNextDisplayAsync();
        firstGate.SetResult();
        await afterFirstDisplay;

        var whilePending = await host.GetTextAsync(id);
        Assert.Contains("Loading...", whilePending);
        Assert.DoesNotContain("Rafi's balance", whilePending);

        secondGate.SetResult();
        await Task.WhenAll(firstRender, secondRender);

        Assert.Contains("Tania's balance", await host.GetTextAsync(id));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Group_ignores_superseded_read_fault_and_post_disposal_fault()
    {
        var secondId = await db.SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(db.Factory);
        var (_, firstGate) = gated.EnqueueGate();
        var (_, secondGate) = gated.EnqueueGate();

        await using var host = db.CreateHost(factory: gated);
        var (id, firstRender) = await host.BeginMountAsync<Group>(new Dictionary<string, object?> { ["Id"] = 1 });
        var secondRender = await host.BeginRenderAsync(id, new Dictionary<string, object?> { ["Id"] = secondId });

        var afterSecond = host.WaitForNextDisplayAsync();
        secondGate.SetResult();
        await afterSecond;

        firstGate.SetException(new InvalidOperationException("Superseded group read failed."));
        await Task.WhenAll(firstRender, secondRender);

        var text = await host.GetTextAsync(id);
        Assert.Contains("Dhanmondi flat", text);
        Assert.Empty(host.UnhandledExceptions);

        var (_, thirdGate) = gated.EnqueueGate();
        var thirdRender = await host.BeginRenderAsync(id, new Dictionary<string, object?> { ["Id"] = 1 });
        await host.RemoveRootAsync(id);
        thirdGate.SetException(new InvalidOperationException("Disposed group read failed."));
        await thirdRender;
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Explain_ignores_superseded_read_fault_and_post_disposal_fault()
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

        var afterSecond = host.WaitForNextDisplayAsync();
        secondGate.SetResult();
        await afterSecond;

        firstGate.SetException(new InvalidOperationException("Superseded explain read failed."));
        await Task.WhenAll(firstRender, secondRender);

        Assert.Contains("Tania's balance", await host.GetTextAsync(id));
        Assert.Empty(host.UnhandledExceptions);

        var (_, thirdGate) = gated.EnqueueGate();
        var thirdRender = await host.BeginRenderAsync(id, new Dictionary<string, object?>
        {
            ["Id"] = 1, ["Member"] = 2
        });
        await host.RemoveRootAsync(id);
        thirdGate.SetException(new InvalidOperationException("Disposed explain read failed."));
        await thirdRender;
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Edit_ignores_superseded_read_fault_and_post_disposal_fault()
    {
        var secondId = await db.SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(db.Factory);
        var (_, firstGate) = gated.EnqueueGate();
        var (_, secondGate) = gated.EnqueueGate();

        await using var host = db.CreateHost(factory: gated);
        var (id, firstRender) = await host.BeginMountAsync<Edit>(new Dictionary<string, object?> { ["GroupId"] = 1 });
        var secondRender = await host.BeginRenderAsync(id, new Dictionary<string, object?> { ["GroupId"] = secondId });

        var afterSecond = host.WaitForNextDisplayAsync();
        secondGate.SetResult();
        await afterSecond;

        firstGate.SetException(new InvalidOperationException("Superseded edit read failed."));
        await Task.WhenAll(firstRender, secondRender);

        Assert.Contains("Dhanmondi flat", await host.GetTextAsync(id));
        Assert.Empty(host.UnhandledExceptions);

        var (_, thirdGate) = gated.EnqueueGate();
        var thirdRender = await host.BeginRenderAsync(id, new Dictionary<string, object?> { ["GroupId"] = 1 });
        await host.RemoveRootAsync(id);
        thirdGate.SetException(new InvalidOperationException("Disposed edit read failed."));
        await thirdRender;
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Home_ignores_list_completion_and_fault_after_disposal()
    {
        await db.CreateStore().Initialize();
        var gated = new GatedDbContextFactory(db.Factory);

        await using var host = db.CreateHost(factory: gated);

        var (firstEntered, firstGate) = gated.EnqueueGate();
        var (id1, render1) = await host.BeginMountAsync<Home>(new Dictionary<string, object?>());
        await firstEntered.WaitAsync(TimeSpan.FromSeconds(5));
        await host.RemoveRootAsync(id1);
        firstGate.SetResult();
        await render1;

        var (secondEntered, secondGate) = gated.EnqueueGate();
        var (id2, render2) = await host.BeginMountAsync<Home>(new Dictionary<string, object?>());
        await secondEntered.WaitAsync(TimeSpan.FromSeconds(5));
        await host.RemoveRootAsync(id2);
        secondGate.SetException(new InvalidOperationException("Disposed home list failed."));
        await render2;

        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Renderer_propagates_synchronous_mount_and_render_setup_failures()
    {
        await using var host = db.CreateHost();

        var mountFailure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.BeginMountAsync<FailingAttachComponent>(new Dictionary<string, object?>()));
        Assert.Equal("Attach failed.", mountFailure.Message);

        await Assert.ThrowsAsync<NullReferenceException>(() => host.BeginRenderAsync(0, null!));
        var invalidRender = await host.BeginRenderAsync(999, new Dictionary<string, object?>());
        var invalidIdFailure = await Assert.ThrowsAsync<ArgumentException>(() => invalidRender);
        Assert.Contains("999", invalidIdFailure.Message);
        Assert.Empty(host.UnhandledExceptions);

        var (id, firstRender) = await host.BeginMountAsync<FailingRenderComponent>(new Dictionary<string, object?>());
        await firstRender;

        var renderTask = await host.BeginRenderAsync(id, new Dictionary<string, object?> { ["Fail"] = true });
        await renderTask;
        var unhandled = Assert.Single(host.UnhandledExceptions);
        var renderFailure = Assert.IsType<InvalidOperationException>(unhandled);
        Assert.Equal("Render setup failed.", renderFailure.Message);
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
