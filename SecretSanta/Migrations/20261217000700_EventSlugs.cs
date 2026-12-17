using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SecretSanta.Domain.Data;

namespace SecretSanta.Migrations;

[DbContext(typeof(SqliteDbContext))]
[Migration("20261217000700_EventSlugs")]
public class EventSlugs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE santa_event ADD COLUMN share_slug TEXT COLLATE NOCASE;
        CREATE UNIQUE INDEX IX_santa_event_share_slug ON santa_event(share_slug);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP INDEX IX_santa_event_share_slug;
        ALTER TABLE santa_event DROP COLUMN share_slug;
        """);
}
