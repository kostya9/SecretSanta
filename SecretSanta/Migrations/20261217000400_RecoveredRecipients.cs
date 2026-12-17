using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SecretSanta.Domain.Data;

namespace SecretSanta.Migrations;

[DbContext(typeof(SqliteDbContext))]
[Migration("20261217000400_RecoveredRecipients")]
public class RecoveredRecipients : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE roster_lookups ADD COLUMN Deactivated INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE roster_lookups ADD COLUMN FailedAt TEXT;
        ALTER TABLE roster_lookups ADD COLUMN Failure TEXT;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE roster_lookups DROP COLUMN Deactivated;
        ALTER TABLE roster_lookups DROP COLUMN FailedAt;
        ALTER TABLE roster_lookups DROP COLUMN Failure;
        """);
}
