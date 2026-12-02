using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using RpdFos.Core.Data;
using RpdFos.Core.Documents;
using Xunit;

namespace RpdFos.Api.Tests.Integration;

[Collection(DatabaseCollection.Name)]
public sealed class UmkChairMigrationTests(DatabaseFixture app)
{
    [Fact]
    public async Task Existing_active_and_inactive_chairs_keep_their_direction_after_migration()
    {
        // Отдельная БД внутри тестового контейнера: остальные тесты работают с последней схемой.
        var connectionString = "";
        await app.WithDbAsync(db =>
        {
            connectionString = db.Database.GetConnectionString()!;
            return Task.CompletedTask;
        });
        var connection = new NpgsqlConnectionStringBuilder(connectionString) { Database = $"rpdfos_migration_{Guid.NewGuid():N}" };
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connection.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .UseOpenIddict()
            .Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261125060123_DepartmentEditedManually");
        var direction = await ChairData.AddDirectionAsync(db);
        var (current, previous, unassigned) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, short_name, name_for_document, signatory_role, direction_id, can_login, is_active, created_at, updated_at)
            VALUES ({current}, 'Умков У. М.', 'У. М. Умков', 'umk_chair', {direction.Id}, false, true, now(), now()),
                   ({previous}, 'Прежний П. П.', 'П. П. Прежний', 'umk_chair', {direction.Id}, false, false, now(), now()),
                   ({unassigned}, 'Корнев К. К.', 'К. К. Корнев', 'umk_chair', NULL, false, true, now(), now())
            """);

        await migrator.MigrateAsync();

        var employees = await db.Employees.Include(e => e.UmkChairDirections).ToDictionaryAsync(e => e.Id);
        var currentDirection = Assert.Single(employees[current].UmkChairDirections);
        Assert.Equal((direction.Id, true), (currentDirection.DirectionId, currentDirection.IsActive));
        var previousDirection = Assert.Single(employees[previous].UmkChairDirections);
        Assert.Equal((direction.Id, false), (previousDirection.DirectionId, previousDirection.IsActive));
        Assert.Empty(employees[unassigned].UmkChairDirections);
        var signer = await new SignatoryResolution(db).FindAsync(UmkChairResolver.Rule, direction.DisciplineId);
        Assert.Equal(current, signer?.Id);
    }
}
