using Hangfire;
using RpdFos.Core.Import;
using RpdFos.Core.Jobs;

namespace RpdFos.Api.Infrastructure;

/// <summary>
/// При запуске хоста переводит в «ошибка» задачи печати и импорта, прерванные прошлой остановкой или сбоем сервера.
/// Регистрируется до <c>AddHangfireServer</c>, поэтому выполняется до начала обработки очередей: в очереди
/// <see cref="JobQueues.Parsing"/> в этот момент лежат только ещё не начатые импорты — они не трогаются.
/// </summary>
public sealed class InterruptedJobsHostedService(
    IServiceScopeFactory scopes, JobStorage storage, ILogger<InterruptedJobsHostedService> log) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var (queuedParserRuns, queuedDirectoryImports) = QueuedParsingIds();
        await using var scope = scopes.CreateAsyncScope();
        var recovery = scope.ServiceProvider.GetRequiredService<InterruptedJobsRecovery>();
        var count = await recovery.RecoverAsync(queuedParserRuns, queuedDirectoryImports, cancellationToken);
        if (count > 0)
            log.LogWarning("Восстановление после перезапуска: закрыто с ошибкой прерванных фоновых задач: {Count}", count);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private (HashSet<Guid> ParserRuns, HashSet<Guid> DirectoryImports) QueuedParsingIds()
    {
        var parserRuns = new HashSet<Guid>();
        var directoryImports = new HashSet<Guid>();
        var monitoring = storage.GetMonitoringApi();

        // По 1000 записей за проход: в очереди parsing обычно единицы, но цикл безопасен при любом размере очереди.
        for (var from = 0; ; from += 1000)
        {
            var batch = monitoring.EnqueuedJobs(JobQueues.Parsing, from, 1000);
            foreach (var entry in batch)
            {
                var job = entry.Value?.Job;
                if (job is null || job.Args.Count == 0 || job.Args[0] is not Guid id) continue;
                if (job.Type == typeof(ImportJob)) parserRuns.Add(id);
                else if (job.Type == typeof(DirectoryImportJob)) directoryImports.Add(id);
            }
            if (batch.Count < 1000) break;
        }
        return (parserRuns, directoryImports);
    }
}
