using Microsoft.EntityFrameworkCore;
using RpdFos.Core.Data;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Documents;
using RpdFos.Core.Import;
using RpdFos.Core.Printing;

namespace RpdFos.Core.Jobs;

/// <summary>
/// Восстановление после прерывания хоста: задачи печати и импорта, оставшиеся в статусе <c>running</c> и не
/// ожидающие запуска в очереди, переводятся в <c>failed</c> с причиной <see cref="GenerationJob.InterruptedMessage"/>,
/// чтобы не висеть вечно (этап 8.1, B1). Без зависимости от Hangfire: список ожидающих передаёт хост.
/// </summary>
public sealed class InterruptedJobsRecovery(AppDbContext db, DocumentNotifications notifications, TimeProvider clock)
{
    public async Task<int> RecoverAsync(
        IReadOnlySet<Guid>? queuedParserRuns = null,
        IReadOnlySet<Guid>? queuedDirectoryImports = null,
        CancellationToken ct = default)
    {
        // В тестах и до первой миграции схема приложения может быть ещё не создана на момент старта хоста.
        var ready = await db.Database
            .SqlQueryRaw<bool>(
                "SELECT (to_regclass('generation_tasks') IS NOT NULL AND to_regclass('parser_runs') IS NOT NULL AND to_regclass('directory_imports') IS NOT NULL) AS \"Value\"")
            .SingleAsync(ct);
        if (!ready) return 0;

        var now = clock.GetUtcNow();
        var recovered = 0;

        var tasks = await db.GenerationTasks.Where(t => t.Status == GenerationStatuses.Running).ToListAsync(ct);
        foreach (var task in tasks)
        {
            task.Status = GenerationStatuses.Failed;
            task.ErrorMessage = GenerationJob.InterruptedMessage;
            task.CompletedAt = now;
            await notifications.PrintFinishedAsync(task, now, ct);
            recovered++;
        }

        var runs = (await db.ParserRuns.Where(r => r.Status == ParserRunStatuses.Running).ToListAsync(ct))
            .Where(r => queuedParserRuns is null || !queuedParserRuns.Contains(r.Id))
            .ToList();
        var dirImports = (await db.DirectoryImports.Where(r => r.Status == ParserRunStatuses.Running).ToListAsync(ct))
            .Where(r => queuedDirectoryImports is null || !queuedDirectoryImports.Contains(r.Id))
            .ToList();

        if (runs.Count > 0 || dirImports.Count > 0)
        {
            var fileIds = runs.Select(r => r.PlanFileId).Concat(dirImports.Select(d => d.FileId)).Distinct().ToList();
            var names = await db.UploadedFiles.AsNoTracking()
                .Where(f => fileIds.Contains(f.Id))
                .ToDictionaryAsync(f => f.Id, f => f.OriginalName, ct);

            foreach (var run in runs)
            {
                var log = ImportIssue.Deserialize(run.ErrorsLog).ToList();
                log.Add(new ImportIssue(ImportIssue.Error, names.GetValueOrDefault(run.PlanFileId, ""), null, null,
                    GenerationJob.InterruptedMessage));
                run.Status = ParserRunStatuses.Failed;
                run.ErrorsLog = ImportIssue.Serialize(log);
                run.CompletedAt = now;
                recovered++;
            }

            foreach (var import in dirImports)
            {
                var log = ImportIssue.Deserialize(import.ErrorsLog).ToList();
                log.Add(new ImportIssue(ImportIssue.Error, names.GetValueOrDefault(import.FileId, ""), null, null,
                    GenerationJob.InterruptedMessage));
                import.Status = ParserRunStatuses.Failed;
                import.ErrorsLog = ImportIssue.Serialize(log);
                import.CompletedAt = now;
                recovered++;
            }
        }

        if (recovered > 0) await db.SaveChangesAsync(ct);
        return recovered;
    }
}
