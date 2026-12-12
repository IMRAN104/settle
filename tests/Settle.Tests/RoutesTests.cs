using System.Data.Common;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Settle.Web.Components;
using Settle.Web.Data;
using Xunit;

namespace Settle.Tests;

public sealed class RoutesTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"settle-routes-{Guid.NewGuid():N}.db");
    private readonly ServiceProvider dbServices;
    private readonly IDbContextFactory<HouseBook> realFactory;

    public RoutesTests()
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
    public async Task Navigating_away_from_a_failing_group_page_renders_the_destination_without_retrying_the_old_page()
    {
        var seed = new BookStore(realFactory, NullLogger<BookStore>.Instance);
        await seed.Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1");
        var failures = 0;
        var interceptor = new FailGroupCommandInterceptor(1, () => true, () => failures++);

        await using var host = CreateRenderer(nav, interceptor);
        var rootId = await host.MountAsync<Routes>();

        Assert.Contains("Something went wrong", await host.WaitForTextAsync(rootId, "Something went wrong"));
        Assert.Equal(1, failures);

        await host.NavigateAsync(nav, "http://localhost/");

        var text = await host.WaitForTextAsync(rootId, "Mirpur Mess");
        Assert.Contains("Group books", text);
        Assert.Contains("Mirpur Mess", text);
        Assert.DoesNotContain("Something went wrong", text);
        Assert.Equal(1, failures);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Navigating_between_different_group_ids_replaces_a_failed_boundary()
    {
        var seed = new BookStore(realFactory, NullLogger<BookStore>.Instance);
        await seed.Initialize();
        var secondId = await seed.Create("Uttara flat", "Asha, Bina");

        var nav = new TestNavigationManager("http://localhost/groups/1");
        var failures = 0;
        var interceptor = new FailGroupCommandInterceptor(1, () => true, () => failures++);

        await using var host = CreateRenderer(nav, interceptor);
        var rootId = await host.MountAsync<Routes>();

        Assert.Contains("Something went wrong", await host.WaitForTextAsync(rootId, "Something went wrong"));
        Assert.Equal(1, failures);

        await host.NavigateAsync(nav, $"http://localhost/groups/{secondId}");

        var text = await host.WaitForTextAsync(rootId, "Uttara flat");
        Assert.Contains("Uttara flat", text);
        Assert.DoesNotContain("Something went wrong", text);
        Assert.Equal(1, failures);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Try_again_recovers_the_current_boundary_in_place()
    {
        var seed = new BookStore(realFactory, NullLogger<BookStore>.Instance);
        await seed.Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1");
        var shouldFail = true;
        var interceptor = new FailGroupCommandInterceptor(1, () =>
        {
            if (!shouldFail) return false;
            shouldFail = false;
            return true;
        }, () => { });

        await using var host = CreateRenderer(nav, interceptor);
        var rootId = await host.MountAsync<Routes>();

        Assert.Contains("Something went wrong", await host.WaitForTextAsync(rootId, "Something went wrong"));

        var retryHandlerId = await host.FindButtonClickHandlerAsync(rootId, "Try again");
        Assert.NotEqual(0UL, retryHandlerId);
        await host.ClickAsync(retryHandlerId);

        var text = await host.WaitForTextAsync(rootId, "Mirpur Mess");
        Assert.Contains("Mirpur Mess", text);
        Assert.DoesNotContain("Something went wrong", text);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Saving_an_expense_and_navigating_away_keeps_the_new_page_and_records_the_expense()
    {
        var seed = new BookStore(realFactory, NullLogger<BookStore>.Instance);
        await seed.Initialize();
        var secondId = await seed.Create("Dhanmondi flat", "Tania, Mitu, Sumi");

        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        var gated = new GatedDbContextFactory(realFactory);

        await using var host = CreateRenderer(nav, gated);
        var rootId = await host.MountAsync<Routes>();
        Assert.Contains("Record expense", await host.WaitForTextAsync(rootId, "Record expense"));

        var labelHandler = await host.FindInputChangeHandlerAsync(rootId, "What was it for?");
        Assert.NotEqual(0UL, labelHandler);
        await host.ChangeInputAsync(labelHandler, "Internet bill");

        var amountHandler = await host.FindInputChangeHandlerAsync(rootId, "Amount in taka");
        Assert.NotEqual(0UL, amountHandler);
        await host.ChangeInputAsync(amountHandler, "600");

        var submitHandler = await host.FindFormSubmitHandlerAsync(rootId);
        Assert.NotEqual(0UL, submitHandler);

        var (appendEntered, releaseAppend) = gated.EnqueueGate();
        var saveTask = host.SubmitFormAsync(submitHandler);
        await appendEntered.WaitAsync(TimeSpan.FromSeconds(5));

        var destination = $"http://localhost/groups/{secondId}";
        await host.NavigateAsync(nav, destination);
        var groupBText = await host.WaitForTextAsync(rootId, "Dhanmondi flat");
        Assert.Contains("Tania", groupBText);
        Assert.Equal(destination, nav.Uri);

        releaseAppend.SetResult();
        await saveTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(destination, nav.Uri);
        var currentText = await host.GetTextAsync(rootId);
        Assert.Contains("Dhanmondi flat", currentText);
        Assert.DoesNotContain("Mirpur Mess", currentText);

        var verify = new BookStore(realFactory, NullLogger<BookStore>.Instance);
        var groupA = await verify.Read(1);
        var groupB = await verify.Read(secondId);
        Assert.NotNull(groupA);
        Assert.NotNull(groupB);
        Assert.Contains(groupA.Ledger.Expenses, e => e.Expense.Label == "Internet bill" && e.Expense.Total == 60000);
        Assert.DoesNotContain(groupB.Ledger.Expenses, e => e.Expense.Label == "Internet bill");
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Saving_an_expense_while_active_navigates_to_the_group_page()
    {
        var seed = new BookStore(realFactory, NullLogger<BookStore>.Instance);
        await seed.Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1/new");

        await using var host = CreateRenderer(nav, realFactory);
        var rootId = await host.MountAsync<Routes>();
        Assert.Contains("Record expense", await host.WaitForTextAsync(rootId, "Record expense"));

        var labelHandler = await host.FindInputChangeHandlerAsync(rootId, "What was it for?");
        Assert.NotEqual(0UL, labelHandler);
        await host.ChangeInputAsync(labelHandler, "Water filter");

        var amountHandler = await host.FindInputChangeHandlerAsync(rootId, "Amount in taka");
        Assert.NotEqual(0UL, amountHandler);
        await host.ChangeInputAsync(amountHandler, "400");

        var submitHandler = await host.FindFormSubmitHandlerAsync(rootId);
        Assert.NotEqual(0UL, submitHandler);
        await host.SubmitFormAsync(submitHandler);

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        var text = await host.WaitForTextAsync(rootId, "Water filter");
        Assert.Contains("Mirpur Mess", text);
        Assert.Contains("Water filter", text);
        Assert.Empty(host.UnhandledExceptions);
    }

    private TestRenderer CreateRenderer(TestNavigationManager nav, DbCommandInterceptor interceptor) =>
        CreateRenderer(nav, services =>
            services.AddDbContextFactory<HouseBook>(o => o.UseSqlite($"Data Source={path}").AddInterceptors(interceptor)));

    private static TestRenderer CreateRenderer(TestNavigationManager nav, IDbContextFactory<HouseBook> factory) =>
        CreateRenderer(nav, services => services.AddSingleton(factory));

    private static TestRenderer CreateRenderer(TestNavigationManager nav, Action<IServiceCollection> configureFactory)
    {
        var services = new ServiceCollection();
        configureFactory(services);
        var provider = services
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSingleton<ILogger<BookStore>>(NullLogger<BookStore>.Instance)
            .AddSingleton<NavigationManager>(nav)
            .AddSingleton<INavigationInterception, NoOpNavigationInterception>()
            .AddSingleton<IScrollToLocationHash, NoOpScrollToLocationHash>()
            .AddSingleton<IJSRuntime, NoOpJsRuntime>()
            .AddSingleton<IErrorBoundaryLogger, NoOpErrorBoundaryLogger>()
            .AddSingleton<BookStore>()
            .BuildServiceProvider();
        return new TestRenderer(provider);
    }

    private sealed class GatedDbContextFactory(IDbContextFactory<HouseBook> inner) : IDbContextFactory<HouseBook>
    {
        private readonly Queue<(TaskCompletionSource Entered, TaskCompletionSource Release)> gates = new();

        public (Task Entered, TaskCompletionSource Release) EnqueueGate()
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gates.Enqueue((entered, release));
            return (entered.Task, release);
        }

        public HouseBook CreateDbContext() => inner.CreateDbContext();

        public async Task<HouseBook> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            if (gates.TryDequeue(out var gate))
            {
                gate.Entered.TrySetResult();
                await gate.Release.Task;
            }
            return await inner.CreateDbContextAsync(cancellationToken);
        }
    }

    private sealed class FailGroupCommandInterceptor(int failingGroupId, Func<bool> shouldFail, Action onFail)
        : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("WHERE", StringComparison.OrdinalIgnoreCase) &&
                command.Parameters.Cast<DbParameter>().Any(p => Equals(p.Value, failingGroupId)) &&
                shouldFail())
            {
                onFail();
                throw new InvalidOperationException($"Persistent failure for group {failingGroupId}.");
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager(string initialUri) => Initialize("http://localhost/", initialUri);

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Uri = ToAbsoluteUri(uri).ToString();
            NotifyLocationChanged(isInterceptedLink: false);
        }
    }

    private sealed class NoOpNavigationInterception : INavigationInterception
    {
        public Task EnableNavigationInterceptionAsync() => Task.CompletedTask;
    }

    private sealed class NoOpScrollToLocationHash : IScrollToLocationHash
    {
        public Task RefreshScrollPositionForHash(string locationAbsolute) => Task.CompletedTask;
    }

    private sealed class NoOpJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }

    private sealed class NoOpErrorBoundaryLogger : IErrorBoundaryLogger
    {
        public ValueTask LogErrorAsync(Exception exception) => ValueTask.CompletedTask;
    }

#pragma warning disable BL0006
    private sealed class TestRenderer(ServiceProvider services)
        : Renderer(services, NullLoggerFactory.Instance)
    {
        private readonly ServiceProvider services = services;

        public List<Exception> UnhandledExceptions { get; } = [];
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public async Task<int> MountAsync<TComponent>() where TComponent : IComponent
        {
            var id = 0;
            await Dispatcher.InvokeAsync(async () =>
            {
                var component = InstantiateComponent(typeof(TComponent));
                id = AssignRootComponentId(component);
                await RenderRootComponentAsync(id);
            });
            return id;
        }

        public Task NavigateAsync(TestNavigationManager nav, string uri) =>
            Dispatcher.InvokeAsync(() => nav.NavigateTo(uri));

        public Task ClickAsync(ulong eventHandlerId) =>
            Dispatcher.InvokeAsync(() => DispatchEventAsync(eventHandlerId, new EventFieldInfo(), new MouseEventArgs()));

        public Task ChangeInputAsync(ulong eventHandlerId, string value) =>
            Dispatcher.InvokeAsync(() => DispatchEventAsync(eventHandlerId, new EventFieldInfo(), new ChangeEventArgs { Value = value }));

        public Task SubmitFormAsync(ulong eventHandlerId) =>
            Dispatcher.InvokeAsync(() => DispatchEventAsync(eventHandlerId, new EventFieldInfo(), EventArgs.Empty));

        public Task<string> GetTextAsync(int componentId) =>
            Dispatcher.InvokeAsync(() => GetText(componentId));

        public async Task<string> WaitForTextAsync(int componentId, string expected, int timeoutMs = 3000)
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                var text = await Dispatcher.InvokeAsync(() => GetText(componentId));
                if (text.Contains(expected, StringComparison.Ordinal) || Environment.TickCount64 >= deadline)
                    return text;
                await Task.Delay(10);
            }
        }

        public string GetText(int componentId)
        {
            var sb = new StringBuilder();
            CollectText(componentId, sb, new HashSet<int>());
            return sb.ToString();
        }

        public Task<ulong> FindButtonClickHandlerAsync(int componentId, string buttonText) =>
            Dispatcher.InvokeAsync(() => FindClickHandler(componentId, buttonText, new HashSet<int>()));

        public Task<ulong> FindInputChangeHandlerAsync(int componentId, string labelText) =>
            Dispatcher.InvokeAsync(() => FindLabelInputHandler(componentId, labelText, new HashSet<int>()));

        public Task<ulong> FindFormSubmitHandlerAsync(int componentId) =>
            Dispatcher.InvokeAsync(() => FindFormHandler(componentId, new HashSet<int>()));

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

        private ulong FindClickHandler(int componentId, string buttonText, HashSet<int> visited)
        {
            if (!visited.Add(componentId)) return 0;
            var frames = GetCurrentRenderTreeFrames(componentId);
            for (var i = 0; i < frames.Count; i++)
            {
                ref var frame = ref frames.Array[i];
                if (frame.FrameType == RenderTreeFrameType.Element &&
                    string.Equals(frame.ElementName, "button", StringComparison.OrdinalIgnoreCase))
                {
                    var end = i + frame.ElementSubtreeLength;
                    ulong handlerId = 0;
                    var text = new StringBuilder();
                    for (var j = i + 1; j < end; j++)
                    {
                        ref var child = ref frames.Array[j];
                        if (child.FrameType == RenderTreeFrameType.Attribute &&
                            string.Equals(child.AttributeName, "onclick", StringComparison.OrdinalIgnoreCase))
                            handlerId = child.AttributeEventHandlerId;
                        else if (child.FrameType == RenderTreeFrameType.Text)
                            text.Append(child.TextContent);
                    }
                    if (handlerId != 0 && text.ToString().Trim() == buttonText)
                        return handlerId;
                }
                else if (frame.FrameType == RenderTreeFrameType.Component && frame.Component is not null)
                {
                    var found = FindClickHandler(frame.ComponentId, buttonText, visited);
                    if (found != 0) return found;
                }
            }
            return 0;
        }

        private ulong FindLabelInputHandler(int componentId, string labelText, HashSet<int> visited)
        {
            if (!visited.Add(componentId)) return 0;
            var frames = GetCurrentRenderTreeFrames(componentId);
            for (var i = 0; i < frames.Count; i++)
            {
                ref var frame = ref frames.Array[i];
                if (frame.FrameType == RenderTreeFrameType.Element &&
                    string.Equals(frame.ElementName, "label", StringComparison.OrdinalIgnoreCase))
                {
                    var end = i + frame.ElementSubtreeLength;
                    var text = new StringBuilder();
                    ulong handlerId = 0;
                    for (var j = i + 1; j < end; j++)
                    {
                        ref var child = ref frames.Array[j];
                        if (child.FrameType == RenderTreeFrameType.Text)
                            text.Append(child.TextContent);
                        else if (child.FrameType == RenderTreeFrameType.Element &&
                            string.Equals(child.ElementName, "input", StringComparison.OrdinalIgnoreCase))
                        {
                            var inputEnd = j + child.ElementSubtreeLength;
                            for (var k = j + 1; k < inputEnd; k++)
                            {
                                ref var attr = ref frames.Array[k];
                                if (attr.FrameType == RenderTreeFrameType.Attribute &&
                                    string.Equals(attr.AttributeName, "onchange", StringComparison.OrdinalIgnoreCase))
                                    handlerId = attr.AttributeEventHandlerId;
                            }
                        }
                    }
                    if (handlerId != 0 && text.ToString().Trim() == labelText)
                        return handlerId;
                }
                else if (frame.FrameType == RenderTreeFrameType.Component && frame.Component is not null)
                {
                    var found = FindLabelInputHandler(frame.ComponentId, labelText, visited);
                    if (found != 0) return found;
                }
            }
            return 0;
        }

        private ulong FindFormHandler(int componentId, HashSet<int> visited)
        {
            if (!visited.Add(componentId)) return 0;
            var frames = GetCurrentRenderTreeFrames(componentId);
            for (var i = 0; i < frames.Count; i++)
            {
                ref var frame = ref frames.Array[i];
                if (frame.FrameType == RenderTreeFrameType.Element &&
                    string.Equals(frame.ElementName, "form", StringComparison.OrdinalIgnoreCase))
                {
                    var end = i + frame.ElementSubtreeLength;
                    for (var j = i + 1; j < end; j++)
                    {
                        ref var child = ref frames.Array[j];
                        if (child.FrameType == RenderTreeFrameType.Attribute &&
                            string.Equals(child.AttributeName, "onsubmit", StringComparison.OrdinalIgnoreCase))
                            return child.AttributeEventHandlerId;
                    }
                }
                else if (frame.FrameType == RenderTreeFrameType.Component && frame.Component is not null)
                {
                    var found = FindFormHandler(frame.ComponentId, visited);
                    if (found != 0) return found;
                }
            }
            return 0;
        }

        protected override void HandleException(Exception exception) => UnhandledExceptions.Add(exception);

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) services.Dispose();
        }
    }
#pragma warning restore BL0006
}
