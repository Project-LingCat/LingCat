using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LingCat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMessageEntities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Entities",
                table: "Messages",
                type: "TEXT",
                nullable: false,
                defaultValueSql: "'[]'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Entities",
                table: "Messages");
        }
    }
}
