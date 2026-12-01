using Microsoft.EntityFrameworkCore;
using RpdFos.Core.Data;
using Xunit;

namespace RpdFos.Api.Tests;

/// <summary>
/// Охранный тест модели БД (этап 8.1, A3): текущая модель <see cref="AppDbContext"/> с тем же набором
/// расширений, что и в <c>AddCore</c>, совпадает со снимком последней миграции.
/// </summary>
public sealed class ModelSnapshotGuardTests
{
    [Fact]
    public void Ef_model_has_no_pending_changes()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=rpdfos;Username=rpdfos;Password=unused")
            .UseSnakeCaseNamingConvention()
            .UseOpenIddict()
            .Options;

        using var db = new AppDbContext(options);

        Assert.False(db.Database.HasPendingModelChanges());
    }
}
