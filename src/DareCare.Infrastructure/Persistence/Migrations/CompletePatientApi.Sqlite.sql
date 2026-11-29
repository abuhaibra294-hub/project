-- Additive upgrade from the existing SQLite demo/development schema.

CREATE TABLE "CarePosts" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_CarePosts" PRIMARY KEY,
    "Title" TEXT NOT NULL,
    "Body" TEXT NOT NULL,
    "AuthorDisplayName" TEXT NOT NULL,
    "PublishedAtUtc" TEXT NOT NULL
);

CREATE TABLE "PatientFamilyMembers" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PatientFamilyMembers" PRIMARY KEY,
    "PatientUserId" TEXT NOT NULL,
    "FullName" TEXT NOT NULL,
    "Relationship" TEXT NOT NULL,
    "CareNotes" TEXT NULL,
    CONSTRAINT "FK_PatientFamilyMembers_AspNetUsers_PatientUserId" FOREIGN KEY ("PatientUserId") REFERENCES "AspNetUsers" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "PatientNotificationPreferences" (
    "PatientUserId" TEXT NOT NULL CONSTRAINT "PK_PatientNotificationPreferences" PRIMARY KEY,
    "BookingUpdates" INTEGER NOT NULL,
    "VisitReminders" INTEGER NOT NULL,
    "Messages" INTEGER NOT NULL,
    "CareTips" INTEGER NOT NULL,
    "PushEnabled" INTEGER NOT NULL,
    "EmailEnabled" INTEGER NOT NULL,
    CONSTRAINT "FK_PatientNotificationPreferences_AspNetUsers_PatientUserId" FOREIGN KEY ("PatientUserId") REFERENCES "AspNetUsers" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "PatientPushDevices" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PatientPushDevices" PRIMARY KEY,
    "PatientUserId" TEXT NOT NULL,
    "Token" TEXT NOT NULL,
    "TokenHash" TEXT NOT NULL,
    "Platform" TEXT NOT NULL,
    CONSTRAINT "FK_PatientPushDevices_AspNetUsers_PatientUserId" FOREIGN KEY ("PatientUserId") REFERENCES "AspNetUsers" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "PatientCareRequests" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PatientCareRequests" PRIMARY KEY,
    "PatientUserId" TEXT NOT NULL,
    "ServiceId" TEXT NULL,
    "City" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "PreferredStartsAtUtc" TEXT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    CONSTRAINT "FK_PatientCareRequests_AspNetUsers_PatientUserId" FOREIGN KEY ("PatientUserId") REFERENCES "AspNetUsers" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_PatientCareRequests_CareServices_ServiceId" FOREIGN KEY ("ServiceId") REFERENCES "CareServices" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "CareConversations" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_CareConversations" PRIMARY KEY,
    "PatientUserId" TEXT NOT NULL,
    "NurseProfileId" TEXT NOT NULL,
    "BookingId" TEXT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    CONSTRAINT "FK_CareConversations_AspNetUsers_PatientUserId" FOREIGN KEY ("PatientUserId") REFERENCES "AspNetUsers" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CareConversations_Bookings_BookingId" FOREIGN KEY ("BookingId") REFERENCES "Bookings" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CareConversations_Nurses_NurseProfileId" FOREIGN KEY ("NurseProfileId") REFERENCES "Nurses" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "CareMessages" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_CareMessages" PRIMARY KEY,
    "ConversationId" TEXT NOT NULL,
    "SenderUserId" TEXT NOT NULL,
    "Text" TEXT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    "ReadAtUtc" TEXT NULL,
    CONSTRAINT "AK_CareMessages_Id_ConversationId" UNIQUE ("Id", "ConversationId"),
    CONSTRAINT "FK_CareMessages_AspNetUsers_SenderUserId" FOREIGN KEY ("SenderUserId") REFERENCES "AspNetUsers" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CareMessages_CareConversations_ConversationId" FOREIGN KEY ("ConversationId") REFERENCES "CareConversations" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "CareMessageAttachments" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_CareMessageAttachments" PRIMARY KEY,
    "ConversationId" TEXT NOT NULL,
    "UploaderUserId" TEXT NOT NULL,
    "MessageId" TEXT NULL,
    "FileName" TEXT NOT NULL,
    "ContentType" TEXT NOT NULL,
    "Size" INTEGER NOT NULL,
    "Bytes" BLOB NOT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    CONSTRAINT "FK_CareMessageAttachments_AspNetUsers_UploaderUserId" FOREIGN KEY ("UploaderUserId") REFERENCES "AspNetUsers" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CareMessageAttachments_CareConversations_ConversationId" FOREIGN KEY ("ConversationId") REFERENCES "CareConversations" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CareMessageAttachments_CareMessages_MessageId_ConversationId" FOREIGN KEY ("MessageId", "ConversationId") REFERENCES "CareMessages" ("Id", "ConversationId") ON DELETE RESTRICT
);

ALTER TABLE "Bookings" ADD COLUMN "CareNotes" TEXT;

ALTER TABLE "Bookings" ADD COLUMN "FamilyMemberId" TEXT REFERENCES "PatientFamilyMembers" ("Id") ON DELETE RESTRICT;

ALTER TABLE "Bookings" ADD COLUMN "RecipientFullName" TEXT;

ALTER TABLE "Bookings" ADD COLUMN "RecipientRelationship" TEXT;

ALTER TABLE "NurseReviews" ADD COLUMN "TestimonialApproved" INTEGER NOT NULL DEFAULT 0;

ALTER TABLE "NurseReviews" ADD COLUMN "TestimonialText" TEXT;

ALTER TABLE "NurseReviews" ADD COLUMN "TestimonialVersion" TEXT;

ALTER TABLE "PatientAddresses" ADD COLUMN "BuildingDetails" TEXT;

ALTER TABLE "PatientAddresses" ADD COLUMN "Latitude" REAL;

ALTER TABLE "PatientAddresses" ADD COLUMN "Longitude" REAL;

ALTER TABLE "Notifications" ADD COLUMN "EmailDeliveredAtUtc" TEXT;

ALTER TABLE "Notifications" ADD COLUMN "NextDeliveryAttemptAtUtc" TEXT;

ALTER TABLE "Notifications" ADD COLUMN "PushDeliveredAtUtc" TEXT;

ALTER TABLE "Notifications" ADD COLUMN "ReminderSlotId" TEXT;

ALTER TABLE "SupportTickets" ADD COLUMN "BookingId" TEXT REFERENCES "Bookings" ("Id") ON DELETE RESTRICT;

UPDATE "Bookings"
SET "RecipientRelationship" = 'Self',
    "RecipientFullName" = (SELECT "FullName" FROM "AspNetUsers" WHERE "Id" = "Bookings"."PatientUserId")
WHERE "RecipientRelationship" IS NULL;

CREATE INDEX "IX_Bookings_FamilyMemberId" ON "Bookings" ("FamilyMemberId");

CREATE INDEX "IX_CareConversations_BookingId" ON "CareConversations" ("BookingId");

CREATE INDEX "IX_CareConversations_NurseProfileId" ON "CareConversations" ("NurseProfileId");

CREATE UNIQUE INDEX "IX_CareConversations_PatientUserId_NurseProfileId" ON "CareConversations" ("PatientUserId", "NurseProfileId") WHERE [BookingId] IS NULL;

CREATE UNIQUE INDEX "IX_CareConversations_PatientUserId_NurseProfileId_BookingId" ON "CareConversations" ("PatientUserId", "NurseProfileId", "BookingId") WHERE [BookingId] IS NOT NULL;

CREATE INDEX "IX_CareMessageAttachments_ConversationId" ON "CareMessageAttachments" ("ConversationId");

CREATE INDEX "IX_CareMessageAttachments_MessageId_ConversationId" ON "CareMessageAttachments" ("MessageId", "ConversationId");

CREATE INDEX "IX_CareMessageAttachments_UploaderUserId_MessageId_CreatedAtUtc" ON "CareMessageAttachments" ("UploaderUserId", "MessageId", "CreatedAtUtc");

CREATE INDEX "IX_CareMessages_ConversationId_CreatedAtUtc" ON "CareMessages" ("ConversationId", "CreatedAtUtc");

CREATE INDEX "IX_CareMessages_SenderUserId" ON "CareMessages" ("SenderUserId");

CREATE INDEX "IX_CarePosts_PublishedAtUtc" ON "CarePosts" ("PublishedAtUtc");

CREATE UNIQUE INDEX "IX_Notifications_RecipientUserId_ReferenceId_ReminderSlotId" ON "Notifications" ("RecipientUserId", "ReferenceId", "ReminderSlotId") WHERE [ReminderSlotId] IS NOT NULL;

CREATE INDEX "IX_PatientCareRequests_PatientUserId" ON "PatientCareRequests" ("PatientUserId");

CREATE INDEX "IX_PatientCareRequests_ServiceId" ON "PatientCareRequests" ("ServiceId");

CREATE INDEX "IX_PatientFamilyMembers_PatientUserId" ON "PatientFamilyMembers" ("PatientUserId");

CREATE INDEX "IX_PatientPushDevices_PatientUserId" ON "PatientPushDevices" ("PatientUserId");

CREATE UNIQUE INDEX "IX_PatientPushDevices_TokenHash" ON "PatientPushDevices" ("TokenHash");

CREATE INDEX "IX_SupportTickets_BookingId" ON "SupportTickets" ("BookingId");
