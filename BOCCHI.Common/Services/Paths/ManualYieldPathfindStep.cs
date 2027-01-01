using Ocelot.Chain;
using Ocelot.Chain.Thread;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.Logger;
using Ocelot.Services.Pathfinding;

namespace BOCCHI.Common.Services.Paths;

public sealed class ManualYieldPathfindStep(
    IChain passChain,
    IManualMovementDetector manualMovement,
    IPathfinder pathfinder,
    IVNavmeshIpc vnav,
    IMainThread mainThread,
    ILogger logger,
    TimeSpan? resumeDelay = null,
    TimeSpan? pollInterval = null
) : IStep
{
    public static readonly TimeSpan DefaultResumeDelay = TimeSpan.FromMilliseconds(200);

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(25);

    private readonly TimeSpan resumeDelay = resumeDelay ?? DefaultResumeDelay;

    private readonly TimeSpan poll = pollInterval is { } interval && interval > TimeSpan.Zero
        ? interval
        : DefaultPollInterval;

    public override string ToString() => "Manual-yield pathfind";

    public async Task<StepResult> ExecuteAsync(IChainContext context)
    {
        CancellationToken token = context.CancellationToken;

        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();

                if (await IsManualMovementActive(token).ConfigureAwait(false))
                {
                    logger.Debug("Manual movement already active — holding pathfind until released");
                    await StopMovement(token).ConfigureAwait(false);
                    await WaitForRelease(token).ConfigureAwait(false);
                    continue;
                }

                using CancellationTokenSource passCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                Task<ChainResult> passTask = passChain.ExecuteAsync(passCancellation.Token);
                bool yieldedForManual = false;

                while (!passTask.IsCompleted)
                {
                    if (await IsManualMovementActive(token).ConfigureAwait(false))
                    {
                        if (passTask.IsCompleted)
                        {
                            break;
                        }

                        yieldedForManual = true;
                        passCancellation.Cancel();
                        await StopMovement(CancellationToken.None).ConfigureAwait(false);
                        logger.Debug("Manual movement took over — pausing pathfind leg until release");
                        break;
                    }

                    await Task.Delay(poll, token).ConfigureAwait(false);
                }

                if (!yieldedForManual)
                {
                    ChainResult result = await passTask.ConfigureAwait(false);
                    if (token.IsCancellationRequested || result.IsCanceled)
                    {
                        await StopMovement(CancellationToken.None).ConfigureAwait(false);
                        return StepResult.Canceled();
                    }

                    return result.IsSuccess
                        ? StepResult.Success()
                        : StepResult.Failure(result.ErrorMessage ?? "Pathfind failed");
                }

                try
                {
                    await passTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }

                await WaitForRelease(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            await StopMovement(CancellationToken.None).ConfigureAwait(false);
            return StepResult.Canceled();
        }
    }

    private async Task WaitForRelease(CancellationToken token)
    {
        DateTime lastInputAt = DateTime.UtcNow;
        while (true)
        {
            token.ThrowIfCancellationRequested();

            if (await IsManualMovementActive(token).ConfigureAwait(false))
            {
                lastInputAt = DateTime.UtcNow;
            }
            else if (DateTime.UtcNow - lastInputAt >= resumeDelay)
            {
                return;
            }

            await StopLateMovement(token).ConfigureAwait(false);
            await Task.Delay(poll, token).ConfigureAwait(false);
        }
    }

    private Task<bool> IsManualMovementActive(CancellationToken token) =>
        mainThread.InvokeAsync(() => Task.FromResult(manualMovement.IsManualMovementActive()), token);

    private Task StopMovement(CancellationToken token) =>
        mainThread.InvokeAsync(() =>
        {
            pathfinder.Stop();
            vnav.Stop();
            return Task.CompletedTask;
        }, token);

    private Task StopLateMovement(CancellationToken token) =>
        mainThread.InvokeAsync(() =>
        {
            if (vnav.IsRunning())
            {
                pathfinder.Stop();
                vnav.Stop();
            }

            return Task.CompletedTask;
        }, token);
}
