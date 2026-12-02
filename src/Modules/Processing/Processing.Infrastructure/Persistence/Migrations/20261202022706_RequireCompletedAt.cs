using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Processing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RequireCompletedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "completed_at",
                schema: "processing",
                table: "payment_attempts",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)),
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_payment_attempts_status",
                schema: "processing",
                table: "payment_attempts",
                sql: "status IN ('Approved', 'Declined')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_payment_attempts_status",
                schema: "processing",
                table: "payment_attempts");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "completed_at",
                schema: "processing",
                table: "payment_attempts",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone");
        }
    }
}
