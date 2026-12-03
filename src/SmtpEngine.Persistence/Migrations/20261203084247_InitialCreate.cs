using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmtpEngine.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmailAuditLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Action = table.Column<int>(type: "int", nullable: false),
                    EntityType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    EntityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Actor = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Details = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailAuditLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SmtpConfigurations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Host = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    Port = table.Column<int>(type: "int", nullable: false),
                    Username = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    EncryptedPassword = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: true),
                    TlsMode = table.Column<int>(type: "int", nullable: false),
                    AuthMechanism = table.Column<int>(type: "int", nullable: false),
                    ConnectionTimeoutSeconds = table.Column<int>(type: "int", nullable: false),
                    CommandTimeoutSeconds = table.Column<int>(type: "int", nullable: false),
                    SenderAddress = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    SenderDisplayName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    MaxMessageSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    MaxConcurrentConnections = table.Column<int>(type: "int", nullable: false),
                    MaxMessagesPerConnection = table.Column<int>(type: "int", nullable: false),
                    IdleConnectionTimeoutSeconds = table.Column<int>(type: "int", nullable: false),
                    MaxMessagesPerMinute = table.Column<int>(type: "int", nullable: false),
                    ClientHostName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    PinnedCertificateThumbprint = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    LastValidatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastValidationSucceeded = table.Column<bool>(type: "bit", nullable: true),
                    LastValidationError = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SmtpConfigurations", x => x.Id);
                    table.CheckConstraint("CK_SmtpConfigurations_AuthMechanism", "[AuthMechanism] IN (0, 1, 2)");
                    table.CheckConstraint("CK_SmtpConfigurations_CredentialsNeedTls", "[AuthMechanism] = 0 OR ([TlsMode] <> 0 AND [EncryptedPassword] IS NOT NULL)");
                    table.CheckConstraint("CK_SmtpConfigurations_Limits", "[MaxMessageSizeBytes] > 0 AND [MaxConcurrentConnections] > 0 AND [MaxMessagesPerConnection] > 0 AND [MaxMessagesPerMinute] > 0");
                    table.CheckConstraint("CK_SmtpConfigurations_Port", "[Port] BETWEEN 1 AND 65535");
                    table.CheckConstraint("CK_SmtpConfigurations_Timeouts", "[ConnectionTimeoutSeconds] > 0 AND [CommandTimeoutSeconds] > 0 AND [IdleConnectionTimeoutSeconds] > 0");
                    table.CheckConstraint("CK_SmtpConfigurations_TlsMode", "[TlsMode] IN (0, 1, 2)");
                });

            migrationBuilder.CreateTable(
                name: "EmailMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SmtpConfigurationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    FromAddress = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    FromDisplayName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ReplyToAddress = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: true),
                    Subject = table.Column<string>(type: "nvarchar(998)", maxLength: 998, nullable: false),
                    TextBody = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    HtmlBody = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    MessageIdHeader = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    LastSmtpCode = table.Column<int>(type: "int", nullable: true),
                    LastErrorCategory = table.Column<int>(type: "int", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    AcceptedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Headers = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailMessages", x => x.Id);
                    table.CheckConstraint("CK_EmailMessages_Body", "[TextBody] IS NOT NULL OR [HtmlBody] IS NOT NULL");
                    table.CheckConstraint("CK_EmailMessages_LastErrorCategory", "[LastErrorCategory] BETWEEN 0 AND 6");
                    table.CheckConstraint("CK_EmailMessages_Status", "[Status] BETWEEN 0 AND 9");
                    table.ForeignKey(
                        name: "FK_EmailMessages_SmtpConfigurations_SmtpConfigurationId",
                        column: x => x.SmtpConfigurationId,
                        principalTable: "SmtpConfigurations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DeadLetterMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmailMessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SmtpConfigurationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    ErrorCategory = table.Column<int>(type: "int", nullable: false),
                    LastSmtpCode = table.Column<int>(type: "int", nullable: true),
                    AttemptCount = table.Column<int>(type: "int", nullable: false),
                    DeadLetteredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RequeuedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RequeuedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeadLetterMessages", x => x.Id);
                    table.CheckConstraint("CK_DeadLetterMessages_ErrorCategory", "[ErrorCategory] BETWEEN 0 AND 6");
                    table.ForeignKey(
                        name: "FK_DeadLetterMessages_EmailMessages_EmailMessageId",
                        column: x => x.EmailMessageId,
                        principalTable: "EmailMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EmailAttachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmailMessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(127)", maxLength: 127, nullable: false),
                    Content = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    IsInline = table.Column<bool>(type: "bit", nullable: false),
                    ContentId = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailAttachments", x => x.Id);
                    table.CheckConstraint("CK_EmailAttachments_Size", "[SizeBytes] > 0");
                    table.ForeignKey(
                        name: "FK_EmailAttachments_EmailMessages_EmailMessageId",
                        column: x => x.EmailMessageId,
                        principalTable: "EmailMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EmailDeliveryAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmailMessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SmtpConfigurationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttemptNumber = table.Column<int>(type: "int", nullable: false),
                    WorkerId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CommitPointReachedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DurationMilliseconds = table.Column<long>(type: "bigint", nullable: true),
                    Outcome = table.Column<int>(type: "int", nullable: true),
                    ErrorCategory = table.Column<int>(type: "int", nullable: false),
                    SmtpCode = table.Column<int>(type: "int", nullable: true),
                    EnhancedStatusCode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    SmtpResponse = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ErrorMessage = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    Transcript = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailDeliveryAttempts", x => x.Id);
                    table.CheckConstraint("CK_EmailDeliveryAttempts_AttemptNumber", "[AttemptNumber] > 0");
                    table.CheckConstraint("CK_EmailDeliveryAttempts_ErrorCategory", "[ErrorCategory] BETWEEN 0 AND 6");
                    table.CheckConstraint("CK_EmailDeliveryAttempts_Outcome", "[Outcome] IS NULL OR [Outcome] BETWEEN 0 AND 5");
                    table.ForeignKey(
                        name: "FK_EmailDeliveryAttempts_EmailMessages_EmailMessageId",
                        column: x => x.EmailMessageId,
                        principalTable: "EmailMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_EmailDeliveryAttempts_SmtpConfigurations_SmtpConfigurationId",
                        column: x => x.SmtpConfigurationId,
                        principalTable: "SmtpConfigurations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EmailQueue",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmailMessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    AvailableAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ClaimCount = table.Column<int>(type: "int", nullable: false),
                    LeaseOwner = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    LeaseToken = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ConcurrencyStamp = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailQueue", x => x.Id);
                    table.CheckConstraint("CK_EmailQueue_ClaimCount", "[ClaimCount] >= 0");
                    table.CheckConstraint("CK_EmailQueue_Lease", "[Status] <> 1 OR ([LeaseToken] IS NOT NULL AND [LeaseExpiresAtUtc] IS NOT NULL AND [LeaseOwner] IS NOT NULL)");
                    table.CheckConstraint("CK_EmailQueue_Status", "[Status] IN (0, 1, 2)");
                    table.ForeignKey(
                        name: "FK_EmailQueue_EmailMessages_EmailMessageId",
                        column: x => x.EmailMessageId,
                        principalTable: "EmailMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EmailRecipients",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmailMessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Address = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    DisplayName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    LastSmtpCode = table.Column<int>(type: "int", nullable: true),
                    LastSmtpResponse = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailRecipients", x => x.Id);
                    table.CheckConstraint("CK_EmailRecipients_Kind", "[Kind] IN (0, 1, 2)");
                    table.CheckConstraint("CK_EmailRecipients_Status", "[Status] BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_EmailRecipients_EmailMessages_EmailMessageId",
                        column: x => x.EmailMessageId,
                        principalTable: "EmailMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeadLetterMessages_DeadLetteredAtUtc",
                table: "DeadLetterMessages",
                column: "DeadLetteredAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_DeadLetterMessages_EmailMessageId",
                table: "DeadLetterMessages",
                column: "EmailMessageId",
                unique: true,
                filter: "[RequeuedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DeadLetterMessages_SmtpConfigurationId_DeadLetteredAtUtc",
                table: "DeadLetterMessages",
                columns: new[] { "SmtpConfigurationId", "DeadLetteredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailAttachments_EmailMessageId",
                table: "EmailAttachments",
                column: "EmailMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_EmailAuditLogs_Action",
                table: "EmailAuditLogs",
                column: "Action");

            migrationBuilder.CreateIndex(
                name: "IX_EmailAuditLogs_EntityId_OccurredAtUtc",
                table: "EmailAuditLogs",
                columns: new[] { "EntityId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailAuditLogs_OccurredAtUtc",
                table: "EmailAuditLogs",
                column: "OccurredAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_EmailDeliveryAttempts_EmailMessageId_AttemptNumber",
                table: "EmailDeliveryAttempts",
                columns: new[] { "EmailMessageId", "AttemptNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailDeliveryAttempts_SmtpCode",
                table: "EmailDeliveryAttempts",
                column: "SmtpCode");

            migrationBuilder.CreateIndex(
                name: "IX_EmailDeliveryAttempts_SmtpConfigurationId_StartedAtUtc",
                table: "EmailDeliveryAttempts",
                columns: new[] { "SmtpConfigurationId", "StartedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailDeliveryAttempts_StartedAtUtc",
                table: "EmailDeliveryAttempts",
                column: "StartedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessages_CreatedAtUtc",
                table: "EmailMessages",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessages_IdempotencyKey",
                table: "EmailMessages",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessages_SmtpConfigurationId_CreatedAtUtc",
                table: "EmailMessages",
                columns: new[] { "SmtpConfigurationId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessages_Status_CreatedAtUtc",
                table: "EmailMessages",
                columns: new[] { "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailQueue_EmailMessageId",
                table: "EmailQueue",
                column: "EmailMessageId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailQueue_LeaseToken",
                table: "EmailQueue",
                column: "LeaseToken");

            migrationBuilder.CreateIndex(
                name: "IX_EmailQueue_Status_AvailableAtUtc",
                table: "EmailQueue",
                columns: new[] { "Status", "AvailableAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailQueue_Status_LeaseExpiresAtUtc",
                table: "EmailQueue",
                columns: new[] { "Status", "LeaseExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailRecipients_Address",
                table: "EmailRecipients",
                column: "Address");

            migrationBuilder.CreateIndex(
                name: "IX_EmailRecipients_EmailMessageId",
                table: "EmailRecipients",
                column: "EmailMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_SmtpConfigurations_Name",
                table: "SmtpConfigurations",
                column: "Name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeadLetterMessages");

            migrationBuilder.DropTable(
                name: "EmailAttachments");

            migrationBuilder.DropTable(
                name: "EmailAuditLogs");

            migrationBuilder.DropTable(
                name: "EmailDeliveryAttempts");

            migrationBuilder.DropTable(
                name: "EmailQueue");

            migrationBuilder.DropTable(
                name: "EmailRecipients");

            migrationBuilder.DropTable(
                name: "EmailMessages");

            migrationBuilder.DropTable(
                name: "SmtpConfigurations");
        }
    }
}
