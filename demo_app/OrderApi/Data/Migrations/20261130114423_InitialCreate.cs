using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace OrderApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Customers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    CardLimit = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Customers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Products",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Price = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    Stock = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Products", x => x.Id);
                    table.CheckConstraint("ck_products_stock", "\"Stock\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "Orders",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CustomerId = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Total = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Orders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Orders_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OrderItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OrderId = table.Column<int>(type: "integer", nullable: false),
                    ProductId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OrderItems_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_OrderItems_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Payments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OrderId = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    Refunded = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Payments_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Shipments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OrderId = table.Column<int>(type: "integer", nullable: false),
                    Stopped = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Shipments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Shipments_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "Customers",
                columns: new[] { "Id", "CardLimit", "Name" },
                values: new object[,]
                {
                    { 1, 5000m, "Customer 1" },
                    { 2, 5000m, "Customer 2" },
                    { 3, 5000m, "Customer 3" },
                    { 4, 5000m, "Customer 4" },
                    { 5, 5000m, "Customer 5" },
                    { 6, 5000m, "Customer 6" },
                    { 7, 5000m, "Customer 7" },
                    { 8, 5000m, "Customer 8" },
                    { 9, 5000m, "Customer 9" },
                    { 10, 60m, "Customer 10" },
                    { 11, 5000m, "Customer 11" },
                    { 12, 5000m, "Customer 12" },
                    { 13, 5000m, "Customer 13" },
                    { 14, 5000m, "Customer 14" },
                    { 15, 5000m, "Customer 15" },
                    { 16, 5000m, "Customer 16" },
                    { 17, 5000m, "Customer 17" },
                    { 18, 5000m, "Customer 18" },
                    { 19, 5000m, "Customer 19" },
                    { 20, 60m, "Customer 20" },
                    { 21, 5000m, "Customer 21" },
                    { 22, 5000m, "Customer 22" },
                    { 23, 5000m, "Customer 23" },
                    { 24, 5000m, "Customer 24" },
                    { 25, 5000m, "Customer 25" },
                    { 26, 5000m, "Customer 26" },
                    { 27, 5000m, "Customer 27" },
                    { 28, 5000m, "Customer 28" },
                    { 29, 5000m, "Customer 29" },
                    { 30, 60m, "Customer 30" },
                    { 31, 5000m, "Customer 31" },
                    { 32, 5000m, "Customer 32" },
                    { 33, 5000m, "Customer 33" },
                    { 34, 5000m, "Customer 34" },
                    { 35, 5000m, "Customer 35" },
                    { 36, 5000m, "Customer 36" },
                    { 37, 5000m, "Customer 37" },
                    { 38, 5000m, "Customer 38" },
                    { 39, 5000m, "Customer 39" },
                    { 40, 60m, "Customer 40" },
                    { 41, 5000m, "Customer 41" },
                    { 42, 5000m, "Customer 42" },
                    { 43, 5000m, "Customer 43" },
                    { 44, 5000m, "Customer 44" },
                    { 45, 5000m, "Customer 45" },
                    { 46, 5000m, "Customer 46" },
                    { 47, 5000m, "Customer 47" },
                    { 48, 5000m, "Customer 48" },
                    { 49, 5000m, "Customer 49" },
                    { 50, 60m, "Customer 50" }
                });

            migrationBuilder.InsertData(
                table: "Products",
                columns: new[] { "Id", "Name", "Price", "Stock" },
                values: new object[,]
                {
                    { 1, "Product 1", 7.99m, 200 },
                    { 2, "Product 2", 10.99m, 200 },
                    { 3, "Product 3", 13.99m, 200 },
                    { 4, "Product 4", 16.99m, 200 },
                    { 5, "Product 5", 19.99m, 200 },
                    { 6, "Product 6", 22.99m, 200 },
                    { 7, "Product 7", 25.99m, 200 },
                    { 8, "Product 8", 28.99m, 200 },
                    { 9, "Product 9", 31.99m, 200 },
                    { 10, "Product 10", 34.99m, 200 },
                    { 11, "Product 11", 37.99m, 200 },
                    { 12, "Product 12", 40.99m, 200 },
                    { 13, "Product 13", 43.99m, 200 },
                    { 14, "Product 14", 46.99m, 200 },
                    { 15, "Product 15", 49.99m, 200 },
                    { 16, "Product 16", 52.99m, 200 },
                    { 17, "Product 17", 55.99m, 200 },
                    { 18, "Product 18", 58.99m, 200 },
                    { 19, "Product 19", 61.99m, 200 },
                    { 20, "Product 20", 64.99m, 200 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrderItems_OrderId",
                table: "OrderItems",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_OrderItems_ProductId",
                table: "OrderItems",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_CustomerId",
                table: "Orders",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_OrderId",
                table: "Payments",
                column: "OrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Shipments_OrderId",
                table: "Shipments",
                column: "OrderId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderItems");

            migrationBuilder.DropTable(
                name: "Payments");

            migrationBuilder.DropTable(
                name: "Shipments");

            migrationBuilder.DropTable(
                name: "Products");

            migrationBuilder.DropTable(
                name: "Orders");

            migrationBuilder.DropTable(
                name: "Customers");
        }
    }
}
