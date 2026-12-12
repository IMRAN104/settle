using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Settle.Web.Components.Pages;
using Settle.Web.Data;
using Xunit;

namespace Settle.Tests;

public sealed class PageLoadTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"settle-pages-{Guid.NewGuid():N}.db");
    private readonly ServiceProvider dbServices;
    private readonly IDbContextFactory<HouseBook> realFactory;

    public PageLoadTests()
    {
        dbServices = new ServiceCollection()
            .AddDbContextFactory<HouseBook>(o => o.UseSqlite($"Data Source={path}"))
            .BuildServiceProvider();
        realFactory = dbServices.GetRequiredService<IDbContextFactory<HouseBook>>();
    }

    public void Dispose()
    {
        dbServices.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
            File.Delete(file);
    }

    [Fact]
    public async Task Edit_discards_older_read_that_finishes_after_a_newer_group_load()
    {
        var secondId = await SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(realFactory);
        var firstGate = gated.EnqueueGate();
        var secondGate = gated.EnqueueGate();

        await using var host = CreateRenderer(gated);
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
        var secondId = await SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(realFactory);
        var firstGate = gated.EnqueueGate();
        var secondGate = gated.EnqueueGate();

        await using var host = CreateRenderer(gated);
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
        var secondId = await SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(realFactory);
        var firstGate = gated.EnqueueGate();
        var secondGate = gated.EnqueueGate();

        await using var host = CreateRenderer(gated);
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
        var secondId = await SeedTwoGroupsAsync();
        var gated = new GatedDbContextFactory(realFactory);
        var firstGate = gated.EnqueueGate();
        var secondGate = gated.EnqueueGate();

        await using var host = CreateRenderer(gated);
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
        await using var host = CreateRenderer(realFactory);

        var mountFailure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.BeginMountAsync<FailingComponent>(new Dictionary<string, object?>()));
        Assert.Equal("Setup failed.", mountFailure.Message);

        await Assert.ThrowsAnyAsync<Exception>(
            () => host.BeginRenderAsync(0, null!));
    }

    private async Task<int> SeedTwoGroupsAsync()
    {
        var seed = new BookStore(realFactory, NullLogger<BookStore>.Instance);
        await seed.Initialize();
        return await seed.Create("Dhanmondi flat", "Tania, Mitu, Sumi");
    }

    private static PageTestRenderer CreateRenderer(IDbContextFactory<HouseBook> factory)
    {
        var services = new ServiceCollection()
            .AddSingleton<NavigationManager>(new StubNavigationManager())
            .AddSingleton(new BookStore(factory, NullLogger<BookStore>.Instance))
            .BuildServiceProvider();
        return new PageTestRenderer(services);
    }

    private sealed class GatedDbContextFactory(IDbContextFactory<HouseBook> inner) : IDbContextFactory<HouseBook>
    {
        private readonly Queue<TaskCompletionSource> gates = new();

        public TaskCompletionSource EnqueueGate()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gates.Enqueue(gate);
            return gate;
        }

        public HouseBook CreateDbContext() => inner.CreateDbContext();

        public async Task<HouseBook> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            if (gates.TryDequeue(out var gate))
                await gate.Task;
            return await inner.CreateDbContextAsync(cancellationToken);
        }
    }

    private sealed class FailingComponent : IComponent
    {
        public void Attach(RenderHandle renderHandle) => throw new InvalidOperationException("Setup failed.");
        public Task SetParametersAsync(ParameterView parameters) => Task.CompletedTask;
    }

    private sealed class StubNavigationManager : NavigationManager
    {
        public StubNavigationManager() => Initialize("http://localhost/", "http://localhost/");
        protected override void NavigateToCore(string uri, NavigationOptions options) => Uri = ToAbsoluteUri(uri).ToString();
    }

#pragma warning disable BL0006
    private sealed class PageTestRenderer(ServiceProvider services)
        : Renderer(services, NullLoggerFactory.Instance)
    {
        private readonly ServiceProvider services = services;
        private readonly Lock sync = new();
        private readonly Queue<TaskCompletionSource> displayWaiters = new();

        public List<Exception> UnhandledExceptions { get; } = [];
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public Task WaitForNextDisplayAsync(int timeoutMs = 5000)
        {
            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (sync)
                displayWaiters.Enqueue(waiter);
            return waiter.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
        }

        public Task<(int Id, Task Render)> BeginMountAsync<TComponent>(IDictionary<string, object?> parameters)
            where TComponent : IComponent =>
            Dispatcher.InvokeAsync(() =>
            {
                var component = InstantiateComponent(typeof(TComponent));
                var id = AssignRootComponentId(component);
                var render = RenderRootComponentAsync(id, ParameterView.FromDictionary(parameters));
                return (id, render);
            });

        public async Task<Task> BeginRenderAsync(int componentId, IDictionary<string, object?> parameters)
        {
            Task? render = null;
            await Dispatcher.InvokeAsync(() =>
            {
                render = RenderRootComponentAsync(componentId, ParameterView.FromDictionary(parameters));
            });
            return render!;
        }

        public Task<string> GetTextAsync(int componentId) => Dispatcher.InvokeAsync(() =>
        {
            var sb = new StringBuilder();
            CollectText(componentId, sb, new HashSet<int>());
            return sb.ToString();
        });

        private void CollectText(int componentId, StringBuilder sb, HashSet<int> visited)
        {
            if (!visited.Add(componentId)) return;
            var frames = GetCurrentRenderTreeFrames(componentId);
            for (var i = 0; i < frames.Count; i++)
            {
                ref var frame = ref frames.Array[i];
                switch (frame.FrameType)
                {
                    case RenderTreeFrameType.Text:
                        sb.Append(frame.TextContent);
                        break;
                    case RenderTreeFrameType.Markup:
                        sb.Append(frame.MarkupContent);
                        break;
                    case RenderTreeFrameType.Component:
                        if (frame.Component is not null)
                            CollectText(frame.ComponentId, sb, visited);
                        break;
                }
            }
        }

        protected override void HandleException(Exception exception)
        {
            UnhandledExceptions.Add(exception);
            lock (sync)
            {
                while (displayWaiters.TryDequeue(out var waiter))
                    waiter.TrySetException(exception);
            }
        }

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
        {
            lock (sync)
            {
                if (displayWaiters.TryDequeue(out var waiter))
                    waiter.TrySetResult();
            }
            return Task.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) services.Dispose();
        }
    }
#pragma warning restore BL0006
}
