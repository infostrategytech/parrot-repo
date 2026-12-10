using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Parrot.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkTaskQuestions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WorkTaskQuestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "text", nullable: false),
                    TaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    AskedById = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AskedByName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    AskedOfId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AskedOfName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    AskedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Answer = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    AnsweredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClosedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClosedById = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    AskRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkTaskQuestions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkTaskQuestions_WorkTasks_TaskId",
                        column: x => x.TaskId,
                        principalTable: "WorkTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkTaskQuestions_OneOpen",
                table: "WorkTaskQuestions",
                columns: new[] { "TaskId", "AskedById", "AskedOfId" },
                unique: true,
                filter: "\"ClosedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkTaskQuestions_WorkspaceId_AskedById_ClosedAt",
                table: "WorkTaskQuestions",
                columns: new[] { "WorkspaceId", "AskedById", "ClosedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkTaskQuestions_WorkspaceId_AskedOfId_ClosedAt",
                table: "WorkTaskQuestions",
                columns: new[] { "WorkspaceId", "AskedOfId", "ClosedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkTaskQuestions_WorkspaceId_AskRequestId",
                table: "WorkTaskQuestions",
                columns: new[] { "WorkspaceId", "AskRequestId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WorkTaskQuestions");
        }
    }
}
