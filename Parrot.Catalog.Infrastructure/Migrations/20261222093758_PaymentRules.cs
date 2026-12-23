using Microsoft.EntityFrameworkCore.Migrations;
using Parrot.Catalog.Infrastructure.Data;

#nullable disable

namespace Parrot.Catalog.Infrastructure.Migrations
{
    /// <summary>
    /// Payment rules: the business's default on its catalog, and an item's own on the item. v_catalogs and v_products
    /// are remade so the AI tools, which read through them, see the new columns.
    /// </summary>
    public partial class PaymentRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "payment_rule",
                schema: "catalog",
                table: "products",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "payment_rule",
                schema: "catalog",
                table: "catalogs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_products_payment_rule_object",
                schema: "catalog",
                table: "products",
                sql: "payment_rule IS NULL OR jsonb_typeof(payment_rule) = 'object'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_catalogs_payment_rule_object",
                schema: "catalog",
                table: "catalogs",
                sql: "payment_rule IS NULL OR jsonb_typeof(payment_rule) = 'object'");

            // Both views are table.*, fixed when they were made: remade so readers see the new columns.
            migrationBuilder.Sql(SecuritySql.ReplaceViews("v_catalogs", "v_products"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The views select the columns being dropped, and most views read v_products; take them down and put them back after.
            migrationBuilder.Sql(string.Join(' ', Views.Reverse().Select(view => $"DROP VIEW catalog.{view};")));

            migrationBuilder.DropCheckConstraint(
                name: "ck_products_payment_rule_object",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropCheckConstraint(
                name: "ck_catalogs_payment_rule_object",
                schema: "catalog",
                table: "catalogs");

            migrationBuilder.DropColumn(
                name: "payment_rule",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropColumn(
                name: "payment_rule",
                schema: "catalog",
                table: "catalogs");

            migrationBuilder.Sql(SecuritySql.ReplaceViews(Views));
            migrationBuilder.Sql($"GRANT SELECT ON {string.Join(", ", Views.Select(view => $"catalog.{view}"))} TO {SecuritySql.ReaderRole};");
        }

        private static readonly string[] Views =
        [
            "v_catalogs", "v_products", "v_product_variants", "v_product_attribute_index", "v_offers", "v_prices", "v_availability",
            "v_product_relationships", "v_media", "v_catalog_documents",
        ];
    }
}
