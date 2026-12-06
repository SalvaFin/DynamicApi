using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DynamicApi.Migrations.Fidelity
{
    /// <inheritdoc />
    public partial class AddFriendInvitations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ActiveReferralBusinessId",
                table: "fidelity_tickets",
                type: "varchar(36)",
                maxLength: 36,
                nullable: true,
                computedColumnSql: "CASE WHEN `EsPlantilla` = 1 AND `Activo` = 1 AND `CategoriaEnvioEspecial` = 'InvitacionClienteNuevo' THEN RTRIM(`NegocioId`) ELSE NULL END",
                stored: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "fidelity_referral_invitations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    NegocioId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    InviterUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    RecipientEmail = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    NormalizedEmail = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RecipientTicketId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    RecipientUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    RewardTicketId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    InviterName = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BusinessName = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ClaimedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    RewardedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    EmailSentAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    NextEmailAttemptAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    EmailAttempts = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fidelity_referral_invitations", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            // Preserve all legacy tickets, selecting one active referral template per business.
            // Existing assigned tickets and their benefits are unaffected.
            migrationBuilder.Sql("""
                UPDATE fidelity_tickets t
                INNER JOIN (
                    SELECT NegocioId, MIN(Id) AS KeepId
                    FROM fidelity_tickets
                    WHERE EsPlantilla = 1 AND Activo = 1 AND CategoriaEnvioEspecial = 'InvitacionClienteNuevo'
                    GROUP BY NegocioId HAVING COUNT(*) > 1
                ) duplicates ON duplicates.NegocioId = t.NegocioId AND t.Id <> duplicates.KeepId
                SET t.Activo = 0
                WHERE t.EsPlantilla = 1 AND t.Activo = 1 AND t.CategoriaEnvioEspecial = 'InvitacionClienteNuevo';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_fidelity_tickets_ActiveReferralBusinessId",
                table: "fidelity_tickets",
                column: "ActiveReferralBusinessId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_fidelity_referral_invitations_EmailSentAtUtc_NextEmailAttemp~",
                table: "fidelity_referral_invitations",
                columns: new[] { "EmailSentAtUtc", "NextEmailAttemptAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_fidelity_referral_invitations_InviterUserId_CreatedAtUtc",
                table: "fidelity_referral_invitations",
                columns: new[] { "InviterUserId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_fidelity_referral_invitations_NegocioId_NormalizedEmail",
                table: "fidelity_referral_invitations",
                columns: new[] { "NegocioId", "NormalizedEmail" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_fidelity_referral_invitations_NormalizedEmail_ClaimedAtUtc",
                table: "fidelity_referral_invitations",
                columns: new[] { "NormalizedEmail", "ClaimedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_fidelity_referral_invitations_RecipientTicketId",
                table: "fidelity_referral_invitations",
                column: "RecipientTicketId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_fidelity_referral_invitations_RewardTicketId",
                table: "fidelity_referral_invitations",
                column: "RewardTicketId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "fidelity_referral_invitations");

            migrationBuilder.DropIndex(
                name: "IX_fidelity_tickets_ActiveReferralBusinessId",
                table: "fidelity_tickets");

            migrationBuilder.DropColumn(
                name: "ActiveReferralBusinessId",
                table: "fidelity_tickets");
        }
    }
}
