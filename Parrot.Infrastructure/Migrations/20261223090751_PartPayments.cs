using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Parrot.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PartPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "AgreedTotalMinor",
                table: "PaymentOrders",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AppointmentAt",
                table: "PaymentOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AppointmentId",
                table: "PaymentOrders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Instalment",
                table: "PaymentOrders",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                // Every order made before part payments was paid in one go.
                defaultValue: "Full");

            migrationBuilder.AddColumn<Guid>(
                name: "ParentOrderId",
                table: "PaymentOrders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RestDaysBefore",
                table: "PaymentOrders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RestDueAt",
                table: "PaymentOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RestRequestedAt",
                table: "PaymentOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProductId",
                table: "CalendarEvents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentOrders_AppointmentId",
                table: "PaymentOrders",
                column: "AppointmentId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentOrders_Instalment_RestDueAt",
                table: "PaymentOrders",
                columns: new[] { "Instalment", "RestDueAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentOrders_ParentOrderId",
                table: "PaymentOrders",
                column: "ParentOrderId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PaymentOrders_AppointmentId",
                table: "PaymentOrders");

            migrationBuilder.DropIndex(
                name: "IX_PaymentOrders_Instalment_RestDueAt",
                table: "PaymentOrders");

            migrationBuilder.DropIndex(
                name: "IX_PaymentOrders_ParentOrderId",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "AgreedTotalMinor",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "AppointmentAt",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "AppointmentId",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "Instalment",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "ParentOrderId",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "RestDaysBefore",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "RestDueAt",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "RestRequestedAt",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "ProductId",
                table: "CalendarEvents");
        }
    }
}
