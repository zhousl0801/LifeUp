using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LifeUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLedgerQueryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_plan_occurrences_ledger_id_status_due_date",
                table: "plan_occurrences",
                columns: new[] { "ledger_id", "status", "due_date" });

            migrationBuilder.CreateIndex(
                name: "IX_mutation_receipts_ledger_id_operation_created_at",
                table: "mutation_receipts",
                columns: new[] { "ledger_id", "operation", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_ledger_entries_ledger_id_kind_category",
                table: "ledger_entries",
                columns: new[] { "ledger_id", "kind", "category" });

            migrationBuilder.CreateIndex(
                name: "IX_ledger_entries_ledger_id_status_business_date",
                table: "ledger_entries",
                columns: new[] { "ledger_id", "status", "business_date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_plan_occurrences_ledger_id_status_due_date",
                table: "plan_occurrences");

            migrationBuilder.DropIndex(
                name: "IX_mutation_receipts_ledger_id_operation_created_at",
                table: "mutation_receipts");

            migrationBuilder.DropIndex(
                name: "IX_ledger_entries_ledger_id_kind_category",
                table: "ledger_entries");

            migrationBuilder.DropIndex(
                name: "IX_ledger_entries_ledger_id_status_business_date",
                table: "ledger_entries");
        }
    }
}
