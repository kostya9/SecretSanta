using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SecretSanta.Domain.Data;

namespace SecretSanta.Migrations;

[DbContext(typeof(SqliteDbContext))]
[Migration("20261217000300_RosterLookups")]
public class RosterLookups : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE roster_lookups (
            Username TEXT PRIMARY KEY COLLATE NOCASE,
            TelegramId INTEGER NOT NULL,
            ChatVisible INTEGER NOT NULL,
            CheckedAt TEXT NOT NULL
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE roster_lookups;");
}
