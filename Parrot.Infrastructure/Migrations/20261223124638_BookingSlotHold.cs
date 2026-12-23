using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Parrot.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class BookingSlotHold : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BookingHoldMinutes",
                table: "WorkspacePaymentSettings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SlotHeldUntil",
                table: "PaymentOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SlotReleasedAt",
                table: "PaymentOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkspacePaymentSettings_BookingHoldMinutes",
                table: "WorkspacePaymentSettings",
                sql: "\"BookingHoldMinutes\" IS NULL OR (\"BookingHoldMinutes\" BETWEEN 5 AND 120 AND \"BookingHoldMinutes\" <= \"CheckoutMinutes\")");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentOrders_SlotsToRelease",
                table: "PaymentOrders",
                column: "Status",
                filter: "\"SlotHeldUntil\" IS NOT NULL AND \"SlotReleasedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkspacePaymentSettings_BookingHoldMinutes",
                table: "WorkspacePaymentSettings");

            migrationBuilder.DropIndex(
                name: "IX_PaymentOrders_SlotsToRelease",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "BookingHoldMinutes",
                table: "WorkspacePaymentSettings");

            migrationBuilder.DropColumn(
                name: "SlotHeldUntil",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "SlotReleasedAt",
                table: "PaymentOrders");
        }
    }
}
