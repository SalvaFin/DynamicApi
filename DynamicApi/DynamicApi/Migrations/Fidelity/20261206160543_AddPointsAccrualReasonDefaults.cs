using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DynamicApi.Migrations.Fidelity
{
    /// <inheritdoc />
    public partial class AddPointsAccrualReasonDefaults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "DefaultAmountEuros",
                table: "fidelity_points_accrual_reasons",
                type: "decimal(10,2)",
                precision: 10,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DefaultPoints",
                table: "fidelity_points_accrual_reasons",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DefaultAmountEuros",
                table: "fidelity_points_accrual_reasons");

            migrationBuilder.DropColumn(
                name: "DefaultPoints",
                table: "fidelity_points_accrual_reasons");
        }
    }
}
