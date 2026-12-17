using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SecretSanta.Domain.Data;

namespace SecretSanta.Migrations;

[DbContext(typeof(SqliteDbContext))]
[Migration("20261217000500_MatchLinkStatus")]
public class MatchLinkStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE match_link_status (
            EventUid TEXT NOT NULL,
            Login TEXT NOT NULL,
            TargetId INTEGER,
            AttemptedAt TEXT,
            Failure TEXT,
            ViewedAt TEXT,
            PRIMARY KEY (EventUid, Login),
            FOREIGN KEY (EventUid, Login)
                REFERENCES santa_event_membership(event_uid, telegram_login) ON DELETE CASCADE
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE match_link_status;");
}
