using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DareCare.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompletePatientApi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BookingId",
                table: "SupportTickets",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BuildingDetails",
                table: "PatientAddresses",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Latitude",
                table: "PatientAddresses",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Longitude",
                table: "PatientAddresses",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TestimonialApproved",
                table: "NurseReviews",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "TestimonialText",
                table: "NurseReviews",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TestimonialVersion",
                table: "NurseReviews",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EmailDeliveredAtUtc",
                table: "Notifications",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextDeliveryAttemptAtUtc",
                table: "Notifications",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PushDeliveredAtUtc",
                table: "Notifications",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReminderSlotId",
                table: "Notifications",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CareNotes",
                table: "Bookings",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FamilyMemberId",
                table: "Bookings",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecipientFullName",
                table: "Bookings",
                type: "nvarchar(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecipientRelationship",
                table: "Bookings",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            // The previous schema supported self bookings only; retain existing rows and identify their recipients.
            migrationBuilder.Sql("""
                UPDATE b
                SET b.RecipientFullName = u.FullName, b.RecipientRelationship = N'Self'
                FROM dbo.Bookings AS b
                JOIN dbo.AspNetUsers AS u ON u.Id = b.PatientUserId
                WHERE b.RecipientRelationship IS NULL;
                """);

            migrationBuilder.CreateTable(
                name: "CareConversations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PatientUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NurseProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BookingId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CareConversations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CareConversations_AspNetUsers_PatientUserId",
                        column: x => x.PatientUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CareConversations_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CareConversations_Nurses_NurseProfileId",
                        column: x => x.NurseProfileId,
                        principalTable: "Nurses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CarePosts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Body = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    AuthorDisplayName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    PublishedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CarePosts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PatientCareRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PatientUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    City = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    PreferredStartsAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PatientCareRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PatientCareRequests_AspNetUsers_PatientUserId",
                        column: x => x.PatientUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PatientCareRequests_CareServices_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "CareServices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PatientFamilyMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PatientUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FullName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Relationship = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    CareNotes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PatientFamilyMembers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PatientFamilyMembers_AspNetUsers_PatientUserId",
                        column: x => x.PatientUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PatientNotificationPreferences",
                columns: table => new
                {
                    PatientUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BookingUpdates = table.Column<bool>(type: "bit", nullable: false),
                    VisitReminders = table.Column<bool>(type: "bit", nullable: false),
                    Messages = table.Column<bool>(type: "bit", nullable: false),
                    CareTips = table.Column<bool>(type: "bit", nullable: false),
                    PushEnabled = table.Column<bool>(type: "bit", nullable: false),
                    EmailEnabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PatientNotificationPreferences", x => x.PatientUserId);
                    table.ForeignKey(
                        name: "FK_PatientNotificationPreferences_AspNetUsers_PatientUserId",
                        column: x => x.PatientUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PatientPushDevices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PatientUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Token = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    TokenHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Platform = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PatientPushDevices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PatientPushDevices_AspNetUsers_PatientUserId",
                        column: x => x.PatientUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CareMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SenderUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Text = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReadAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CareMessages", x => x.Id);
                    table.UniqueConstraint("AK_CareMessages_Id_ConversationId", x => new { x.Id, x.ConversationId });
                    table.ForeignKey(
                        name: "FK_CareMessages_AspNetUsers_SenderUserId",
                        column: x => x.SenderUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CareMessages_CareConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "CareConversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CareMessageAttachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UploaderUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FileName = table.Column<string>(type: "nvarchar(180)", maxLength: 180, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Size = table.Column<int>(type: "int", nullable: false),
                    Bytes = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CareMessageAttachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CareMessageAttachments_AspNetUsers_UploaderUserId",
                        column: x => x.UploaderUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CareMessageAttachments_CareConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "CareConversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CareMessageAttachments_CareMessages_MessageId_ConversationId",
                        columns: x => new { x.MessageId, x.ConversationId },
                        principalTable: "CareMessages",
                        principalColumns: new[] { "Id", "ConversationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SupportTickets_BookingId",
                table: "SupportTickets",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_RecipientUserId_ReferenceId_ReminderSlotId",
                table: "Notifications",
                columns: new[] { "RecipientUserId", "ReferenceId", "ReminderSlotId" },
                unique: true,
                filter: "[ReminderSlotId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_FamilyMemberId",
                table: "Bookings",
                column: "FamilyMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_CareConversations_BookingId",
                table: "CareConversations",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_CareConversations_NurseProfileId",
                table: "CareConversations",
                column: "NurseProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_CareConversations_PatientUserId_NurseProfileId",
                table: "CareConversations",
                columns: new[] { "PatientUserId", "NurseProfileId" },
                unique: true,
                filter: "[BookingId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CareConversations_PatientUserId_NurseProfileId_BookingId",
                table: "CareConversations",
                columns: new[] { "PatientUserId", "NurseProfileId", "BookingId" },
                unique: true,
                filter: "[BookingId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CareMessageAttachments_ConversationId",
                table: "CareMessageAttachments",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_CareMessageAttachments_MessageId_ConversationId",
                table: "CareMessageAttachments",
                columns: new[] { "MessageId", "ConversationId" });

            migrationBuilder.CreateIndex(
                name: "IX_CareMessageAttachments_UploaderUserId_MessageId_CreatedAtUtc",
                table: "CareMessageAttachments",
                columns: new[] { "UploaderUserId", "MessageId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CareMessages_ConversationId_CreatedAtUtc",
                table: "CareMessages",
                columns: new[] { "ConversationId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CareMessages_SenderUserId",
                table: "CareMessages",
                column: "SenderUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CarePosts_PublishedAtUtc",
                table: "CarePosts",
                column: "PublishedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_PatientCareRequests_PatientUserId",
                table: "PatientCareRequests",
                column: "PatientUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PatientCareRequests_ServiceId",
                table: "PatientCareRequests",
                column: "ServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_PatientFamilyMembers_PatientUserId",
                table: "PatientFamilyMembers",
                column: "PatientUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PatientPushDevices_PatientUserId",
                table: "PatientPushDevices",
                column: "PatientUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PatientPushDevices_TokenHash",
                table: "PatientPushDevices",
                column: "TokenHash",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Bookings_PatientFamilyMembers_FamilyMemberId",
                table: "Bookings",
                column: "FamilyMemberId",
                principalTable: "PatientFamilyMembers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SupportTickets_Bookings_BookingId",
                table: "SupportTickets",
                column: "BookingId",
                principalTable: "Bookings",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Bookings_PatientFamilyMembers_FamilyMemberId",
                table: "Bookings");

            migrationBuilder.DropForeignKey(
                name: "FK_SupportTickets_Bookings_BookingId",
                table: "SupportTickets");

            migrationBuilder.DropTable(
                name: "CareMessageAttachments");

            migrationBuilder.DropTable(
                name: "CarePosts");

            migrationBuilder.DropTable(
                name: "PatientCareRequests");

            migrationBuilder.DropTable(
                name: "PatientFamilyMembers");

            migrationBuilder.DropTable(
                name: "PatientNotificationPreferences");

            migrationBuilder.DropTable(
                name: "PatientPushDevices");

            migrationBuilder.DropTable(
                name: "CareMessages");

            migrationBuilder.DropTable(
                name: "CareConversations");

            migrationBuilder.DropIndex(
                name: "IX_SupportTickets_BookingId",
                table: "SupportTickets");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_RecipientUserId_ReferenceId_ReminderSlotId",
                table: "Notifications");

            migrationBuilder.DropIndex(
                name: "IX_Bookings_FamilyMemberId",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "BookingId",
                table: "SupportTickets");

            migrationBuilder.DropColumn(
                name: "BuildingDetails",
                table: "PatientAddresses");

            migrationBuilder.DropColumn(
                name: "Latitude",
                table: "PatientAddresses");

            migrationBuilder.DropColumn(
                name: "Longitude",
                table: "PatientAddresses");

            migrationBuilder.DropColumn(
                name: "TestimonialApproved",
                table: "NurseReviews");

            migrationBuilder.DropColumn(
                name: "TestimonialText",
                table: "NurseReviews");

            migrationBuilder.DropColumn(
                name: "TestimonialVersion",
                table: "NurseReviews");

            migrationBuilder.DropColumn(
                name: "EmailDeliveredAtUtc",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "NextDeliveryAttemptAtUtc",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "PushDeliveredAtUtc",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "ReminderSlotId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "CareNotes",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "FamilyMemberId",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "RecipientFullName",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "RecipientRelationship",
                table: "Bookings");
        }
    }
}
