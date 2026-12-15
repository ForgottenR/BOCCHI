using System.Collections.Concurrent;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using Ocelot.Chain;
using Ocelot.Chain.Extensions;
using Ocelot.Chain.Middleware.Chain;
using Ocelot.Chain.Recipes;
using Ocelot.Chain.Middleware.Step;
using Ocelot.Chain.Thread;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.Pathfinding;
using Xunit;

namespace BOCCHI.Tests;

public class ChainRetryAndWaitTests
{
    [Fact]
    public async Task RetrySucceedsOnThirdAttempt()
    {
        using FakeMainThread main = new();
        ChainContext context = new("retry", new ServiceProvider(main));
        int attempts = 0;
        IChain chain = new Chain("retry", context.ServiceProvider)
            .UseMiddleware(new RetryChainMiddleware(new QuietLog<ChainRetryAndWaitTests>()) { MaxAttempts = 3, DelayMs = 1 })
            .Then(() => ++attempts < 3 ? StepResult.Failure("retry") : StepResult.Success(), "transient");

        ChainResult result = await chain.ExecuteAsync(context);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, attempts);
        Assert.Equal(3, context.GetData<int>("ChainAttempt"));
    }

    [Fact]
    public async Task RetryFailsAtMaximumAttempts()
    {
        using FakeMainThread main = new();
        ChainContext context = new("retry", new ServiceProvider(main));
        int attempts = 0;
        IChain chain = new Chain("retry", context.ServiceProvider)
            .UseMiddleware(new RetryChainMiddleware(new QuietLog<ChainRetryAndWaitTests>()) { MaxAttempts = 2, DelayMs = 1 })
            .Then(() =>
            {
                attempts++;
                return StepResult.Failure("still failing");
            }, "persistent");

        ChainResult result = await chain.ExecuteAsync(context);

        Assert.True(result.IsError);
        Assert.Equal("still failing", result.ErrorMessage);
        Assert.Equal(2, attempts);
        Assert.Equal(2, context.GetData<int>("ChainAttempt"));
    }

    [Fact]
    public async Task WaitUntilSucceedsWhenPredicateTurnsTrue()
    {
        using FakeMainThread main = new();
        int checks = 0;
        bool allChecksOnMain = true;
        IChain chain = new Chain("wait", new ServiceProvider(main))
            .WaitUntil(_ =>
            {
                allChecksOnMain &= main.IsMainThread;
                return new ValueTask<bool>(++checks == 3);
            }, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(1));

        ChainResult result = await chain.ExecuteAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(3, checks);
        Assert.True(allChecksOnMain);
    }

    [Fact]
    public async Task WaitUntilFailsAfterTimeout()
    {
        using FakeMainThread main = new();
        IChain chain = new Chain("wait", new ServiceProvider(main))
            .WaitUntil(_ => new ValueTask<bool>(false), TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(1));

        ChainResult result = await chain.ExecuteAsync();

        Assert.True(result.IsError);
        Assert.Contains("WaitUntil timed out", result.ErrorMessage);
    }

    [Fact]
    public async Task WaitUntilWithZeroTimeoutChecksOnceAndFails()
    {
        using FakeMainThread main = new();
        int checks = 0;
        IChain chain = new Chain("wait", new ServiceProvider(main))
            .WaitUntil(_ =>
            {
                checks++;
                return new ValueTask<bool>(false);
            }, TimeSpan.Zero, TimeSpan.FromMilliseconds(1));

        ChainResult result = await chain.ExecuteAsync();

        Assert.True(result.IsError);
        Assert.Equal(1, checks);
    }

    [Fact]
    public async Task WaitUntilCancellationCancelsChain()
    {
        using FakeMainThread main = new();
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource<bool> evaluated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ranAfter = false;
        IChain chain = new Chain("wait", new ServiceProvider(main))
            .WaitUntil(_ =>
            {
                evaluated.TrySetResult(true);
                return new ValueTask<bool>(false);
            }, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(1))
            .Then(() => ranAfter = true, "after");

        Task<ChainResult> execution = chain.ExecuteAsync(cancellation.Token);
        await evaluated.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();
        ChainResult result = await execution;

        Assert.True(result.IsCanceled);
        Assert.False(ranAfter);
    }

    [Fact]
    public async Task StepExceptionKeepsOriginalExceptionAndStepName()
    {
        using FakeMainThread main = new();
        InvalidOperationException exception = new("original failure");
        IChain chain = new Chain("exception", new ServiceProvider(main))
            .Then((Action)(() => throw exception), "named failing step");

        ChainResult result = await chain.ExecuteAsync();

        Assert.True(result.IsError);
        Assert.Contains("named failing step", result.ErrorMessage);
        Assert.Contains("original failure", result.ErrorMessage);
        Assert.Same(exception, Assert.IsType<InvalidOperationException>(result.Exception).InnerException);
    }

    [Fact]
    public async Task PathRetryUsesTheWiderThresholdOnlyOnTheSecondAttempt()
    {
        using FakeMainThread main = new();
        ServiceProvider services = new(main);
        PathfindToChain recipe = new(
            StandIn.For<IChainFactory>(f => f.Answers("Create", args => new Chain((string)args[0]!, services))),
            StandIn.For<IPathfinder>(p => p.Answers("GetState", PathfindingState.Moving)),
            StandIn.For<IVNavmeshIpc>(v => v.Answers("IsNavmeshReady", true)),
            StandIn.For<IObjectTable>(o => o.Answers(
                "LocalPlayer",
                StandIn.For<IPlayerCharacter>(p => p.Answers("Position", new Vector3(10f, 0f, 0f))))),
            new QuietLog<PathfindToChain>());
        IChain chain = recipe.Build(new PathfinderConfig(Vector3.Zero)
        {
            DistanceThreshold = 5f,
            RetryDistanceThreshold = 15f,
        });
        ChainContext context = new("path retry", services);

        ChainResult result = await chain.ExecuteAsync(context);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, context.GetData<int>("ChainAttempt"));
    }

    private sealed class ServiceProvider(IMainThread main) : IServiceProvider
    {
        private readonly LogChainMiddleware chainLogger = new(new QuietLog<LogChainMiddleware>());

        private readonly LogStepMiddleware stepLogger = new(new QuietLog<LogStepMiddleware>());

        private readonly RunOnMainThreadMiddleware mainThreadMiddleware = new(main);

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IMainThread)
                ? main
                : serviceType == typeof(LogChainMiddleware)
                    ? chainLogger
                    : serviceType == typeof(LogStepMiddleware)
                        ? stepLogger
                        : serviceType == typeof(RunOnMainThreadMiddleware)
                            ? mainThreadMiddleware
                            : null;
    }

    private sealed class FakeMainThread : IMainThread, IDisposable
    {
        private readonly BlockingCollection<Action> queue = new();

        private readonly Thread thread;

        public FakeMainThread()
        {
            thread = new Thread(() =>
            {
                foreach (Action action in queue.GetConsumingEnumerable())
                {
                    action();
                }
            }) { IsBackground = true };
            thread.Start();
        }

        public bool IsMainThread => Thread.CurrentThread == thread;

        public Task SwitchAsync(CancellationToken ct = default) => InvokeAsync(() => Task.CompletedTask, ct);

        public Task<T> InvokeAsync<T>(Func<Task<T>> func, CancellationToken ct = default)
        {
            if (IsMainThread)
            {
                return func();
            }

            TaskCompletionSource<Task<T>> started = new();
            queue.Add(() => started.SetResult(func()));
            return started.Task.Unwrap();
        }

        public Task InvokeAsync(Func<Task> func, CancellationToken ct = default)
            => InvokeAsync(async () =>
            {
                await func();
                return true;
            }, ct);

        public void Post(Action action) => queue.Add(action);

        public void Dispose() => queue.CompleteAdding();
    }
}
