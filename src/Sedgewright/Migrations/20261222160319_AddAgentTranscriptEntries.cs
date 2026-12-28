using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sedgewright.Migrations;

/// <inheritdoc />
public partial class _20261222160319_AddAgentTranscriptEntries : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AgentTranscriptEntries",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                AgentSessionRecordId = table.Column<int>(type: "INTEGER", nullable: false),
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                SequenceNumber = table.Column<long>(type: "INTEGER", nullable: false),
                EntryKind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                TimestampUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                IsUser = table.Column<bool>(type: "INTEGER", nullable: true),
                Content = table.Column<string>(type: "TEXT", nullable: true),
                AuthorLabel = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                IsError = table.Column<bool>(type: "INTEGER", nullable: false),
                ErrorDetails = table.Column<string>(type: "TEXT", nullable: true),
                ActivityJson = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgentTranscriptEntries", x => x.Id);
                table.ForeignKey(
                    name: "FK_AgentTranscriptEntries_AgentSessions_AgentSessionRecordId",
                    column: x => x.AgentSessionRecordId,
                    principalTable: "AgentSessions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AgentTranscriptEntries_AgentSessionRecordId_Id",
            table: "AgentTranscriptEntries",
            columns: new[] { "AgentSessionRecordId", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_AgentTranscriptEntries_AgentSessionRecordId_RunId_SequenceNumber",
            table: "AgentTranscriptEntries",
            columns: new[] { "AgentSessionRecordId", "RunId", "SequenceNumber" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AgentTranscriptEntries");
    }
}
