using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SecretSanta.Domain.Data;

namespace SecretSanta.Migrations;

[DbContext(typeof(SqliteDbContext))]
[Migration("20261217000100_BotDirectory")]
public class BotDirectory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE telegram_users (
            Id INTEGER PRIMARY KEY, Username TEXT, DisplayName TEXT NOT NULL,
            FirstSeen TEXT NOT NULL, LastSeen TEXT NOT NULL,
            FailedAt TEXT, Failure TEXT, Subscribed INTEGER NOT NULL DEFAULT 1
        );
        CREATE TABLE admin_binding (
            Slot INTEGER PRIMARY KEY CHECK(Slot = 1), TelegramId INTEGER NOT NULL
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE telegram_users; DROP TABLE admin_binding;");
}
