using System.Net;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RpdFos.Api.Infrastructure;
using RpdFos.Core.Data;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Documents;
using RpdFos.Core.Import;
using RpdFos.Core.Jobs;
using RpdFos.Core.Printing;
using Xunit;

namespace RpdFos.Api.Tests.Integration;

/// <summary>Фоновые задачи Hangfire: очередь разбора выполняет импорт, панель — только администратору.</summary>
[Collection(DatabaseCollection.Name)]
public class JobsTests(DatabaseFixture app)
{
    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData(AppRoles.Teacher, HttpStatusCode.Forbidden)]
    [InlineData(AppRoles.Methodist, HttpStatusCode.Forbidden)]
    [InlineData(AppRoles.Admin, HttpStatusCode.OK)]
    public async Task Dashboard_is_for_admin_only(string? role, HttpStatusCode expected)
    {
        var response = await app.CreateClientFor(role).GetAsync("/hangfire");

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Access_denied_page_explains_refusal()
    {
        // Сюда cookie входа отправляет не администратора с панели задач.
        var response = await app.CreateClientFor(AppRoles.Teacher).GetAsync("/Account/AccessDenied?ReturnUrl=%2Fhangfire");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("Нет доступа", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Parsing_queue_runs_import_job()
    {
        Guid runId = default;
        await app.WithDbAsync(async db =>
        {
            var methodist = await ImportFiles.AddMethodistAsync(db);
            runId = (await ImportFiles.AddRunAsync(db, methodist.Id, ImportFiles.Read())).Run.Id;
        });

        var jobId = app.Services.GetRequiredService<IBackgroundJobClient>()
            .Enqueue<ImportJob>(JobQueues.Parsing, job => job.RunAsync(runId, CancellationToken.None));

        var run = await WaitForCompletionAsync(runId);
        var monitoring = app.Services.GetRequiredService<JobStorage>().GetMonitoringApi();
        var details = monitoring.JobDetails(jobId);
        var history = details?.History
            .Select(h => $"{h.StateName}: {h.Reason} {string.Join("; ", h.Data.Select(d => $"{d.Key}={d.Value}"))}");
        Assert.True(run.Status != ParserRunStatuses.Running,
            "Задача не выполнена: " + string.Join(" | ", history ?? []) +
            $" || job.Queue={details?.Job?.Queue}" +
            " || queues: " + string.Join(", ", monitoring.Queues().Select(q => $"{q.Name}={q.Length}")) +
            " || servers: " + string.Join(", ", monitoring.Servers().Select(s => $"{s.Name} [{string.Join("/", s.Queues)}] hb={s.Heartbeat:O}")));
        Assert.Equal(ParserRunStatuses.Partial, run.Status);
        Assert.Equal(46, run.ExtractedDisciplinesCount);
        Assert.NotNull(run.CreatedCurriculumPlanId);
    }

    [Fact]
    public async Task Host_startup_recovery_fails_interrupted_jobs_and_keeps_queued_imports()
    {
        var (client, author) = await DocumentData.UserAsync(app);
        var created = await DocumentData.CreateAsync(app, client, (await DocumentData.PublishedTemplateAsync(app)).Id, "Б1.О.10");

        Guid taskId = default, interruptedRunId = default, queuedRunId = default, dirImportId = default, queuedDirImportId = default;
        await app.WithDbAsync(async db =>
        {
            var files = ImportFiles.Read();
            var interruptedRun = (await ImportFiles.AddRunAsync(db, author.Id, files)).Run;
            interruptedRunId = interruptedRun.Id;
            var queuedRun = (await ImportFiles.AddRunAsync(db, author.Id, files)).Run;
            queuedRunId = queuedRun.Id;

            var posFile = new UploadedFile
            {
                UploadedBy = author.Id, FileType = UploadedFileTypes.Employees, OriginalName = "positions.xlsx",
                Content = [1, 2, 3], MimeType = ImportFiles.Xlsx, SizeBytes = 3, Checksum = "01", UploadedAt = DateTimeOffset.UtcNow
            };
            db.UploadedFiles.Add(posFile);
            var dirInterrupted = new DirectoryImport { StartedBy = author.Id, FileId = posFile.Id, StartedAt = DateTimeOffset.UtcNow };
            var dirQueued = new DirectoryImport { StartedBy = author.Id, FileId = posFile.Id, StartedAt = DateTimeOffset.UtcNow };
            db.DirectoryImports.AddRange(dirInterrupted, dirQueued);
            dirImportId = dirInterrupted.Id;
            queuedDirImportId = dirQueued.Id;

            var task = new GenerationTask
            {
                DocumentId = created.Document.Id, Format = GenerationFormats.Pdf, Status = GenerationStatuses.Running,
                RequestedBy = author.Id, CreatedAt = DateTimeOffset.UtcNow
            };
            db.GenerationTasks.Add(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        });

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var recovery = scope.ServiceProvider.GetRequiredService<InterruptedJobsRecovery>();
            var count = await recovery.RecoverAsync(
                queuedParserRuns: new HashSet<Guid> { queuedRunId },
                queuedDirectoryImports: new HashSet<Guid> { queuedDirImportId });
            Assert.True(count >= 3);
        }

        // Ожидающие в очереди задачи остались в running; после перевода их в succeeded проверяем IHostedService хоста.
        await app.WithDbAsync(async db =>
        {
            Assert.Equal(ParserRunStatuses.Running, (await db.ParserRuns.AsNoTracking().SingleAsync(r => r.Id == queuedRunId)).Status);
            Assert.Equal(ParserRunStatuses.Running, (await db.DirectoryImports.AsNoTracking().SingleAsync(r => r.Id == queuedDirImportId)).Status);
            await db.ParserRuns.Where(r => r.Id == queuedRunId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ParserRunStatuses.Succeeded));
            await db.DirectoryImports.Where(r => r.Id == queuedDirImportId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ParserRunStatuses.Succeeded));
        });
        var hosted = app.Services.GetServices<IHostedService>().OfType<InterruptedJobsHostedService>().Single();
        await hosted.StartAsync(CancellationToken.None);

        await app.WithDbAsync(async db =>
        {
            var task = await db.GenerationTasks.AsNoTracking().SingleAsync(t => t.Id == taskId);
            Assert.Equal(GenerationStatuses.Failed, task.Status);
            Assert.Equal(GenerationJob.InterruptedMessage, task.ErrorMessage);
            Assert.NotNull(task.CompletedAt);

            var notice = await db.Notifications.AsNoTracking()
                .SingleAsync(n => n.DocumentId == created.Document.Id && n.EventType == NotificationEvents.PrintFailed);
            Assert.Contains(GenerationJob.InterruptedMessage, notice.Payload);

            var run = await db.ParserRuns.AsNoTracking().SingleAsync(r => r.Id == interruptedRunId);
            Assert.Equal(ParserRunStatuses.Failed, run.Status);
            Assert.Contains(GenerationJob.InterruptedMessage, run.ErrorsLog);

            var dir = await db.DirectoryImports.AsNoTracking().SingleAsync(r => r.Id == dirImportId);
            Assert.Equal(ParserRunStatuses.Failed, dir.Status);
            Assert.Contains(GenerationJob.InterruptedMessage, dir.ErrorsLog);
        });
    }

    [Fact]
    public async Task Cancelled_and_failing_jobs_transition_to_failed_instead_of_staying_running()
    {
        var (client, author) = await DocumentData.UserAsync(app);
        var created = await DocumentData.CreateAsync(app, client, (await DocumentData.PublishedTemplateAsync(app)).Id, "Б1.О.11");

        Guid taskId = default, importId = default, dirFailId = default, dirCancelId = default;
        await app.WithDbAsync(async db =>
        {
            var badImportFiles = ImportFiles.All.Select(f => (f.Name, new byte[] { 1, 2, 3 })).ToList();
            importId = (await ImportFiles.AddRunAsync(db, author.Id, badImportFiles)).Run.Id;

            var badPositions = new UploadedFile
            {
                UploadedBy = author.Id, FileType = UploadedFileTypes.Employees, OriginalName = "broken.xlsx",
                Content = [1, 2, 3], MimeType = ImportFiles.Xlsx, SizeBytes = 3, Checksum = "02", UploadedAt = DateTimeOffset.UtcNow
            };
            db.UploadedFiles.Add(badPositions);
            var dirFail = new DirectoryImport { StartedBy = author.Id, FileId = badPositions.Id, StartedAt = DateTimeOffset.UtcNow };
            var dirCancel = new DirectoryImport { StartedBy = author.Id, FileId = badPositions.Id, StartedAt = DateTimeOffset.UtcNow };
            db.DirectoryImports.AddRange(dirFail, dirCancel);
            dirFailId = dirFail.Id;
            dirCancelId = dirCancel.Id;

            var task = new GenerationTask
            {
                DocumentId = created.Document.Id, Format = GenerationFormats.Pdf, Status = GenerationStatuses.Queued,
                RequestedBy = author.Id, CreatedAt = DateTimeOffset.UtcNow
            };
            db.GenerationTasks.Add(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        });

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            // Ошибка разбора в DirectoryImportJob и ImportJob до транзакции: статус не застревает в running.
            await sp.GetRequiredService<DirectoryImportJob>().RunAsync(dirFailId, CancellationToken.None);
            await sp.GetRequiredService<ImportJob>().RunAsync(importId, CancellationToken.None);

            // Отмена токена при остановке хоста для DirectoryImportJob и GenerationJob.
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await sp.GetRequiredService<DirectoryImportJob>().RunAsync(dirCancelId, cancelled.Token);

            FakePdfConverter.HangNext = true;
            using var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await sp.GetRequiredService<GenerationJob>().RunAsync(taskId, stopCts.Token);
        }

        await app.WithDbAsync(async db =>
        {
            var dirFail = await db.DirectoryImports.AsNoTracking().SingleAsync(r => r.Id == dirFailId);
            Assert.Equal(ParserRunStatuses.Failed, dirFail.Status);
            Assert.NotNull(dirFail.CompletedAt);

            var import = await db.ParserRuns.AsNoTracking().SingleAsync(r => r.Id == importId);
            Assert.Equal(ParserRunStatuses.Failed, import.Status);
            Assert.NotNull(import.CompletedAt);

            var dirCancel = await db.DirectoryImports.AsNoTracking().SingleAsync(r => r.Id == dirCancelId);
            Assert.Equal(ParserRunStatuses.Failed, dirCancel.Status);
            Assert.Contains(GenerationJob.InterruptedMessage, dirCancel.ErrorsLog);

            var task = await db.GenerationTasks.AsNoTracking().SingleAsync(t => t.Id == taskId);
            Assert.Equal(GenerationStatuses.Failed, task.Status);
            Assert.Equal(GenerationJob.InterruptedMessage, task.ErrorMessage);
        });
    }

    private async Task<ParserRun> WaitForCompletionAsync(Guid runId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            ParserRun? run = null;
            await app.WithDbAsync(async db => run = await db.ParserRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
            if (run!.Status != ParserRunStatuses.Running || DateTime.UtcNow > deadline) return run;
            await Task.Delay(500);
        }
    }
}
