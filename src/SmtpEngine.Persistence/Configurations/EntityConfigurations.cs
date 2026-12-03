using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Entities;

namespace SmtpEngine.Persistence.Configurations;

/// <summary>Table names, shared column sizes and SQL fragments (bracket quoting works on SQL Server and SQLite).</summary>
internal static class Schema
{
    public const string SmtpConfigurations = "SmtpConfigurations";
    public const string EmailMessages = "EmailMessages";
    public const string EmailRecipients = "EmailRecipients";
    public const string EmailAttachments = "EmailAttachments";
    public const string EmailDeliveryAttempts = "EmailDeliveryAttempts";
    public const string EmailQueue = "EmailQueue";
    public const string DeadLetterMessages = "DeadLetterMessages";
    public const string EmailAuditLogs = "EmailAuditLogs";

    public const int EncryptedPasswordLength = 1024;
    public const int UsernameLength = 255;
    public const int MessageIdHeaderLength = 300;
    public const int Sha256HexLength = 64;
    public const int EnhancedStatusLength = 16;
    public const int EntityTypeLength = 50;

    public const string IdempotencyKeyNotNull = "[IdempotencyKey] IS NOT NULL";
    public const string ActiveDeadLetter = "[RequeuedAtUtc] IS NULL";
}

internal sealed class SmtpConfigurationConfiguration : IEntityTypeConfiguration<SmtpConfiguration>
{
    public void Configure(EntityTypeBuilder<SmtpConfiguration> builder)
    {
        builder.ToTable(Schema.SmtpConfigurations, t =>
        {
            t.HasCheckConstraint("CK_SmtpConfigurations_Port", $"[Port] BETWEEN {DomainLimits.MinPort} AND {DomainLimits.MaxPort}");
            t.HasCheckConstraint("CK_SmtpConfigurations_TlsMode", "[TlsMode] IN (0, 1, 2)");
            t.HasCheckConstraint("CK_SmtpConfigurations_AuthMechanism", "[AuthMechanism] IN (0, 1, 2)");
            t.HasCheckConstraint("CK_SmtpConfigurations_Timeouts", "[ConnectionTimeoutSeconds] > 0 AND [CommandTimeoutSeconds] > 0 AND [IdleConnectionTimeoutSeconds] > 0");
            t.HasCheckConstraint("CK_SmtpConfigurations_Limits", "[MaxMessageSizeBytes] > 0 AND [MaxConcurrentConnections] > 0 AND [MaxMessagesPerConnection] > 0 AND [MaxMessagesPerMinute] > 0");
            t.HasCheckConstraint("CK_SmtpConfigurations_CredentialsNeedTls", "[AuthMechanism] = 0 OR ([TlsMode] <> 0 AND [EncryptedPassword] IS NOT NULL)");
        });
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Name).HasMaxLength(DomainLimits.MaxConfigurationNameLength).IsRequired();
        builder.HasIndex(c => c.Name).IsUnique();
        builder.Property(c => c.Host).HasMaxLength(DomainLimits.MaxHostLength).IsRequired();
        builder.Property(c => c.Username).HasMaxLength(Schema.UsernameLength);
        builder.Property(c => c.EncryptedPassword).HasMaxLength(Schema.EncryptedPasswordLength);
        builder.Property(c => c.SenderAddress).HasMaxLength(DomainLimits.MaxEmailAddressLength).IsRequired();
        builder.Property(c => c.SenderDisplayName).HasMaxLength(DomainLimits.MaxDisplayNameLength);
        builder.Property(c => c.ClientHostName).HasMaxLength(DomainLimits.MaxHostLength);
        builder.Property(c => c.PinnedCertificateThumbprint).HasMaxLength(DomainLimits.MaxThumbprintLength);
        builder.Property(c => c.LastValidationError).HasMaxLength(DomainLimits.MaxErrorMessageLength);
        builder.Ignore(c => c.HasCredentials);
    }
}

internal sealed class EmailMessageConfiguration : IEntityTypeConfiguration<EmailMessage>
{
    public void Configure(EntityTypeBuilder<EmailMessage> builder)
    {
        builder.ToTable(Schema.EmailMessages, t =>
        {
            t.HasCheckConstraint("CK_EmailMessages_Status", "[Status] BETWEEN 0 AND 9");
            t.HasCheckConstraint("CK_EmailMessages_LastErrorCategory", "[LastErrorCategory] BETWEEN 0 AND 6");
            t.HasCheckConstraint("CK_EmailMessages_Body", "[TextBody] IS NOT NULL OR [HtmlBody] IS NOT NULL");
        });
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.IdempotencyKey).HasMaxLength(DomainLimits.MaxIdempotencyKeyLength);
        builder.Property(m => m.FromAddress).HasMaxLength(DomainLimits.MaxEmailAddressLength).IsRequired();
        builder.Property(m => m.FromDisplayName).HasMaxLength(DomainLimits.MaxDisplayNameLength);
        builder.Property(m => m.ReplyToAddress).HasMaxLength(DomainLimits.MaxEmailAddressLength);
        builder.Property(m => m.Subject).HasMaxLength(DomainLimits.MaxSubjectLength).IsRequired();
        builder.Property(m => m.MessageIdHeader).HasMaxLength(Schema.MessageIdHeaderLength).IsRequired();
        builder.Property(m => m.LastError).HasMaxLength(DomainLimits.MaxErrorMessageLength);

        // Idempotency: one message per client key; NULL keys are not constrained.
        builder.HasIndex(m => m.IdempotencyKey).IsUnique().HasFilter(Schema.IdempotencyKeyNotNull);
        builder.HasIndex(m => new { m.Status, m.CreatedAtUtc });
        builder.HasIndex(m => new { m.SmtpConfigurationId, m.CreatedAtUtc });
        builder.HasIndex(m => m.CreatedAtUtc);

        builder.HasOne<SmtpConfiguration>().WithMany().HasForeignKey(m => m.SmtpConfigurationId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(m => m.Recipients).WithOne().HasForeignKey(r => r.EmailMessageId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(m => m.Attachments).WithOne().HasForeignKey(a => a.EmailMessageId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(m => m.Attempts).WithOne().HasForeignKey(a => a.EmailMessageId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(m => m.Recipients).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(m => m.Attachments).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(m => m.Attempts).UsePropertyAccessMode(PropertyAccessMode.Field);

        // Custom headers are a value collection of the message: stored as a JSON column.
        builder.OwnsMany(m => m.Headers, headers =>
        {
            headers.ToJson();
            headers.Property(h => h.Name).HasMaxLength(DomainLimits.MaxHeaderNameLength);
            headers.Property(h => h.Value).HasMaxLength(DomainLimits.MaxHeaderValueLength);
        });
        builder.Navigation(m => m.Headers).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(m => m.AttemptCount);
        builder.Ignore(m => m.TotalAttachmentBytes);
        builder.Ignore(m => m.IsFinal);
        builder.Ignore(m => m.PendingRecipients);
    }
}

internal sealed class EmailRecipientConfiguration : IEntityTypeConfiguration<EmailRecipient>
{
    public void Configure(EntityTypeBuilder<EmailRecipient> builder)
    {
        builder.ToTable(Schema.EmailRecipients, t =>
        {
            t.HasCheckConstraint("CK_EmailRecipients_Kind", "[Kind] IN (0, 1, 2)");
            t.HasCheckConstraint("CK_EmailRecipients_Status", "[Status] BETWEEN 0 AND 3");
        });
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Address).HasMaxLength(DomainLimits.MaxEmailAddressLength).IsRequired();
        builder.Property(r => r.DisplayName).HasMaxLength(DomainLimits.MaxDisplayNameLength);
        builder.Property(r => r.LastSmtpResponse).HasMaxLength(DomainLimits.MaxSmtpResponseLength);
        builder.HasIndex(r => r.EmailMessageId);
        builder.HasIndex(r => r.Address);
    }
}

internal sealed class EmailAttachmentConfiguration : IEntityTypeConfiguration<EmailAttachment>
{
    public void Configure(EntityTypeBuilder<EmailAttachment> builder)
    {
        builder.ToTable(Schema.EmailAttachments, t => t.HasCheckConstraint("CK_EmailAttachments_Size", "[SizeBytes] > 0"));
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.FileName).HasMaxLength(DomainLimits.MaxFileNameLength).IsRequired();
        builder.Property(a => a.ContentType).HasMaxLength(DomainLimits.MaxContentTypeLength).IsRequired();
        builder.Property(a => a.Content).IsRequired();
        builder.Property(a => a.Sha256).HasMaxLength(Schema.Sha256HexLength).IsFixedLength().IsRequired();
        builder.Property(a => a.ContentId).HasMaxLength(DomainLimits.MaxContentIdLength);
        builder.HasIndex(a => a.EmailMessageId);
    }
}

internal sealed class EmailDeliveryAttemptConfiguration : IEntityTypeConfiguration<EmailDeliveryAttempt>
{
    public void Configure(EntityTypeBuilder<EmailDeliveryAttempt> builder)
    {
        builder.ToTable(Schema.EmailDeliveryAttempts, t =>
        {
            t.HasCheckConstraint("CK_EmailDeliveryAttempts_AttemptNumber", "[AttemptNumber] > 0");
            t.HasCheckConstraint("CK_EmailDeliveryAttempts_Outcome", "[Outcome] IS NULL OR [Outcome] BETWEEN 0 AND 5");
            t.HasCheckConstraint("CK_EmailDeliveryAttempts_ErrorCategory", "[ErrorCategory] BETWEEN 0 AND 6");
        });
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.WorkerId).HasMaxLength(DomainLimits.MaxWorkerIdLength).IsRequired();
        builder.Property(a => a.EnhancedStatusCode).HasMaxLength(Schema.EnhancedStatusLength);
        builder.Property(a => a.SmtpResponse).HasMaxLength(DomainLimits.MaxSmtpResponseLength);
        builder.Property(a => a.ErrorMessage).HasMaxLength(DomainLimits.MaxErrorMessageLength);

        // Retry tracking: attempt numbers are unique per message.
        builder.HasIndex(a => new { a.EmailMessageId, a.AttemptNumber }).IsUnique();
        builder.HasIndex(a => new { a.SmtpConfigurationId, a.StartedAtUtc });
        builder.HasIndex(a => a.StartedAtUtc);
        builder.HasIndex(a => a.SmtpCode);

        builder.HasOne<SmtpConfiguration>().WithMany().HasForeignKey(a => a.SmtpConfigurationId).OnDelete(DeleteBehavior.Restrict);
        builder.Ignore(a => a.IsInFlight);
        builder.Ignore(a => a.CommitPointReached);
    }
}

internal sealed class EmailQueueItemConfiguration : IEntityTypeConfiguration<EmailQueueItem>
{
    public void Configure(EntityTypeBuilder<EmailQueueItem> builder)
    {
        builder.ToTable(Schema.EmailQueue, t =>
        {
            t.HasCheckConstraint("CK_EmailQueue_Status", "[Status] IN (0, 1, 2)");
            t.HasCheckConstraint("CK_EmailQueue_Lease", "[Status] <> 1 OR ([LeaseToken] IS NOT NULL AND [LeaseExpiresAtUtc] IS NOT NULL AND [LeaseOwner] IS NOT NULL)");
            t.HasCheckConstraint("CK_EmailQueue_ClaimCount", "[ClaimCount] >= 0");
        });
        builder.HasKey(q => q.Id);
        builder.Property(q => q.Id).ValueGeneratedNever();
        builder.Property(q => q.LeaseOwner).HasMaxLength(DomainLimits.MaxWorkerIdLength);
        builder.Property(q => q.ConcurrencyStamp).IsConcurrencyToken();

        // One queue row per message: the processing idempotency anchor.
        builder.HasIndex(q => q.EmailMessageId).IsUnique();

        // The claim query: WHERE Status = Pending AND AvailableAtUtc <= now ORDER BY AvailableAtUtc.
        builder.HasIndex(q => new { q.Status, q.AvailableAtUtc });

        // Lease recovery: WHERE Status = Processing AND LeaseExpiresAtUtc <= now.
        builder.HasIndex(q => new { q.Status, q.LeaseExpiresAtUtc });
        builder.HasIndex(q => q.LeaseToken);

        builder.HasOne<EmailMessage>().WithOne().HasForeignKey<EmailQueueItem>(q => q.EmailMessageId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DeadLetterMessageConfiguration : IEntityTypeConfiguration<DeadLetterMessage>
{
    public void Configure(EntityTypeBuilder<DeadLetterMessage> builder)
    {
        builder.ToTable(Schema.DeadLetterMessages, t => t.HasCheckConstraint("CK_DeadLetterMessages_ErrorCategory", "[ErrorCategory] BETWEEN 0 AND 6"));
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Reason).HasMaxLength(DomainLimits.MaxErrorMessageLength).IsRequired();
        builder.Property(d => d.RequeuedBy).HasMaxLength(DomainLimits.MaxActorLength);

        // At most one active (not requeued) dead-letter entry per message.
        builder.HasIndex(d => d.EmailMessageId).IsUnique().HasFilter(Schema.ActiveDeadLetter);
        builder.HasIndex(d => d.DeadLetteredAtUtc);
        builder.HasIndex(d => new { d.SmtpConfigurationId, d.DeadLetteredAtUtc });

        builder.HasOne<EmailMessage>().WithMany().HasForeignKey(d => d.EmailMessageId).OnDelete(DeleteBehavior.Cascade);
        builder.Ignore(d => d.IsRequeued);
    }
}

internal sealed class EmailAuditLogConfiguration : IEntityTypeConfiguration<EmailAuditLog>
{
    public void Configure(EntityTypeBuilder<EmailAuditLog> builder)
    {
        builder.ToTable(Schema.EmailAuditLogs);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.EntityType).HasMaxLength(Schema.EntityTypeLength).IsRequired();
        builder.Property(a => a.Actor).HasMaxLength(DomainLimits.MaxActorLength).IsRequired();
        builder.Property(a => a.Details).HasMaxLength(DomainLimits.MaxErrorMessageLength);
        builder.HasIndex(a => new { a.EntityId, a.OccurredAtUtc });
        builder.HasIndex(a => a.OccurredAtUtc);
        builder.HasIndex(a => a.Action);
    }
}
