using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class AddCommandExecutionJournal : Migration
{
  /// <inheritdoc />
  protected override void Up(MigrationBuilder migrationBuilder)
  {
    migrationBuilder.CreateTable(
        name: "CommandExecutionRecords",
        columns: table => new
        {
          CommandId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
          TenantId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
          CommandType = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
          PayloadFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
          PrincipalId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
          RequestId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
          CorrelationId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
          AttemptId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
          State = table.Column<int>(type: "int", nullable: false),
          ResultJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
          CommittedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
        },
        constraints: table =>
        {
          table.PrimaryKey("PK_CommandExecutionRecords", x => new { x.TenantId, x.CommandId });
        });
  }

  /// <inheritdoc />
  protected override void Down(MigrationBuilder migrationBuilder)
  {
    migrationBuilder.DropTable(
        name: "CommandExecutionRecords");
  }
}
