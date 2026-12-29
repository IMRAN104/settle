using System.Collections.Concurrent;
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
using Settle.Web.Data;
using Settle.Web.Localization;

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

    public BlazorTestHost CreateHost(TestNavigationManager nav, IJSRuntime js) =>
        CreateHost(nav, s => s.AddSingleton(Factory), js);

    private static BlazorTestHost CreateHost(TestNavigationManager nav, Action<IServiceCollection> configureFactory, IJSRuntime? js = null)
    {
        var services = new ServiceCollection();
        configureFactory(services);
        var provider = services
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSingleton<ILogger<BookStore>>(NullLogger<BookStore>.Instance)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton<NavigationManager>(nav)
            .AddSingleton<INavigationInterception, NoOpNavigationInterception>()
            .AddSingleton<IScrollToLocationHash, NoOpScrollToLocationHash>()
            .AddSingleton(js ?? new NoOpJsRuntime())
            .AddSingleton<IErrorBoundaryLogger, NoOpErrorBoundaryLogger>()
            .AddSingleton<BookStore>()
            .AddSettleLocalization()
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

internal sealed class FailInsertInterceptor(string table, Func<Exception> createException, Func<bool>? shouldFail = null)
    : DbCommandInterceptor
{
    private bool Matches(DbCommand command) =>
        (shouldFail?.Invoke() ?? true) &&
        command.CommandText.Contains($"INSERT INTO \"{table}\"", StringComparison.OrdinalIgnoreCase);

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default) =>
        Matches(command) ? throw createException() : base.ReaderExecutingAsync(command, eventData, result, cancellationToken);

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default) =>
        Matches(command) ? throw createException() : base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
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

// A browser where picker.js could not be fetched: every dynamic import rejects.
internal sealed class FailingImportJsRuntime : IJSRuntime
{
    public int Imports { get; private set; }

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        if (identifier != "import") return ValueTask.FromResult(default(TValue)!);
        Imports++;
        throw new JSException("Failed to fetch dynamically imported module: http://localhost/picker.js");
    }
}

internal sealed class NoOpErrorBoundaryLogger : IErrorBoundaryLogger
{
    public ValueTask LogErrorAsync(Exception exception) => ValueTask.CompletedTask;
}

#pragma warning disable BL0006
internal sealed class BlazorTestHost : Renderer
{
    private readonly ServiceProvider services;
    private readonly Lock sync = new();
    private readonly LinkedList<TaskCompletionSource> displayWaiters = new();

    public BlazorTestHost(ServiceProvider services) : base(services, NullLoggerFactory.Instance)
    {
        this.services = services;
        // Lets components call ElementReference.FocusAsync; the no-op runtime answers it.
        ElementReferenceContext = new WebElementReferenceContext(services.GetRequiredService<IJSRuntime>());
    }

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
        Dispatcher.InvokeAsync(() => FindElement(componentId, (frames, i, end) => MatchButtonClick(frames, i, end, buttonText), 0UL));

    public Task<bool> IsButtonDisabledAsync(int componentId, string buttonText) =>
        Dispatcher.InvokeAsync(() => FindElement(componentId, (frames, i, end) => MatchButtonDisabled(frames, i, end, buttonText), false));

    // Finds a control wrapped by its label, or one the label points at with for="id".
    public Task<ulong> FindInputChangeHandlerAsync(int componentId, string labelText) =>
        Dispatcher.InvokeAsync(() =>
        {
            var wrapped = FindElement(componentId, (frames, i, end) => MatchLabelControl(frames, i, end, labelText), 0UL);
            if (wrapped != 0) return wrapped;
            var target = FindElement(componentId, (frames, i, end) => MatchLabelFor(frames, i, end, labelText), (string?)null);
            return target is null ? 0UL : FindElement(componentId, (frames, i, end) => MatchById(frames, i, end, target, "onchange"), 0UL);
        });

    public async Task OpenCategoriesAsync(int componentId)
    {
        var open = await Dispatcher.InvokeAsync(() =>
            FindElement(componentId, (frames, i, end) => MatchById(frames, i, end, "category", "onclick"), 0UL));
        if (open == 0)
            throw new InvalidOperationException("No category picker found.");
        await ClickAsync(open);
    }

    // Types into the category picker and presses Enter. With no match that opens the custom
    // name field prefilled from the search, which the add button then saves for the group.
    public async Task ChooseCategoryAsync(int componentId, string text, string addButton = "Add")
    {
        var (search, key) = await Dispatcher.InvokeAsync(() => (
            FindElement(componentId, (frames, i, end) => MatchById(frames, i, end, "category", "oninput"), 0UL),
            FindElement(componentId, (frames, i, end) => MatchById(frames, i, end, "category", "onkeydown"), 0UL)));
        if (search == 0 || key == 0)
            throw new InvalidOperationException("No category picker found.");
        await Dispatcher.InvokeAsync(() => DispatchEventAsync(search, new EventFieldInfo(), new ChangeEventArgs { Value = text }));
        await Dispatcher.InvokeAsync(() => DispatchEventAsync(key, new EventFieldInfo(), new KeyboardEventArgs { Key = "Enter" }));
        var add = await FindButtonClickHandlerAsync(componentId, addButton);
        if (add != 0) await ClickAsync(add);
    }

    // Fires one event on the element with this id, for controls the label helpers can't reach.
    public async Task DispatchByIdAsync(int componentId, string id, string eventName, EventArgs args)
    {
        var handler = await Dispatcher.InvokeAsync(() =>
            FindElement(componentId, (frames, i, end) => MatchById(frames, i, end, id, eventName), 0UL));
        if (handler == 0)
            throw new InvalidOperationException($"No {eventName} handler on #{id}.");
        await Dispatcher.InvokeAsync(() => DispatchEventAsync(handler, new EventFieldInfo(), args));
    }

    // Opens the picker's "+ Add a new category" field and types a name into it, without adding.
    public async Task StartCustomCategoryAsync(int componentId, string name)
    {
        await OpenCategoriesAsync(componentId);
        await DispatchByIdAsync(componentId, "category-option-other", "onclick", new MouseEventArgs());
        await DispatchByIdAsync(componentId, "category-custom", "oninput", new ChangeEventArgs { Value = name });
    }

    // Types into the category picker without choosing a row, like a user who then tabs away.
    public async Task TypeCategoryAsync(int componentId, string text)
    {
        var search = await Dispatcher.InvokeAsync(() =>
            FindElement(componentId, (frames, i, end) => MatchById(frames, i, end, "category", "oninput"), 0UL));
        if (search == 0)
            throw new InvalidOperationException("No category picker found.");
        await Dispatcher.InvokeAsync(() => DispatchEventAsync(search, new EventFieldInfo(), new ChangeEventArgs { Value = text }));
    }

    // Leaves the category field by Tab (keydown, then the blur it causes) or by a pointer elsewhere.
    public async Task LeaveCategoryAsync(int componentId, bool byTab)
    {
        if (byTab)
        {
            var key = await Dispatcher.InvokeAsync(() =>
                FindElement(componentId, (frames, i, end) => MatchById(frames, i, end, "category", "onkeydown"), 0UL));
            await Dispatcher.InvokeAsync(() => DispatchEventAsync(key, new EventFieldInfo(), new KeyboardEventArgs { Key = "Tab" }));
        }
        var blur = await Dispatcher.InvokeAsync(() =>
            FindElement(componentId, (frames, i, end) => MatchById(frames, i, end, "category", "onfocusout"), 0UL));
        if (blur == 0)
            throw new InvalidOperationException("No category picker found.");
        await Dispatcher.InvokeAsync(() => DispatchEventAsync(blur, new EventFieldInfo(), new FocusEventArgs { Type = "focusout" }));
    }

    // The attributes rendered on the element with this id, or null when there is none.
    public Task<Dictionary<string, string?>?> GetAttributesAsync(int componentId, string id) =>
        Dispatcher.InvokeAsync(() => FindElement(componentId, (frames, i, end) =>
        {
            var attributes = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var j = i + 1; j < end && frames[j].FrameType == RenderTreeFrameType.Attribute; j++)
                attributes[frames[j].AttributeName] = frames[j].AttributeValue?.ToString();
            return attributes.TryGetValue("id", out var found) && found == id ? (true, attributes) : default;
        }, (Dictionary<string, string?>?)null));

    public Task<ulong> FindControlByAriaLabelAsync(int componentId, string ariaLabel) =>
        Dispatcher.InvokeAsync(() => FindElement(componentId, (frames, i, end) => MatchAriaControl(frames, i, end, ariaLabel), 0UL));

    public Task<ulong> FindFormSubmitHandlerAsync(int componentId) =>
        Dispatcher.InvokeAsync(() => FindElement(componentId, MatchFormSubmit, 0UL));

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

    private T FindElement<T>(int componentId, Func<RenderTreeFrame[], int, int, (bool Found, T Value)> match, T fallback) =>
        TryFindElement(componentId, new HashSet<int>(), match, out var value) ? value : fallback;

    private bool TryFindElement<T>(int componentId, HashSet<int> visited,
        Func<RenderTreeFrame[], int, int, (bool Found, T Value)> match, out T value)
    {
        value = default!;
        if (!visited.Add(componentId)) return false;
        var frames = GetCurrentRenderTreeFrames(componentId);
        for (var i = 0; i < frames.Count; i++)
        {
            ref var frame = ref frames.Array[i];
            if (frame.FrameType == RenderTreeFrameType.Element)
            {
                var result = match(frames.Array, i, i + frame.ElementSubtreeLength);
                if (result.Found)
                {
                    value = result.Value;
                    return true;
                }
            }
            else if (frame.FrameType == RenderTreeFrameType.Component && frame.Component is not null &&
                TryFindElement(frame.ComponentId, visited, match, out value))
            {
                return true;
            }
        }
        return false;
    }

    private static (bool Found, ulong Value) MatchButtonClick(RenderTreeFrame[] frames, int index, int end, string buttonText)
    {
        if (!string.Equals(frames[index].ElementName, "button", StringComparison.OrdinalIgnoreCase))
            return default;
        ulong handlerId = 0;
        var text = new StringBuilder();
        for (var j = index + 1; j < end; j++)
        {
            ref var child = ref frames[j];
            if (child.FrameType == RenderTreeFrameType.Attribute &&
                string.Equals(child.AttributeName, "onclick", StringComparison.OrdinalIgnoreCase))
                handlerId = child.AttributeEventHandlerId;
            else if (child.FrameType == RenderTreeFrameType.Text)
                text.Append(child.TextContent);
        }
        return handlerId != 0 && text.ToString().Trim() == buttonText ? (true, handlerId) : default;
    }

    private static (bool Found, bool Value) MatchButtonDisabled(RenderTreeFrame[] frames, int index, int end, string buttonText)
    {
        if (!string.Equals(frames[index].ElementName, "button", StringComparison.OrdinalIgnoreCase))
            return default;
        var disabled = false;
        var text = new StringBuilder();
        for (var j = index + 1; j < end; j++)
        {
            ref var child = ref frames[j];
            if (child.FrameType == RenderTreeFrameType.Attribute &&
                string.Equals(child.AttributeName, "disabled", StringComparison.OrdinalIgnoreCase))
                disabled = child.AttributeValue is true || string.Equals(child.AttributeValue?.ToString(), "disabled", StringComparison.OrdinalIgnoreCase);
            else if (child.FrameType == RenderTreeFrameType.Text)
                text.Append(child.TextContent);
        }
        return text.ToString().Trim() == buttonText ? (true, disabled) : default;
    }

    private static (bool Found, ulong Value) MatchLabelControl(RenderTreeFrame[] frames, int index, int end, string labelText)
    {
        if (!string.Equals(frames[index].ElementName, "label", StringComparison.OrdinalIgnoreCase))
            return default;
        var text = new StringBuilder();
        ulong handlerId = 0;
        for (var j = index + 1; j < end; j++)
        {
            ref var child = ref frames[j];
            if (child.FrameType == RenderTreeFrameType.Text)
            {
                text.Append(child.TextContent);
            }
            else if (child.FrameType == RenderTreeFrameType.Element && IsInputOrSelect(child.ElementName))
            {
                var controlEnd = j + child.ElementSubtreeLength;
                for (var k = j + 1; k < controlEnd; k++)
                {
                    ref var attr = ref frames[k];
                    if (attr.FrameType == RenderTreeFrameType.Attribute &&
                        string.Equals(attr.AttributeName, "onchange", StringComparison.OrdinalIgnoreCase))
                        handlerId = attr.AttributeEventHandlerId;
                }
                j = controlEnd - 1;
            }
        }
        return handlerId != 0 && text.ToString().Trim() == labelText ? (true, handlerId) : default;
    }

    private static (bool Found, string? Value) MatchLabelFor(RenderTreeFrame[] frames, int index, int end, string labelText)
    {
        if (!string.Equals(frames[index].ElementName, "label", StringComparison.OrdinalIgnoreCase))
            return default;
        string? target = null;
        var text = new StringBuilder();
        for (var j = index + 1; j < end; j++)
        {
            ref var child = ref frames[j];
            if (child.FrameType == RenderTreeFrameType.Attribute && child.AttributeName == "for")
                target = child.AttributeValue?.ToString();
            else if (child.FrameType == RenderTreeFrameType.Text)
                text.Append(child.TextContent);
        }
        return target is not null && text.ToString().Trim() == labelText ? (true, target) : default;
    }

    private static (bool Found, ulong Value) MatchById(RenderTreeFrame[] frames, int index, int end, string id, string eventName)
    {
        string? foundId = null;
        ulong handlerId = 0;
        for (var j = index + 1; j < end && frames[j].FrameType == RenderTreeFrameType.Attribute; j++)
        {
            ref var attr = ref frames[j];
            if (attr.AttributeName == "id") foundId = attr.AttributeValue?.ToString();
            else if (string.Equals(attr.AttributeName, eventName, StringComparison.OrdinalIgnoreCase)) handlerId = attr.AttributeEventHandlerId;
        }
        return foundId == id && handlerId != 0 ? (true, handlerId) : default;
    }

    private static (bool Found, ulong Value) MatchAriaControl(RenderTreeFrame[] frames, int index, int end, string ariaLabel)
    {
        if (!IsInputOrSelect(frames[index].ElementName))
            return default;
        ulong handlerId = 0;
        string? foundAria = null;
        for (var j = index + 1; j < end; j++)
        {
            ref var attr = ref frames[j];
            if (attr.FrameType != RenderTreeFrameType.Attribute) continue;
            if (string.Equals(attr.AttributeName, "onchange", StringComparison.OrdinalIgnoreCase))
                handlerId = attr.AttributeEventHandlerId;
            else if (string.Equals(attr.AttributeName, "aria-label", StringComparison.OrdinalIgnoreCase))
                foundAria = attr.AttributeValue?.ToString();
        }
        return handlerId != 0 && string.Equals(foundAria, ariaLabel, StringComparison.Ordinal) ? (true, handlerId) : default;
    }

    private static (bool Found, ulong Value) MatchFormSubmit(RenderTreeFrame[] frames, int index, int end)
    {
        if (!string.Equals(frames[index].ElementName, "form", StringComparison.OrdinalIgnoreCase))
            return default;
        for (var j = index + 1; j < end; j++)
        {
            ref var child = ref frames[j];
            if (child.FrameType == RenderTreeFrameType.Attribute &&
                string.Equals(child.AttributeName, "onsubmit", StringComparison.OrdinalIgnoreCase))
                return (true, child.AttributeEventHandlerId);
        }
        return default;
    }

    private static bool IsInputOrSelect(string elementName) =>
        string.Equals(elementName, "input", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(elementName, "select", StringComparison.OrdinalIgnoreCase);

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
