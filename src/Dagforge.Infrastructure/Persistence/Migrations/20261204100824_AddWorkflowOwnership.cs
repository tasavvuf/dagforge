using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dagforge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkflowOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "owner_id",
                table: "workflow_definitions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "system");

            migrationBuilder.CreateIndex(
                name: "ix_workflow_definitions_owner_created",
                table: "workflow_definitions",
                columns: new[] { "owner_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_workflow_definitions_owner_created",
                table: "workflow_definitions");

            migrationBuilder.DropColumn(
                name: "owner_id",
                table: "workflow_definitions");
        }
    }
}
