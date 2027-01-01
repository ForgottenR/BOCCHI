using BOCCHI.Common.Config;
using BOCCHI.Common.Services.Paths;
using Dalamud.Plugin.Services;
using Ocelot.Chain;
using Ocelot.Chain.Extensions;
using Ocelot.Chain.Middleware.Chain;
using Ocelot.Chain.Middleware.Step;
using Ocelot.Chain.Recipes;
using Ocelot.Chain.Thread;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.Pathfinding;
using System.Numerics;
using Xunit;

namespace BOCCHI.Tests;

public class ManualYieldPathfindTests
{
    private static readonly TimeSpan ResumeDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);

    [Fact]
    public async Task NormalCompletionDoesNotStopOrRepath()
    {
        int passes = 0;
        (IPathfinder pathfinder, Counter pfStop) = CreatePathfinder();
        (IVNavmeshIpc vnav, Counter navStop) = CreateVnav();
        ManualYieldPathfindStep step = BuildStep(Pass(_ =>
        {
            passes++;
            return Task.FromResult(ChainResult.Success());
        }), () => false, pathfinder, vnav, ResumeDelay);

        StepResult result = await step.ExecuteAsync(Context());

        Assert.True(result.IsSuccess);
        Assert.Equal(1, passes);
        Assert.Equal(0, pfStop.Value);
        Assert.Equal(0, navStop.Value);
    }

    [Fact]
    public async Task ManualMovementStopsPathingAndRepathsAfterRelease()
    {
        bool manual = false;
        int passes = 0;
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        (IPathfinder pathfinder, Counter pfStop) = CreatePathfinder();
        (IVNavmeshIpc vnav, Counter navStop) = CreateVnav();
        IChain pass = Pass(token =>
        {
            if (Interlocked.Increment(ref passes) == 1)
            {
                firstStarted.TrySetResult();
                return CanceledOnToken(token);
            }

            return Task.FromResult(ChainResult.Success());
        });
        ManualYieldPathfindStep step = BuildStep(pass, () => manual, pathfinder, vnav, ResumeDelay);

        Task<StepResult> execution = step.ExecuteAsync(Context());
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        manual = true;
        await Task.Delay(40);

        Assert.Equal(1, passes);
        Assert.True(pfStop.Value > 0);
        Assert.True(navStop.Value > 0);
        Assert.False(execution.IsCompleted);

        manual = false;
        await Task.Delay(35);
        Assert.Equal(1, passes);
        Assert.False(execution.IsCompleted);

        StepResult result = await execution.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(result.IsSuccess);
        Assert.Equal(2, passes);
    }

    [Fact]
    public async Task RepeatedInputInsideWindowResetsResumeTimer()
    {
        bool manual = false;
        int passes = 0;
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IChain pass = Pass(token =>
        {
            if (Interlocked.Increment(ref passes) == 1)
            {
                firstStarted.TrySetResult();
                return CanceledOnToken(token);
            }

            return Task.FromResult(ChainResult.Success());
        });
        ManualYieldPathfindStep step = BuildStep(
            pass,
            () => manual,
            StandIn.For<IPathfinder>(),
            StandIn.For<IVNavmeshIpc>(),
            TimeSpan.FromMilliseconds(120));

        Task<StepResult> execution = step.ExecuteAsync(Context());
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        manual = true;
        await Task.Delay(30);
        manual = false;
        await Task.Delay(50);
        manual = true;
        await Task.Delay(30);
        Assert.Equal(1, passes);

        long releasedAt = Environment.TickCount64;
        manual = false;
        StepResult result = await execution.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(result.IsSuccess);
        Assert.True(Environment.TickCount64 - releasedAt >= 100);
        Assert.Equal(2, passes);
    }

    [Fact]
    public async Task OuterCancellationDuringYieldCancelsWithoutAnotherPass()
    {
        bool manual = false;
        int passes = 0;
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource outer = new();
        IChain pass = Pass(token =>
        {
            Interlocked.Increment(ref passes);
            firstStarted.TrySetResult();
            return CanceledOnToken(token);
        });
        ManualYieldPathfindStep step = BuildStep(
            pass,
            () => manual,
            StandIn.For<IPathfinder>(),
            StandIn.For<IVNavmeshIpc>(),
            TimeSpan.FromSeconds(5));

        Task<StepResult> execution = step.ExecuteAsync(
            new ChainContext("manual-yield-test", EmptyProvider.Instance, outer.Token));
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        manual = true;
        await Task.Delay(30);
        Assert.Equal(1, passes);

        outer.Cancel();
        StepResult result = await execution.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(result.IsCanceled);
        Assert.Equal(1, passes);
    }

    [Fact]
    public async Task PathfindFailurePropagatesWithoutRepath()
    {
        int passes = 0;
        IChain pass = Pass(_ =>
        {
            passes++;
            return Task.FromResult(ChainResult.Failure("unreachable"));
        });
        ManualYieldPathfindStep step = BuildStep(
            pass,
            () => false,
            StandIn.For<IPathfinder>(),
            StandIn.For<IVNavmeshIpc>(),
            ResumeDelay);

        StepResult result = await step.ExecuteAsync(Context());

        Assert.False(result.IsSuccess);
        Assert.Equal("unreachable", result.ErrorMessage);
        Assert.Equal(1, passes);
    }

    [Fact]
    public async Task InputHeldBeforeStartingDoesNotLaunchPathfinderUntilReleased()
    {
        bool manual = true;
        int passes = 0;
        IChain pass = Pass(_ =>
        {
            passes++;
            return Task.FromResult(ChainResult.Success());
        });
        ManualYieldPathfindStep step = BuildStep(
            pass,
            () => manual,
            StandIn.For<IPathfinder>(),
            StandIn.For<IVNavmeshIpc>(),
            TimeSpan.FromMilliseconds(80));

        Task<StepResult> execution = step.ExecuteAsync(Context());
        await Task.Delay(40);
        Assert.Equal(0, passes);
        Assert.False(execution.IsCompleted);

        manual = false;
        StepResult result = await execution.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, passes);
    }

    [Fact]
    public void DefaultSettingsAndStickDeadzoneAreSane()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(200), ManualYieldPathfindStep.DefaultResumeDelay);
        Assert.True(new AutomatorConfig().PausePathfindingOnManualMovement);
        Assert.False(ManualMovementDetector.IsLeftStickTilted(new Vector2(15f, 0f)));
        Assert.True(ManualMovementDetector.IsLeftStickTilted(new Vector2(16f, 0f)));
        Assert.True(ManualMovementDetector.IsLeftStickTilted(new Vector2(0f, -20f)));
    }

    [Fact]
    public async Task WorksWithRealPathfindChainAcrossYieldAndRestart()
    {
        Vector3 destination = new(50f, 0f, 0f);
        Vector3 playerPos = Vector3.Zero;
        bool running = false;
        bool manual = false;
        int startCalls = 0;
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        TestServiceProvider services = new();
        IChainFactory factory = StandIn.For<IChainFactory>(f => f.Answers("Create", args =>
            new Chain((string)args[0]!, services)));
        IObjectTable objects = StandIn.For<IObjectTable>(o => o.Answers("LocalPlayer",
            StandIn.For<Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter>(p => p.Answers("Position", _ => playerPos))));
        IVNavmeshIpc vnav = StandIn.For<IVNavmeshIpc>(v => v
            .Answers("IsNavmeshReady", _ => true)
            .Answers("IsRunning", _ => running)
            .Answers("IsPathfinding", _ => false)
            .Answers("ListWaypoints", _ => new List<Vector3>())
            .Answers("Stop", _ =>
            {
                running = false;
                return null;
            }));
        IPathfinder pathfinder = StandIn.For<IPathfinder>(p => p
            .Answers("GetState", _ => running ? PathfindingState.Moving : PathfindingState.Idle)
            .Answers("Stop", _ =>
            {
                running = false;
                return null;
            })
            .Answers("PathfindAndMoveTo", args =>
            {
                PathfinderConfig config = (PathfinderConfig)args[0]!;
                startCalls++;
                if (startCalls == 1)
                {
                    running = true;
                    firstStarted.TrySetResult();
                }
                else
                {
                    playerPos = config.To();
                }

                return true;
            }));
        PathfindToChain recipe = new(factory, pathfinder, vnav, objects, new QuietLog<PathfindToChain>());
        IChain pass = recipe.Build(new PathfinderConfig(destination) { DistanceThreshold = 2f });
        ManualYieldPathfindStep step = BuildStep(pass, () => manual, pathfinder, vnav, TimeSpan.FromMilliseconds(60));

        Task<StepResult> execution = step.ExecuteAsync(new ChainContext("integration", services));
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        manual = true;
        await Task.Delay(40);
        Assert.True(startCalls >= 1);
        Assert.False(running);
        playerPos = new Vector3(15f, 0f, 0f);

        manual = false;
        StepResult result = await execution.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, startCalls);
    }

    private static ManualYieldPathfindStep BuildStep(
        IChain pass,
        Func<bool> manual,
        IPathfinder pathfinder,
        IVNavmeshIpc vnav,
        TimeSpan resumeDelay) =>
        new(pass,
            StandIn.For<IManualMovementDetector>(m => m.Answers("IsManualMovementActive", _ => manual())),
            pathfinder,
            vnav,
            new InlineMainThread(),
            new QuietLog<ManualYieldPathfindTests>(),
            resumeDelay,
            PollInterval);

    private static IChain Pass(Func<CancellationToken, Task<ChainResult>> run) =>
        StandIn.For<IChain>(c => c.Answers("ExecuteAsync", args => run((CancellationToken)args[0]!)));

    private static Task<ChainResult> CanceledOnToken(CancellationToken token) =>
        Task.Delay(Timeout.Infinite, token).ContinueWith(
            _ => ChainResult.Canceled(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private static (IPathfinder, Counter) CreatePathfinder()
    {
        Counter counter = new();
        IPathfinder pathfinder = StandIn.For<IPathfinder>(p => p.Answers("Stop", _ =>
        {
            counter.Value++;
            return null;
        }));
        return (pathfinder, counter);
    }

    private static (IVNavmeshIpc, Counter) CreateVnav()
    {
        Counter counter = new();
        IVNavmeshIpc vnav = StandIn.For<IVNavmeshIpc>(v => v.Answers("Stop", _ =>
        {
            counter.Value++;
            return null;
        }));
        return (vnav, counter);
    }

    private static ChainContext Context() =>
        new("manual-yield-test", EmptyProvider.Instance);

    private sealed class Counter
    {
        public int Value;
    }

    private sealed class EmptyProvider : IServiceProvider
    {
        public static readonly EmptyProvider Instance = new();
        public object? GetService(Type serviceType) => null;
    }

    private sealed class TestServiceProvider : IServiceProvider
    {
        private readonly InlineMainThread main = new();
        private readonly LogChainMiddleware chainLog = new(new QuietLog<LogChainMiddleware>());
        private readonly LogStepMiddleware stepLog = new(new QuietLog<LogStepMiddleware>());
        private readonly RunOnMainThreadMiddleware runOnMain;

        public TestServiceProvider()
        {
            runOnMain = new RunOnMainThreadMiddleware(main);
        }

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IMainThread) ? main
            : serviceType == typeof(LogChainMiddleware) ? chainLog
            : serviceType == typeof(LogStepMiddleware) ? stepLog
            : serviceType == typeof(RunOnMainThreadMiddleware) ? runOnMain
            : null;
    }

    private sealed class InlineMainThread : IMainThread
    {
        public bool IsMainThread => true;
        public Task SwitchAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<T> InvokeAsync<T>(Func<Task<T>> func, CancellationToken ct = default) => func();
        public Task InvokeAsync(Func<Task> func, CancellationToken ct = default) => func();
        public void Post(Action action) => action();
    }
}
