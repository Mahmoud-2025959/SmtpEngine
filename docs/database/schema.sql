IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE TABLE [EmailAuditLogs] (
        [Id] uniqueidentifier NOT NULL,
        [Action] int NOT NULL,
        [EntityType] nvarchar(50) NOT NULL,
        [EntityId] uniqueidentifier NOT NULL,
        [Actor] nvarchar(100) NOT NULL,
        [Details] nvarchar(2000) NULL,
        [OccurredAtUtc] datetime2 NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_EmailAuditLogs] PRIMARY KEY ([Id])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE TABLE [SmtpConfigurations] (
        [Id] uniqueidentifier NOT NULL,
        [Name] nvarchar(100) NOT NULL,
        [Host] nvarchar(255) NOT NULL,
        [Port] int NOT NULL,
        [Username] nvarchar(255) NULL,
        [EncryptedPassword] nvarchar(1024) NULL,
        [TlsMode] int NOT NULL,
        [AuthMechanism] int NOT NULL,
        [ConnectionTimeoutSeconds] int NOT NULL,
        [CommandTimeoutSeconds] int NOT NULL,
        [SenderAddress] nvarchar(254) NOT NULL,
        [SenderDisplayName] nvarchar(200) NULL,
        [MaxMessageSizeBytes] bigint NOT NULL,
        [MaxConcurrentConnections] int NOT NULL,
        [MaxMessagesPerConnection] int NOT NULL,
        [IdleConnectionTimeoutSeconds] int NOT NULL,
        [MaxMessagesPerMinute] int NOT NULL,
        [ClientHostName] nvarchar(255) NULL,
        [PinnedCertificateThumbprint] nvarchar(128) NULL,
        [IsEnabled] bit NOT NULL,
        [LastValidatedAtUtc] datetime2 NULL,
        [LastValidationSucceeded] bit NULL,
        [LastValidationError] nvarchar(2000) NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_SmtpConfigurations] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_SmtpConfigurations_AuthMechanism] CHECK ([AuthMechanism] IN (0, 1, 2)),
        CONSTRAINT [CK_SmtpConfigurations_CredentialsNeedTls] CHECK ([AuthMechanism] = 0 OR ([TlsMode] <> 0 AND [EncryptedPassword] IS NOT NULL)),
        CONSTRAINT [CK_SmtpConfigurations_Limits] CHECK ([MaxMessageSizeBytes] > 0 AND [MaxConcurrentConnections] > 0 AND [MaxMessagesPerConnection] > 0 AND [MaxMessagesPerMinute] > 0),
        CONSTRAINT [CK_SmtpConfigurations_Port] CHECK ([Port] BETWEEN 1 AND 65535),
        CONSTRAINT [CK_SmtpConfigurations_Timeouts] CHECK ([ConnectionTimeoutSeconds] > 0 AND [CommandTimeoutSeconds] > 0 AND [IdleConnectionTimeoutSeconds] > 0),
        CONSTRAINT [CK_SmtpConfigurations_TlsMode] CHECK ([TlsMode] IN (0, 1, 2))
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE TABLE [EmailMessages] (
        [Id] uniqueidentifier NOT NULL,
        [SmtpConfigurationId] uniqueidentifier NOT NULL,
        [IdempotencyKey] nvarchar(100) NULL,
        [FromAddress] nvarchar(254) NOT NULL,
        [FromDisplayName] nvarchar(200) NULL,
        [ReplyToAddress] nvarchar(254) NULL,
        [Subject] nvarchar(998) NOT NULL,
        [TextBody] nvarchar(max) NULL,
        [HtmlBody] nvarchar(max) NULL,
        [Status] int NOT NULL,
        [MessageIdHeader] nvarchar(300) NOT NULL,
        [LastSmtpCode] int NULL,
        [LastErrorCategory] int NOT NULL,
        [LastError] nvarchar(2000) NULL,
        [AcceptedAtUtc] datetime2 NULL,
        [CompletedAtUtc] datetime2 NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        [Headers] nvarchar(max) NULL,
        CONSTRAINT [PK_EmailMessages] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_EmailMessages_Body] CHECK ([TextBody] IS NOT NULL OR [HtmlBody] IS NOT NULL),
        CONSTRAINT [CK_EmailMessages_LastErrorCategory] CHECK ([LastErrorCategory] BETWEEN 0 AND 6),
        CONSTRAINT [CK_EmailMessages_Status] CHECK ([Status] BETWEEN 0 AND 9),
        CONSTRAINT [FK_EmailMessages_SmtpConfigurations_SmtpConfigurationId] FOREIGN KEY ([SmtpConfigurationId]) REFERENCES [SmtpConfigurations] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE TABLE [DeadLetterMessages] (
        [Id] uniqueidentifier NOT NULL,
        [EmailMessageId] uniqueidentifier NOT NULL,
        [SmtpConfigurationId] uniqueidentifier NOT NULL,
        [Reason] nvarchar(2000) NOT NULL,
        [ErrorCategory] int NOT NULL,
        [LastSmtpCode] int NULL,
        [AttemptCount] int NOT NULL,
        [DeadLetteredAtUtc] datetime2 NOT NULL,
        [RequeuedAtUtc] datetime2 NULL,
        [RequeuedBy] nvarchar(100) NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_DeadLetterMessages] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_DeadLetterMessages_ErrorCategory] CHECK ([ErrorCategory] BETWEEN 0 AND 6),
        CONSTRAINT [FK_DeadLetterMessages_EmailMessages_EmailMessageId] FOREIGN KEY ([EmailMessageId]) REFERENCES [EmailMessages] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE TABLE [EmailAttachments] (
        [Id] uniqueidentifier NOT NULL,
        [EmailMessageId] uniqueidentifier NOT NULL,
        [FileName] nvarchar(255) NOT NULL,
        [ContentType] nvarchar(127) NOT NULL,
        [Content] varbinary(max) NOT NULL,
        [SizeBytes] bigint NOT NULL,
        [Sha256] nchar(64) NOT NULL,
        [IsInline] bit NOT NULL,
        [ContentId] nvarchar(250) NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_EmailAttachments] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_EmailAttachments_Size] CHECK ([SizeBytes] > 0),
        CONSTRAINT [FK_EmailAttachments_EmailMessages_EmailMessageId] FOREIGN KEY ([EmailMessageId]) REFERENCES [EmailMessages] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE TABLE [EmailDeliveryAttempts] (
        [Id] uniqueidentifier NOT NULL,
        [EmailMessageId] uniqueidentifier NOT NULL,
        [SmtpConfigurationId] uniqueidentifier NOT NULL,
        [AttemptNumber] int NOT NULL,
        [WorkerId] nvarchar(100) NOT NULL,
        [StartedAtUtc] datetime2 NOT NULL,
        [CommitPointReachedAtUtc] datetime2 NULL,
        [CompletedAtUtc] datetime2 NULL,
        [DurationMilliseconds] bigint NULL,
        [Outcome] int NULL,
        [ErrorCategory] int NOT NULL,
        [SmtpCode] int NULL,
        [EnhancedStatusCode] nvarchar(16) NULL,
        [SmtpResponse] nvarchar(2000) NULL,
        [ErrorMessage] nvarchar(2000) NULL,
        [Transcript] nvarchar(max) NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_EmailDeliveryAttempts] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_EmailDeliveryAttempts_AttemptNumber] CHECK ([AttemptNumber] > 0),
        CONSTRAINT [CK_EmailDeliveryAttempts_ErrorCategory] CHECK ([ErrorCategory] BETWEEN 0 AND 6),
        CONSTRAINT [CK_EmailDeliveryAttempts_Outcome] CHECK ([Outcome] IS NULL OR [Outcome] BETWEEN 0 AND 5),
        CONSTRAINT [FK_EmailDeliveryAttempts_EmailMessages_EmailMessageId] FOREIGN KEY ([EmailMessageId]) REFERENCES [EmailMessages] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_EmailDeliveryAttempts_SmtpConfigurations_SmtpConfigurationId] FOREIGN KEY ([SmtpConfigurationId]) REFERENCES [SmtpConfigurations] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE TABLE [EmailQueue] (
        [Id] uniqueidentifier NOT NULL,
        [EmailMessageId] uniqueidentifier NOT NULL,
        [Status] int NOT NULL,
        [AvailableAtUtc] datetime2 NOT NULL,
        [ClaimCount] int NOT NULL,
        [LeaseOwner] nvarchar(100) NULL,
        [LeaseToken] uniqueidentifier NULL,
        [LeaseExpiresAtUtc] datetime2 NULL,
        [ConcurrencyStamp] uniqueidentifier NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_EmailQueue] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_EmailQueue_ClaimCount] CHECK ([ClaimCount] >= 0),
        CONSTRAINT [CK_EmailQueue_Lease] CHECK ([Status] <> 1 OR ([LeaseToken] IS NOT NULL AND [LeaseExpiresAtUtc] IS NOT NULL AND [LeaseOwner] IS NOT NULL)),
        CONSTRAINT [CK_EmailQueue_Status] CHECK ([Status] IN (0, 1, 2)),
        CONSTRAINT [FK_EmailQueue_EmailMessages_EmailMessageId] FOREIGN KEY ([EmailMessageId]) REFERENCES [EmailMessages] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE TABLE [EmailRecipients] (
        [Id] uniqueidentifier NOT NULL,
        [EmailMessageId] uniqueidentifier NOT NULL,
        [Address] nvarchar(254) NOT NULL,
        [DisplayName] nvarchar(200) NULL,
        [Kind] int NOT NULL,
        [Status] int NOT NULL,
        [LastSmtpCode] int NULL,
        [LastSmtpResponse] nvarchar(2000) NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_EmailRecipients] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_EmailRecipients_Kind] CHECK ([Kind] IN (0, 1, 2)),
        CONSTRAINT [CK_EmailRecipients_Status] CHECK ([Status] BETWEEN 0 AND 3),
        CONSTRAINT [FK_EmailRecipients_EmailMessages_EmailMessageId] FOREIGN KEY ([EmailMessageId]) REFERENCES [EmailMessages] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_DeadLetterMessages_DeadLetteredAtUtc] ON [DeadLetterMessages] ([DeadLetteredAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_DeadLetterMessages_EmailMessageId] ON [DeadLetterMessages] ([EmailMessageId]) WHERE [RequeuedAtUtc] IS NULL');
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_DeadLetterMessages_SmtpConfigurationId_DeadLetteredAtUtc] ON [DeadLetterMessages] ([SmtpConfigurationId], [DeadLetteredAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailAttachments_EmailMessageId] ON [EmailAttachments] ([EmailMessageId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailAuditLogs_Action] ON [EmailAuditLogs] ([Action]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailAuditLogs_EntityId_OccurredAtUtc] ON [EmailAuditLogs] ([EntityId], [OccurredAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailAuditLogs_OccurredAtUtc] ON [EmailAuditLogs] ([OccurredAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_EmailDeliveryAttempts_EmailMessageId_AttemptNumber] ON [EmailDeliveryAttempts] ([EmailMessageId], [AttemptNumber]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailDeliveryAttempts_SmtpCode] ON [EmailDeliveryAttempts] ([SmtpCode]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailDeliveryAttempts_SmtpConfigurationId_StartedAtUtc] ON [EmailDeliveryAttempts] ([SmtpConfigurationId], [StartedAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailDeliveryAttempts_StartedAtUtc] ON [EmailDeliveryAttempts] ([StartedAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailMessages_CreatedAtUtc] ON [EmailMessages] ([CreatedAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_EmailMessages_IdempotencyKey] ON [EmailMessages] ([IdempotencyKey]) WHERE [IdempotencyKey] IS NOT NULL');
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailMessages_SmtpConfigurationId_CreatedAtUtc] ON [EmailMessages] ([SmtpConfigurationId], [CreatedAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailMessages_Status_CreatedAtUtc] ON [EmailMessages] ([Status], [CreatedAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_EmailQueue_EmailMessageId] ON [EmailQueue] ([EmailMessageId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailQueue_LeaseToken] ON [EmailQueue] ([LeaseToken]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailQueue_Status_AvailableAtUtc] ON [EmailQueue] ([Status], [AvailableAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailQueue_Status_LeaseExpiresAtUtc] ON [EmailQueue] ([Status], [LeaseExpiresAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailRecipients_Address] ON [EmailRecipients] ([Address]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_EmailRecipients_EmailMessageId] ON [EmailRecipients] ([EmailMessageId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_SmtpConfigurations_Name] ON [SmtpConfigurations] ([Name]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261203084247_InitialCreate'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261203084247_InitialCreate', N'8.0.11');
END;
GO

COMMIT;
GO

