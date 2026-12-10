using System.Globalization;
using StateBallot.Staging;

namespace StateBallot.Api;

/// <summary>Where the pipeline's data/ folder is, for the catalog, input files and raw captures.</summary>
public sealed record DataRoot(string Path);

/// <summary>
/// Runs queued jobs through CollectorRunner, one at a time. One at a time is required, not a
/// choice: CollectorRunner redirects the process-wide console to capture a run's log.
/// </summary>
public sealed class JobWorker(StagingDb db, JobStore jobs, DataRoot dataRoot, ILogger<JobWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AfterError = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        var recovered = false;
        // The loop retries every AfterError, so a lasting problem is logged once, not on every retry.
        string? lastError = null;
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                if (!recovered)
                {
                    var interrupted = await jobs.FailInterruptedAsync(stopping);
                    if (interrupted > 0)
                        logger.LogWarning("Marked {Count} job(s) failed that were running when the console last stopped.", interrupted);
                    recovered = true;
                }

                var job = await jobs.ClaimNextAsync(stopping);
                if (lastError is not null)
                {
                    logger.LogInformation("The job queue can be read again.");
                    lastError = null;
                }

                if (job is not null)
                    await RunAsync(job, stopping);
                else
                    await Task.Delay(Idle, stopping);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (ex.Message != lastError)
                    logger.LogError(
                        "The job queue could not be read, retrying every {Seconds}s: {Message} If the Jobs table is missing, check the migration at startup above.",
                        AfterError.TotalSeconds, ex.Message);
                lastError = ex.Message;
                await Task.Delay(AfterError, stopping).ContinueWith(_ => { }, CancellationToken.None);
            }
        }
    }

    private async Task RunAsync(JobStore.JobView job, CancellationToken stopping)
    {
        logger.LogInformation("Job {JobId}: {Kind} for {State} {Year}", job.JobId, job.Kind, job.StateCode, job.Year);
        var request = new RunRequest(job.StateCode, job.Year)
        {
            InputRoot = dataRoot.Path,
            ElectionDate = job.ElectionFilter,
            Normalize = job.Kind == JobStore.Normalize ? job.NormalizeCaptureId?.ToString(CultureInfo.InvariantCulture) : null,
            CaptureOnly = job.Kind == JobStore.Capture,
            MappingGroupId = job.MappingGroupId,
            ElectionIds = job.ElectionIds,
            RequestedBy = job.RequestedBy,
            Source = "web",
            CliArgs = $"console job {job.JobId}",
        };

        try
        {
            var outcome = await new CollectorRunner(db).RunAsync(request, Console.Out, stopping);
            var captureId = int.TryParse(outcome.CaptureId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : (int?)null;
            await jobs.SucceedAsync(job.JobId, captureId, outcome.PassId, CancellationToken.None);
            logger.LogInformation("Job {JobId} succeeded: capture {CaptureId}, pass {PassId}", job.JobId, captureId, outcome.PassId);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Left running on purpose. The next start fails it with the reason.
            throw;
        }
        catch (Exception ex)
        {
            // The full error is on the capture or pass row. The job keeps the message.
            await jobs.FailAsync(job, ex.Message, CancellationToken.None);
            logger.LogWarning("Job {JobId} failed: {Message}", job.JobId, ex.Message);
        }
    }
}
