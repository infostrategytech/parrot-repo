using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Parrot.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSessionPushTokens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PushToken",
                table: "AuthSessions",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PushTokenUpdatedAt",
                table: "AuthSessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UQ_AuthSessions_PushToken",
                table: "AuthSessions",
                column: "PushToken",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UQ_AuthSessions_PushToken",
                table: "AuthSessions");

            migrationBuilder.DropColumn(
                name: "PushToken",
                table: "AuthSessions");

            migrationBuilder.DropColumn(
                name: "PushTokenUpdatedAt",
                table: "AuthSessions");
        }
    }
}
