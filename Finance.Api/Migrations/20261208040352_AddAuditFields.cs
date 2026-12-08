using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finance.Api.Migrations
{
    /// <summary>
    /// BF-22: Adds CreatedBy, UpdatedBy, and UpdatedAtUtc audit columns across Budgets, Expenses, FundingRequests, and Revenues.
    /// </summary>
    public partial class AddAuditFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CreatedBy",
                table: "Revenues",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "service");

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAtUtc",
                table: "Revenues",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "UpdatedBy",
                table: "Revenues",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "service");

            migrationBuilder.AddColumn<string>(
                name: "CreatedBy",
                table: "FundingRequests",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "service");

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAtUtc",
                table: "FundingRequests",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "UpdatedBy",
                table: "FundingRequests",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "service");

            migrationBuilder.AddColumn<string>(
                name: "CreatedBy",
                table: "Expenses",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "service");

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAtUtc",
                table: "Expenses",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "UpdatedBy",
                table: "Expenses",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "service");

            migrationBuilder.AddColumn<string>(
                name: "CreatedBy",
                table: "Budgets",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "service");

            migrationBuilder.AddColumn<string>(
                name: "UpdatedBy",
                table: "Budgets",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "service");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CreatedBy",
                table: "Revenues");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "Revenues");

            migrationBuilder.DropColumn(
                name: "UpdatedBy",
                table: "Revenues");

            migrationBuilder.DropColumn(
                name: "CreatedBy",
                table: "FundingRequests");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "FundingRequests");

            migrationBuilder.DropColumn(
                name: "UpdatedBy",
                table: "FundingRequests");

            migrationBuilder.DropColumn(
                name: "CreatedBy",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "UpdatedBy",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "CreatedBy",
                table: "Budgets");

            migrationBuilder.DropColumn(
                name: "UpdatedBy",
                table: "Budgets");
        }
    }
}
