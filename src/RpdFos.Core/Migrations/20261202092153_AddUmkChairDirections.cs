using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RpdFos.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddUmkChairDirections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_users_study_directions_direction_id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_users_direction_id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_users_signatory_role_direction_id",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_direction_scope",
                table: "users");

            migrationBuilder.CreateTable(
                name: "employee_umk_chair_directions",
                columns: table => new
                {
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    direction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_employee_umk_chair_directions", x => new { x.employee_id, x.direction_id });
                    table.ForeignKey(
                        name: "fk_employee_umk_chair_directions_study_directions_direction_id",
                        column: x => x.direction_id,
                        principalTable: "study_directions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_employee_umk_chair_directions_users_employee_id",
                        column: x => x.employee_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_employee_umk_chair_directions_direction_id",
                table: "employee_umk_chair_directions",
                column: "direction_id",
                unique: true,
                filter: "is_active");

            migrationBuilder.Sql("""
                INSERT INTO employee_umk_chair_directions (employee_id, direction_id, is_active)
                SELECT id, direction_id, is_active
                FROM users
                WHERE signatory_role = 'umk_chair' AND direction_id IS NOT NULL;
                """);

            migrationBuilder.DropColumn(
                name: "direction_id",
                table: "users");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Старая схема не вмещает несколько направлений. Остановить откат до изменения данных.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM employee_umk_chair_directions GROUP BY employee_id HAVING count(*) > 1) THEN
                        RAISE EXCEPTION 'Откат невозможен: есть председатели УМК с несколькими направлениями.';
                    END IF;
                END $$;
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "direction_id",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE users AS u SET direction_id = link.direction_id
                FROM employee_umk_chair_directions AS link
                WHERE u.id = link.employee_id;
                """);

            migrationBuilder.DropTable(
                name: "employee_umk_chair_directions");

            migrationBuilder.CreateIndex(
                name: "ix_users_direction_id",
                table: "users",
                column: "direction_id");

            migrationBuilder.CreateIndex(
                name: "ix_users_signatory_role_direction_id",
                table: "users",
                columns: new[] { "signatory_role", "direction_id" },
                unique: true,
                filter: "signatory_role = 'umk_chair' AND direction_id IS NOT NULL AND is_active");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_direction_scope",
                table: "users",
                sql: "direction_id IS NULL OR (signatory_role IS NOT NULL AND signatory_role = 'umk_chair')");

            migrationBuilder.AddForeignKey(
                name: "fk_users_study_directions_direction_id",
                table: "users",
                column: "direction_id",
                principalTable: "study_directions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
