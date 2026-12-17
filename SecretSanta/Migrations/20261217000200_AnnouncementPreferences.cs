using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SecretSanta.Domain.Data;

namespace SecretSanta.Migrations;

[DbContext(typeof(SqliteDbContext))]
[Migration("20261217000200_AnnouncementPreferences")]
public class AnnouncementPreferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE telegram_users ADD COLUMN Deactivated INTEGER NOT NULL DEFAULT 0;");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE telegram_users DROP COLUMN Deactivated;");
}
