using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SecretSanta.Domain.Data;

namespace SecretSanta.Migrations;

[DbContext(typeof(SqliteDbContext))]
[Migration("20261217000800_BotWriteAccess")]
public class BotWriteAccess : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE telegram_users ADD COLUMN WriteAccessGrantedAt TEXT;");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE telegram_users DROP COLUMN WriteAccessGrantedAt;");
}
