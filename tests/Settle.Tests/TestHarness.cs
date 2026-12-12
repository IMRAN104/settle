using System.Collections.Concurrent;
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
using Settle.Web.Data;

namespace Settle.Tests;

internal sealed class TempDatabase : IDisposable
{
    public string Path { get; }
    private readonly ServiceProvider services;
    public IDbContextFactory<HouseBook> Factory { get; }

    public TempDatabase(string prefix = "settle")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}.db");
        services = new ServiceCollection()
            .AddDbContextFactory<HouseBook>(o => o.UseSqlite($"Data Source={Path}"))
            .BuildServiceProvider();
        Factory = services.GetRequiredService<IDbContextFactory<HouseBook>>();
    }

    public BookStore CreateStore(ILogger<BookStore>? logger = null) =>
        new(Factory, logger ?? NullLogger<BookStore>.Instance);

    public async Task<int> SeedTwoGroupsAsync()
    {
        var store = CreateStore();
        await store.Initialize();
        return await store.Create("Dhanmondi flat", "Tania, Mitu, Sumi");
    }

    public BlazorTestHost CreateHost(TestNavigationManager? nav = null, IDbContextFactory<HouseBook>? factory = null) =>
        CreateHost(nav ?? new TestNavigationManager("http://localhost/"), s => s.AddSingleton(factory ?? Factory));

    public BlazorTestHost CreateHost(TestNavigationManager nav, DbCommandInterceptor interceptor) =>
        CreateHost(nav, s =>
            s.AddDbContextFactory<HouseBook>(o => o.UseSqlite($"Data Source={Path}").AddInterceptors(interceptor)));

    private static BlazorTestHost CreateHost(TestNavigationManager nav, Action<IServiceCollection> configureFactory)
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
        return new BlazorTestHost(provider);
    }

    public void Dispose()
    {
        services.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { Path, Path + "-wal", Path + "-shm" })
            File.Delete(file);
    }
}

internal sealed class GatedDbContextFactory(IDbContextFactory<HouseBook> inner) : IDbContextFactory<HouseBook>
{
    private readonly ConcurrentQueue<(TaskCompletionSource Entered, TaskCompletionSource Release)> gates = new();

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

internal sealed class CaptureLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, exception, formatter(state, exception)));
}

internal sealed class TestNavigationManager : NavigationManager
{
    public TestNavigationManager(string initialUri = "http://localhost/") => Initialize("http://localhost/", initialUri);

    protected override void NavigateToCore(string uri, NavigationOptions options)
    {
        Uri = ToAbsoluteUri(uri).ToString();
        NotifyLocationChanged(isInterceptedLink: false);
    }
}

internal sealed class NoOpNavigationInterception : INavigationInterception
{
    public Task EnableNavigationInterceptionAsync() => Task.CompletedTask;
}

internal sealed class NoOpScrollToLocationHash : IScrollToLocationHash
{
    public Task RefreshScrollPositionForHash(string locationAbsolute) => Task.CompletedTask;
}

internal sealed class NoOpJsRuntime : IJSRuntime
{
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
}

internal sealed class NoOpErrorBoundaryLogger : IErrorBoundaryLogger
{
    public ValueTask LogErrorAsync(Exception exception) => ValueTask.CompletedTask;
}

#pragma warning disable BL0006
internal sealed class BlazorTestHost(ServiceProvider services)
    : Renderer(services, NullLoggerFactory.Instance)
{
    private readonly ServiceProvider services = services;
    private readonly Lock sync = new();
    private readonly LinkedList<TaskCompletionSource> displayWaiters = new();

    public List<Exception> UnhandledExceptions { get; } = [];
    public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

    public async Task WaitForNextDisplayAsync(int timeoutMs = 5000)
    {
        var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        LinkedListNode<TaskCompletionSource> node;
        lock (sync)
            node = displayWaiters.AddLast(waiter);
        try
        {
            await waiter.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
        }
        catch
        {
            lock (sync)
            {
                if (node.List is not null)
                    displayWaiters.Remove(node);
            }
            throw;
        }
    }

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

    public Task RemoveRootAsync(int componentId) =>
        Dispatcher.InvokeAsync(() => RemoveRootComponent(componentId));

    public Task NavigateAsync(TestNavigationManager nav, string uri) =>
        Dispatcher.InvokeAsync(() => nav.NavigateTo(uri));

    public Task ClickAsync(ulong eventHandlerId) =>
        Dispatcher.InvokeAsync(() => DispatchEventAsync(eventHandlerId, new EventFieldInfo(), new MouseEventArgs()));

    public Task ChangeInputAsync(ulong eventHandlerId, object? value) =>
        Dispatcher.InvokeAsync(() => DispatchEventAsync(eventHandlerId, new EventFieldInfo(), new ChangeEventArgs { Value = value }));

    public Task SubmitFormAsync(ulong eventHandlerId) =>
        Dispatcher.InvokeAsync(() => DispatchEventAsync(eventHandlerId, new EventFieldInfo(), EventArgs.Empty));

    public async Task SetInputAsync(int componentId, string labelText, object? value)
    {
        var handler = await FindInputChangeHandlerAsync(componentId, labelText);
        if (handler == 0)
            throw new InvalidOperationException($"No input or select control found for label \"{labelText}\".");
        await ChangeInputAsync(handler, value);
    }

    public async Task SetAriaInputAsync(int componentId, string ariaLabel, object? value)
    {
        var handler = await FindControlByAriaLabelAsync(componentId, ariaLabel);
        if (handler == 0)
            throw new InvalidOperationException($"No control found for aria-label \"{ariaLabel}\".");
        await ChangeInputAsync(handler, value);
    }

    public async Task SubmitFormAsync(int componentId)
    {
        var handler = await FindFormSubmitHandlerAsync(componentId);
        if (handler == 0)
            throw new InvalidOperationException("No form submit handler found.");
        await SubmitFormAsync(handler);
    }

    public Task<string> GetTextAsync(int componentId) =>
        Dispatcher.InvokeAsync(() => GetText(componentId));

    public async Task<string> WaitForTextAsync(int componentId, string expected, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        string lastText;
        while (true)
        {
            lastText = await Dispatcher.InvokeAsync(() => GetText(componentId));
            if (lastText.Contains(expected, StringComparison.Ordinal))
                return lastText;
            if (Environment.TickCount64 >= deadline)
                throw new TimeoutException($"Timed out waiting for \"{expected}\". Last rendered text: \"{lastText}\"");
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

    public Task<bool> IsButtonDisabledAsync(int componentId, string buttonText) =>
        Dispatcher.InvokeAsync(() => FindButtonDisabled(componentId, buttonText, new HashSet<int>()));

    public Task<ulong> FindInputChangeHandlerAsync(int componentId, string labelText) =>
        Dispatcher.InvokeAsync(() => FindLabelControlHandler(componentId, labelText, new HashSet<int>()));

    public Task<ulong> FindControlByAriaLabelAsync(int componentId, string ariaLabel) =>
        Dispatcher.InvokeAsync(() => FindAriaLabelControlHandler(componentId, ariaLabel, new HashSet<int>()));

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

    private bool FindButtonDisabled(int componentId, string buttonText, HashSet<int> visited)
    {
        if (!visited.Add(componentId)) return false;
        var frames = GetCurrentRenderTreeFrames(componentId);
        for (var i = 0; i < frames.Count; i++)
        {
            ref var frame = ref frames.Array[i];
            if (frame.FrameType == RenderTreeFrameType.Element &&
                string.Equals(frame.ElementName, "button", StringComparison.OrdinalIgnoreCase))
            {
                var end = i + frame.ElementSubtreeLength;
                var disabled = false;
                var text = new StringBuilder();
                for (var j = i + 1; j < end; j++)
                {
                    ref var child = ref frames.Array[j];
                    if (child.FrameType == RenderTreeFrameType.Attribute &&
                        string.Equals(child.AttributeName, "disabled", StringComparison.OrdinalIgnoreCase))
                        disabled = child.AttributeValue is true || string.Equals(child.AttributeValue?.ToString(), "disabled", StringComparison.OrdinalIgnoreCase);
                    else if (child.FrameType == RenderTreeFrameType.Text)
                        text.Append(child.TextContent);
                }
                if (text.ToString().Trim() == buttonText)
                    return disabled;
            }
            else if (frame.FrameType == RenderTreeFrameType.Component && frame.Component is not null)
            {
                if (FindButtonDisabled(frame.ComponentId, buttonText, visited))
                    return true;
            }
        }
        return false;
    }

    private ulong FindLabelControlHandler(int componentId, string labelText, HashSet<int> visited)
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
                    {
                        text.Append(child.TextContent);
                    }
                    else if (child.FrameType == RenderTreeFrameType.Element &&
                        (string.Equals(child.ElementName, "input", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(child.ElementName, "select", StringComparison.OrdinalIgnoreCase)))
                    {
                        var controlEnd = j + child.ElementSubtreeLength;
                        for (var k = j + 1; k < controlEnd; k++)
                        {
                            ref var attr = ref frames.Array[k];
                            if (attr.FrameType == RenderTreeFrameType.Attribute &&
                                string.Equals(attr.AttributeName, "onchange", StringComparison.OrdinalIgnoreCase))
                                handlerId = attr.AttributeEventHandlerId;
                        }
                        j = controlEnd - 1;
                    }
                }
                if (handlerId != 0 && text.ToString().Trim() == labelText)
                    return handlerId;
            }
            else if (frame.FrameType == RenderTreeFrameType.Component && frame.Component is not null)
            {
                var found = FindLabelControlHandler(frame.ComponentId, labelText, visited);
                if (found != 0) return found;
            }
        }
        return 0;
    }

    private ulong FindAriaLabelControlHandler(int componentId, string ariaLabel, HashSet<int> visited)
    {
        if (!visited.Add(componentId)) return 0;
        var frames = GetCurrentRenderTreeFrames(componentId);
        for (var i = 0; i < frames.Count; i++)
        {
            ref var frame = ref frames.Array[i];
            if (frame.FrameType == RenderTreeFrameType.Element &&
                (string.Equals(frame.ElementName, "input", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(frame.ElementName, "select", StringComparison.OrdinalIgnoreCase)))
            {
                var end = i + frame.ElementSubtreeLength;
                ulong handlerId = 0;
                string? foundAria = null;
                for (var j = i + 1; j < end; j++)
                {
                    ref var attr = ref frames.Array[j];
                    if (attr.FrameType != RenderTreeFrameType.Attribute) continue;
                    if (string.Equals(attr.AttributeName, "onchange", StringComparison.OrdinalIgnoreCase))
                        handlerId = attr.AttributeEventHandlerId;
                    else if (string.Equals(attr.AttributeName, "aria-label", StringComparison.OrdinalIgnoreCase))
                        foundAria = attr.AttributeValue?.ToString();
                }
                if (handlerId != 0 && string.Equals(foundAria, ariaLabel, StringComparison.Ordinal))
                    return handlerId;
            }
            else if (frame.FrameType == RenderTreeFrameType.Component && frame.Component is not null)
            {
                var found = FindAriaLabelControlHandler(frame.ComponentId, ariaLabel, visited);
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

    protected override void HandleException(Exception exception)
    {
        UnhandledExceptions.Add(exception);
        lock (sync)
        {
            while (displayWaiters.First is { } first)
            {
                displayWaiters.RemoveFirst();
                first.Value.TrySetException(exception);
            }
        }
    }

    protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
    {
        lock (sync)
        {
            if (displayWaiters.First is { } first)
            {
                displayWaiters.RemoveFirst();
                first.Value.TrySetResult();
            }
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
