using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Parrot.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentOrderLinkCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LinkCode",
                table: "PaymentOrders",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            // Orders made before codes get one too, so the agent's next send of their link is the short one. Links
            // already sent keep working: the signed token still finds its order. 12 hex digits (48 random bits) here;
            // new orders get 10 letters and digits. Both fit CheckoutLinkCodes.IsCode.
            migrationBuilder.Sql(
                "UPDATE \"PaymentOrders\" SET \"LinkCode\" = substr(replace(gen_random_uuid()::text, '-', ''), 1, 12) WHERE \"LinkCode\" IS NULL;");

            migrationBuilder.CreateIndex(
                name: "UQ_PaymentOrders_LinkCode",
                table: "PaymentOrders",
                column: "LinkCode",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UQ_PaymentOrders_LinkCode",
                table: "PaymentOrders");

            migrationBuilder.DropColumn(
                name: "LinkCode",
                table: "PaymentOrders");
        }
    }
}
