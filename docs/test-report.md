# Test execution report

## Run

* Executed: 2026-12-03 10:41 (Cairo) on Windows x64 with `scripts/verify.ps1` – real xUnit 2.9.2, .NET SDK 8.0.428, EF Core 8.0.11. Build: 0 warnings, 0 errors (warnings are treated as errors).
* Raw results: `docs/test-results/results.trx` (Visual Studio / Azure DevOps format).
* Result: **166 tests – 165 passed, 0 failed, 1 skipped** in ≈ 112 s (test run 10:43:16 → 10:45:08).
* Skipped in that run: the real-provider test (needs credentials) – executed separately below.

## Real SMTP provider test

| Item | Value |
|---|---|
| Test | `RealSmtpProviderTests.RealProvider_HtmlArabicEmailWithAttachment_IsAcceptedOverTls` |
| Provider | Gmail – `smtp.gmail.com:587`, STARTTLS, AUTH LOGIN with an App Password (test account, mail sent to itself) |
| Executed | 2026-12-03 11:03 (Cairo) via `scripts/real-provider-test.ps1` (password read without echo, never written to disk) |
| Steps proven | probe (connect → EHLO → STARTTLS → TLS validation against the real certificate chain → EHLO → AUTH → QUIT), then an HTML + plain-text message with Arabic subject/sender/body and a non-ASCII file name accepted with `250` |
| Result | **Passed** (4.9 s) – transcript asserted to contain no password; message received in the inbox |
| Raw result | `docs/test-results/real-provider.trx` |

Every protocol test talks to a real TCP socket: `FakeSmtpServer` (tests/SmtpEngine.FakeSmtpServer) is a scriptable SMTP
server with STARTTLS (self-signed certificate), AUTH PLAIN/LOGIN, per-command replies, delays and connection drops.
Retry tests advance a manual clock (`TimeProvider`) instead of sleeping.

## Required scenarios T01–T25

| ID | Scenario | Tests | Result |
|---|---|---|---|
| T01 | Successful SMTP connection | `SmtpProtocolTests.T01_SuccessfulSmtpConnection_ReadsGreetingAndQuits` | ✅ pass |
| T02 | EHLO response parsing | `SmtpProtocolTests.T02_EhloCapabilities_ExposeSizeAuthAndStartTls`<br/>`SmtpProtocolTests.T02_EhloResponse_IsParsedIntoCapabilities` | ✅ pass |
| T03 | Multiline SMTP response parsing | `SmtpProtocolTests.T03_BareCodeLine_IsAValidSingleLineReply`<br/>`SmtpProtocolTests.T03_MalformedMultilineResponse_IsAProtocolViolation` ×4<br/>`SmtpProtocolTests.T03_MultilineResponse_IsParsedWithAllLinesAndEnhancedCode` | ✅ pass |
| T04 | Successful STARTTLS negotiation | `SmtpProtocolTests.T04_ImplicitTls_HandshakesBeforeGreeting`<br/>`SmtpProtocolTests.T04_StartTls_UpgradesConnectionAndRepeatsEhlo` | ✅ pass |
| T05 | Invalid TLS certificate | `SmtpProtocolTests.T05_InvalidTlsCertificate_IsRejectedAndNoCredentialsAreSent`<br/>`SmtpProtocolTests.T05_PinnedThumbprintMismatch_IsRejected` | ✅ pass |
| T06 | Successful AUTH LOGIN | `SmtpProtocolTests.T06_AuthLogin_SucceedsAndRedactsCredentials`<br/>`SmtpProtocolTests.T06_AuthPlain_SucceedsAndRedactsCredentials` | ✅ pass |
| T07 | Failed authentication | `InMemoryQueueProcessingTests.T18_AuthenticationFailure_IsNotRetriedAndMarkedFailed`<br/>`SmtpProtocolTests.T07_AuthOverPlaintext_IsRefusedBeforeSendingCredentials`<br/>`SmtpProtocolTests.T07_FailedAuthentication_Returns535AndIsReported`<br/>`SmtpProtocolTests.T07_StartTlsRequiredButNotAdvertised_FailsAsConfiguration`<br/>`SqliteQueueProcessingTests.T18_AuthenticationFailure_IsNotRetriedAndMarkedFailed` | ✅ pass |
| T08 | Successful email delivery | `InMemoryQueueProcessingTests.T08_SubmittedMessage_IsDeliveredByTheWorkerAndMarkedAccepted`<br/>`SmtpTransactionTests.T08_SuccessfulDelivery_IsAcceptedNotDelivered`<br/>`SqliteQueueProcessingTests.T08_SubmittedMessage_IsDeliveredByTheWorkerAndMarkedAccepted` | ✅ pass |
| T09 | Multiple recipients | `MimeMessageBuilderTests.T09_BccRecipients_AreNeverWrittenToHeaders`<br/>`SmtpTransactionTests.T09_MultipleRecipients_AllGetRcptTo`<br/>`SmtpTransactionTests.T09_SomeRecipientsRejected_IsPartiallyAccepted` | ✅ pass |
| T10 | HTML and plain-text email | `MimeMessageBuilderTests.T10_HtmlAndPlainText_ProduceMultipartAlternativeWithHtmlLast`<br/>`MimeMessageBuilderTests.T10_HtmlOnly_IsASinglePart` | ✅ pass |
| T11 | Attachment delivery | `MimeMessageBuilderTests.T11_Attachment_IsBase64EncodedInMultipartMixed`<br/>`MimeMessageBuilderTests.T11_FullStructure_MixedRelatedAlternative`<br/>`MimeMessageBuilderTests.T11_InlineImage_IsInMultipartRelatedWithContentId` | ✅ pass |
| T12 | UTF-8 and Arabic subject/body | `MimeMessageBuilderTests.T12_ArabicSubjectBodyAndNames_AreEncodedAsUtf8`<br/>`MimeMessageBuilderTests.T12_EncodedWords_AreAtMost75CharactersAndLinesAreFolded` | ✅ pass |
| T13 | SMTP server returns 450 | `SmtpTransactionTests.T13_Server450OnRcpt_IsTransient`<br/>`SmtpTransactionTests.T13_Server450_IsTransientAndRetryable` | ✅ pass |
| T14 | SMTP server returns 550 | `SmtpTransactionTests.T14_Server550_IsPermanentAndNotRetryable` | ✅ pass |
| T15 | SMTP connection timeout | `SmtpProtocolTests.T15_ConnectionRefused_IsANetworkFailure`<br/>`SmtpProtocolTests.T15_ConnectionTimeout_WhenServerNeverGreets`<br/>`SmtpTransactionTests.CommandTimeout_DuringRcpt_IsNetworkFailure` | ✅ pass |
| T16 | Connection lost during DATA | `InMemoryQueueProcessingTests.T16_ConnectionLostDuringData_IsRetriedSafely`<br/>`SmtpTransactionTests.T16_ConnectionLostAtDataCommand_IsNetworkFailureSafeToRetry`<br/>`SmtpTransactionTests.T16_ConnectionLostDuringDataBody_IsNeverAcceptedNorBlindlyRetried`<br/>`SqliteQueueProcessingTests.T16_ConnectionLostDuringData_IsRetriedSafely` | ✅ pass |
| T17 | Retry after transient failure | `InMemoryQueueProcessingTests.T17_BackoffGrowsExponentiallyBetweenAttempts`<br/>`InMemoryQueueProcessingTests.T17_TransientFailure_IsRetriedByTheWorkerAfterTheBackoff`<br/>`SqliteQueueProcessingTests.T17_BackoffGrowsExponentiallyBetweenAttempts`<br/>`SqliteQueueProcessingTests.T17_TransientFailure_IsRetriedByTheWorkerAfterTheBackoff` | ✅ pass |
| T18 | No retry after permanent failure | `InMemoryQueueProcessingTests.T18_AuthenticationFailure_IsNotRetriedAndMarkedFailed`<br/>`InMemoryQueueProcessingTests.T18_PermanentFailure_IsNotRetried`<br/>`InMemoryQueueProcessingTests.T18_PermanentRejectionAfterData_MarksAllRecipientsRejected`<br/>`SqliteQueueProcessingTests.T18_AuthenticationFailure_IsNotRetriedAndMarkedFailed`<br/>`SqliteQueueProcessingTests.T18_PermanentFailure_IsNotRetried`<br/>`SqliteQueueProcessingTests.T18_PermanentRejectionAfterData_MarksAllRecipientsRejected` | ✅ pass |
| T19 | Duplicate queue processing | `InMemoryQueueProcessingTests.T19_DuplicateQueueProcessing_ConcurrentWorkersNeverClaimTheSameMessage`<br/>`InMemoryQueueProcessingTests.T19_IdempotencyKey_ResubmissionReturnsTheOriginalMessage`<br/>`SqliteQueueProcessingTests.T19_DuplicateQueueProcessing_ConcurrentWorkersNeverClaimTheSameMessage`<br/>`SqliteQueueProcessingTests.T19_IdempotencyKey_ResubmissionReturnsTheOriginalMessage`<br/>`SqliteSchemaAndQueryTests.T19_ConcurrentClaims_OnTheDatabaseNeverOverlap` | ✅ pass |
| T20 | Dead Letter Queue processing | `InMemoryQueueProcessingTests.T20_DeadLetteredMessage_CanBeRequeuedManuallyAndIsDelivered`<br/>`InMemoryQueueProcessingTests.T20_ExhaustedRetries_MoveTheMessageToTheDeadLetterQueue`<br/>`SqliteQueueProcessingTests.T20_DeadLetteredMessage_CanBeRequeuedManuallyAndIsDelivered`<br/>`SqliteQueueProcessingTests.T20_ExhaustedRetries_MoveTheMessageToTheDeadLetterQueue` | ✅ pass |
| T21 | Header injection attempt | `MimeMessageBuilderTests.T21_DisplayNameInjection_IsRejected`<br/>`MimeMessageBuilderTests.T21_HeaderInjection_InCustomHeadersIsRejected` ×5<br/>`MimeMessageBuilderTests.T21_HeaderInjection_InSubjectIsRejected`<br/>`MimeMessageBuilderTests.T21_SmtpCommandInjection_ThroughAddressesIsRejected` ×3 | ✅ pass |
| T22 | Concurrent email processing | `InMemoryQueueProcessingTests.T22_ConcurrentProcessing_DeliversAllMessagesWithinConnectionLimits`<br/>`SmtpTransactionTests.ConnectionPool_RespectsPerConfigurationConcurrencyLimit`<br/>`SqliteQueueProcessingTests.T22_ConcurrentProcessing_DeliversAllMessagesWithinConnectionLimits` | ✅ pass |
| T23 | SMTP configuration isolation | `InMemoryQueueProcessingTests.T23_ConfigurationIsolation_EachMessageUsesItsOwnServerAndCredentials`<br/>`InMemoryQueueProcessingTests.T23_DisabledConfiguration_DefersMessagesWithoutConsumingAttempts`<br/>`SqliteQueueProcessingTests.T23_ConfigurationIsolation_EachMessageUsesItsOwnServerAndCredentials`<br/>`SqliteQueueProcessingTests.T23_DisabledConfiguration_DefersMessagesWithoutConsumingAttempts` | ✅ pass |
| T24 | Maximum message size exceeded | `InMemoryQueueProcessingTests.T24_MessageLargerThanConfigurationLimit_IsRejectedAtSubmission`<br/>`SmtpTransactionTests.T24_MessageLargerThanServerSize_IsRejectedBeforeMailFrom`<br/>`SmtpTransactionTests.T24_Server552AfterData_IsPermanent`<br/>`SqliteQueueProcessingTests.T24_MessageLargerThanConfigurationLimit_IsRejectedAtSubmission` | ✅ pass |
| T25 | Unknown delivery outcome handling | `InMemoryQueueProcessingTests.T25_UnknownOutcome_IsNeverRetriedAutomatically`<br/>`InMemoryQueueProcessingTests.T25_UnknownOutcome_ManualRetryRequiresExplicitDuplicateConfirmation`<br/>`SmtpTransactionTests.T25_ConnectionLostAfterEndOfData_IsUnknownOutcome`<br/>`SqliteQueueProcessingTests.T25_UnknownOutcome_IsNeverRetriedAutomatically`<br/>`SqliteQueueProcessingTests.T25_UnknownOutcome_ManualRetryRequiresExplicitDuplicateConfirmation` | ✅ pass |

`InMemoryQueueProcessingTests` inherits all engine scenarios from `QueueProcessingTestsBase`; `SqliteQueueProcessingTests` runs the same scenarios on EF Core + SQLite.

## All tests in this run

| Test | Result | Time (ms) |
|---|---|---|
| `ArchitectureTests.Application_DoesNotDependOnInfrastructureOrPersistence` | PASS | 1 |
| `ArchitectureTests.Domain_DependsOnNothingButTheBcl` | PASS | 0 |
| `ArchitectureTests.Infrastructure_DoesNotDependOnPersistence` | PASS | 0 |
| `ArchitectureTests.Infrastructure_UsesOnlyRawSocketAndTlsApisForSmtp` | PASS | 2 |
| `ArchitectureTests.NoAssembly_ReferencesAReadyMadeSmtpOrMimeLibrary` | PASS | 1 |
| `ClassifierAndRetryTests.AnyFailureWithoutReply_AfterCommitPoint_IsUnknown(kind: Cancelled) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.AnyFailureWithoutReply_AfterCommitPoint_IsUnknown(kind: ConnectionLost) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.AnyFailureWithoutReply_AfterCommitPoint_IsUnknown(kind: Timeout) (457 ms)` | PASS |  |
| `ClassifierAndRetryTests.ExplicitTemporaryReplyAfterCommitPoint_IsADefinitiveTransientFailure` | PASS | 0 |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 421, stage: MailFrom, expected: Transient) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 450, stage: Completed, expected: Transient) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 451, stage: Data, expected: Transient) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 452, stage: Completed, expected: Transient) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 454, stage: Authentication, expected: Transient) (0…)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 500, stage: Ehlo, expected: Configuration) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 501, stage: MailFrom, expected: Permanent) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 530, stage: MailFrom, expected: Authentication) (0 …)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 535, stage: Authentication, expected: Authenticatio…)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 550, stage: RcptTo, expected: Permanent) (7 ms)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 552, stage: Completed, expected: Permanent) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 554, stage: Completed, expected: Permanent) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.ReplyCodes_AreClassifiedCentrally(code: 554, stage: Greeting, expected: Configuration) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.RetryPolicy_DeadLettersWhenAttemptsAreExhausted` | PASS | 4 |
| `ClassifierAndRetryTests.RetryPolicy_JitterStaysWithinConfiguredBand` | PASS | 0 |
| `ClassifierAndRetryTests.RetryPolicy_NeverRetriesNonTransientCategories(category: Authentication) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.RetryPolicy_NeverRetriesNonTransientCategories(category: Configuration) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.RetryPolicy_NeverRetriesNonTransientCategories(category: Permanent) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.RetryPolicy_NeverRetriesNonTransientCategories(category: UnknownOutcome) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.RetryPolicy_UsesExponentialBackoffCappedAtMaximum` | PASS | 21 |
| `ClassifierAndRetryTests.TransportFailures_BeforeCommitPoint_AreClassified(kind: AuthMechanismNotSupported, expected: Configuration)…)` | PASS |  |
| `ClassifierAndRetryTests.TransportFailures_BeforeCommitPoint_AreClassified(kind: ConnectionLost, expected: Network) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.TransportFailures_BeforeCommitPoint_AreClassified(kind: ConnectionRefused, expected: Network) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.TransportFailures_BeforeCommitPoint_AreClassified(kind: HostNotFound, expected: Network) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.TransportFailures_BeforeCommitPoint_AreClassified(kind: InsecureAuthenticationRefused, expected: Configurat…)` | PASS |  |
| `ClassifierAndRetryTests.TransportFailures_BeforeCommitPoint_AreClassified(kind: MessageTooLarge, expected: Permanent) (1 ms)` | PASS |  |
| `ClassifierAndRetryTests.TransportFailures_BeforeCommitPoint_AreClassified(kind: Timeout, expected: Network) (0 ms)` | PASS |  |
| `ClassifierAndRetryTests.TransportFailures_BeforeCommitPoint_AreClassified(kind: TlsCertificateInvalid, expected: Configuration) (0 …)` | PASS |  |
| `ClassifierAndRetryTests.TransportFailures_BeforeCommitPoint_AreClassified(kind: TlsNotSupportedByServer, expected: Configuration) (…)` | PASS |  |
| `ConnectionReusePerformanceTests.ConnectionReuse_IsFasterThanANewConnectionPerMessage` | PASS | 105299 |
| `InMemoryQueueProcessingTests.Cancel_QueuedMessageIsNeverSent` | PASS | 320 |
| `InMemoryQueueProcessingTests.Credentials_AreNeverWrittenToLogsOrTranscripts` | PASS | 4265 |
| `InMemoryQueueProcessingTests.T08_SubmittedMessage_IsDeliveredByTheWorkerAndMarkedAccepted` | PASS | 2221 |
| `InMemoryQueueProcessingTests.T16_ConnectionLostDuringData_IsRetriedSafely` | PASS | 4258 |
| `InMemoryQueueProcessingTests.T17_BackoffGrowsExponentiallyBetweenAttempts` | PASS | 2284 |
| `InMemoryQueueProcessingTests.T17_TransientFailure_IsRetriedByTheWorkerAfterTheBackoff` | PASS | 2289 |
| `InMemoryQueueProcessingTests.T18_AuthenticationFailure_IsNotRetriedAndMarkedFailed` | PASS | 2181 |
| `InMemoryQueueProcessingTests.T18_PermanentFailure_IsNotRetried` | PASS | 2228 |
| `InMemoryQueueProcessingTests.T18_PermanentRejectionAfterData_MarksAllRecipientsRejected` | PASS | 2285 |
| `InMemoryQueueProcessingTests.T19_DuplicateQueueProcessing_ConcurrentWorkersNeverClaimTheSameMessage` | PASS | 2286 |
| `InMemoryQueueProcessingTests.T19_IdempotencyKey_ResubmissionReturnsTheOriginalMessage` | PASS | 2177 |
| `InMemoryQueueProcessingTests.T20_DeadLetteredMessage_CanBeRequeuedManuallyAndIsDelivered` | PASS | 8329 |
| `InMemoryQueueProcessingTests.T20_ExhaustedRetries_MoveTheMessageToTheDeadLetterQueue` | PASS | 6317 |
| `InMemoryQueueProcessingTests.T22_ConcurrentProcessing_DeliversAllMessagesWithinConnectionLimits` | PASS | 2871 |
| `InMemoryQueueProcessingTests.T23_ConfigurationIsolation_EachMessageUsesItsOwnServerAndCredentials` | PASS | 2546 |
| `InMemoryQueueProcessingTests.T23_DisabledConfiguration_DefersMessagesWithoutConsumingAttempts` | PASS | 135 |
| `InMemoryQueueProcessingTests.T24_MessageLargerThanConfigurationLimit_IsRejectedAtSubmission` | PASS | 177 |
| `InMemoryQueueProcessingTests.T25_UnknownOutcome_IsNeverRetriedAutomatically` | PASS | 2248 |
| `InMemoryQueueProcessingTests.T25_UnknownOutcome_ManualRetryRequiresExplicitDuplicateConfirmation` | PASS | 6577 |
| `MimeMessageBuilderTests.Boundaries_AreUniqueAndNeverAppearInsideEncodedContent` | PASS | 1 |
| `MimeMessageBuilderTests.CustomHeaders_AreWrittenAndNonAsciiValuesEncoded` | PASS | 1 |
| `MimeMessageBuilderTests.Headers_ContainDateMessageIdAndQuotedDisplayNames` | PASS | 0 |
| `MimeMessageBuilderTests.T09_BccRecipients_AreNeverWrittenToHeaders` | PASS | 61 |
| `MimeMessageBuilderTests.T10_HtmlAndPlainText_ProduceMultipartAlternativeWithHtmlLast` | PASS | 1 |
| `MimeMessageBuilderTests.T10_HtmlOnly_IsASinglePart` | PASS | 2 |
| `MimeMessageBuilderTests.T11_Attachment_IsBase64EncodedInMultipartMixed` | PASS | 1 |
| `MimeMessageBuilderTests.T11_FullStructure_MixedRelatedAlternative` | PASS | 1 |
| `MimeMessageBuilderTests.T11_InlineImage_IsInMultipartRelatedWithContentId` | PASS | 10 |
| `MimeMessageBuilderTests.T12_ArabicSubjectBodyAndNames_AreEncodedAsUtf8` | PASS | 8 |
| `MimeMessageBuilderTests.T12_EncodedWords_AreAtMost75CharactersAndLinesAreFolded` | PASS | 8 |
| `MimeMessageBuilderTests.T21_DisplayNameInjection_IsRejected` | PASS | 0 |
| `MimeMessageBuilderTests.T21_HeaderInjection_InCustomHeadersIsRejected(name: "Bcc", value: "attacker@evil.test") (0 ms)` | PASS |  |
| `MimeMessageBuilderTests.T21_HeaderInjection_InCustomHeadersIsRejected(name: "Content-Type", value: "text/html") (0 ms)` | PASS |  |
| `MimeMessageBuilderTests.T21_HeaderInjection_InCustomHeadersIsRejected(name: "X Space", value: "value") (0 ms)` | PASS |  |
| `MimeMessageBuilderTests.T21_HeaderInjection_InCustomHeadersIsRejected(name: "X-Bad↵Bcc", value: "value") (0 ms)` | PASS |  |
| `MimeMessageBuilderTests.T21_HeaderInjection_InCustomHeadersIsRejected(name: "X-Custom", value: "value↵Bcc: attacker@evil.test")…)` | PASS |  |
| `MimeMessageBuilderTests.T21_HeaderInjection_InSubjectIsRejected` | PASS | 0 |
| `MimeMessageBuilderTests.T21_SmtpCommandInjection_ThroughAddressesIsRejected(address: "a@b.test\nX") (0 ms)` | PASS |  |
| `MimeMessageBuilderTests.T21_SmtpCommandInjection_ThroughAddressesIsRejected(address: "victim@example.test&gt;↵DATA") (0 ms)` | PASS |  |
| `MimeMessageBuilderTests.T21_SmtpCommandInjection_ThroughAddressesIsRejected(address: "victim@example.test↵RCPT TO:&lt;attacker@evil.t…)` | PASS |  |
| `RealSmtpProviderTests.RealProvider_HtmlArabicEmailWithAttachment_IsAcceptedOverTls` | SKIP | 1 |
| `SecurityTests.AttachmentInspector_BlocksDisguisedExecutables` | PASS | 2 |
| `SecurityTests.Configuration_RefusesCredentialsWithoutTls` | PASS | 0 |
| `SecurityTests.CredentialProtector_DetectsTampering` | PASS | 2 |
| `SecurityTests.CredentialProtector_RejectsMissingOrShortKeys` | PASS | 0 |
| `SecurityTests.CredentialProtector_RoundTripsAndNeverStoresPlaintext` | PASS | 0 |
| `SecurityTests.CredentialProtector_SupportsKeyRotation` | PASS | 0 |
| `SecurityTests.CredentialProtector_UsesARandomNoncePerEncryption` | PASS | 2 |
| `SecurityTests.EmailAddress_InternationalDomainIsConvertedToPunycode` | PASS | 0 |
| `SecurityTests.EmailAddress_ValidationRules(input: "&lt;user@example.com&gt;", valid: False) (0 ms)` | PASS |  |
| `SecurityTests.EmailAddress_ValidationRules(input: ".leading@example.com", valid: False) (0 ms)` | PASS |  |
| `SecurityTests.EmailAddress_ValidationRules(input: "double..dot@example.com", valid: False) (3 ms)` | PASS |  |
| `SecurityTests.EmailAddress_ValidationRules(input: "first.last+tag@sub.example.co.uk", valid: True) (…)` | PASS |  |
| `SecurityTests.EmailAddress_ValidationRules(input: "no-at-sign", valid: False) (0 ms)` | PASS |  |
| `SecurityTests.EmailAddress_ValidationRules(input: "space in@example.com", valid: False) (0 ms)` | PASS |  |
| `SecurityTests.EmailAddress_ValidationRules(input: "two@@example.com", valid: False) (0 ms)` | PASS |  |
| `SecurityTests.EmailAddress_ValidationRules(input: "user@-bad-.com", valid: False) (0 ms)` | PASS |  |
| `SecurityTests.EmailAddress_ValidationRules(input: "user@example.com", valid: True) (0 ms)` | PASS |  |
| `SecurityTests.EmailAddress_ValidationRules(input: "user@localhost", valid: True) (0 ms)` | PASS |  |
| `SecurityTests.EmailAddress_ValidationRules(input: "user@مثال.مصر", valid: True) (0 ms)` | PASS |  |
| `SecurityTests.SmtpCredentials_ToStringDoesNotRevealThePassword` | PASS | 0 |
| `SecurityTests.Validator_CollectsEveryErrorIncludingInjectionAndAttachmentRules` | PASS | 1 |
| `SecurityTests.Validator_RefusesFromAddressOutsideTheConfigurationSenderDomain` | PASS | 1 |
| `SmtpProtocolTests.HeloFallback_WhenServerRejectsEhlo` | PASS | 2341 |
| `SmtpProtocolTests.T01_SuccessfulSmtpConnection_ReadsGreetingAndQuits` | PASS | 2173 |
| `SmtpProtocolTests.T02_EhloCapabilities_ExposeSizeAuthAndStartTls` | PASS | 6 |
| `SmtpProtocolTests.T02_EhloResponse_IsParsedIntoCapabilities` | PASS | 2211 |
| `SmtpProtocolTests.T03_BareCodeLine_IsAValidSingleLineReply` | PASS | 0 |
| `SmtpProtocolTests.T03_MalformedMultilineResponse_IsAProtocolViolation(first: "250 done", second: "250 extra") (0 ms)` | PASS |  |
| `SmtpProtocolTests.T03_MalformedMultilineResponse_IsAProtocolViolation(first: "250+bad separator", second: null) (0 ms)` | PASS |  |
| `SmtpProtocolTests.T03_MalformedMultilineResponse_IsAProtocolViolation(first: "250-first", second: "251 second") (0 ms)` | PASS |  |
| `SmtpProtocolTests.T03_MalformedMultilineResponse_IsAProtocolViolation(first: "25O typo", second: null) (0 ms)` | PASS |  |
| `SmtpProtocolTests.T03_MultilineResponse_IsParsedWithAllLinesAndEnhancedCode` | PASS | 0 |
| `SmtpProtocolTests.T04_ImplicitTls_HandshakesBeforeGreeting` | PASS | 2174 |
| `SmtpProtocolTests.T04_StartTls_UpgradesConnectionAndRepeatsEhlo` | PASS | 2154 |
| `SmtpProtocolTests.T05_InvalidTlsCertificate_IsRejectedAndNoCredentialsAreSent` | PASS | 2176 |
| `SmtpProtocolTests.T05_PinnedThumbprintMismatch_IsRejected` | PASS | 2276 |
| `SmtpProtocolTests.T06_AuthLogin_SucceedsAndRedactsCredentials` | PASS | 2249 |
| `SmtpProtocolTests.T06_AuthPlain_SucceedsAndRedactsCredentials` | PASS | 2153 |
| `SmtpProtocolTests.T07_AuthOverPlaintext_IsRefusedBeforeSendingCredentials` | PASS | 2316 |
| `SmtpProtocolTests.T07_FailedAuthentication_Returns535AndIsReported` | PASS | 2287 |
| `SmtpProtocolTests.T07_StartTlsRequiredButNotAdvertised_FailsAsConfiguration` | PASS | 2146 |
| `SmtpProtocolTests.T15_ConnectionRefused_IsANetworkFailure` | PASS | 4235 |
| `SmtpProtocolTests.T15_ConnectionTimeout_WhenServerNeverGreets` | PASS | 3245 |
| `SmtpTransactionTests.CommandTimeout_DuringRcpt_IsNetworkFailure` | PASS | 3163 |
| `SmtpTransactionTests.ConnectionPool_RespectsPerConfigurationConcurrencyLimit` | PASS | 2792 |
| `SmtpTransactionTests.ConnectionReuse_SecondMessageUsesPooledConnection` | PASS | 2177 |
| `SmtpTransactionTests.ConnectionReuse_StaleConnectionIsReplacedTransparently` | PASS | 4200 |
| `SmtpTransactionTests.DotStuffing_EncoderDoublesLeadingDotsAndNormalizesLineEndings` | PASS | 0 |
| `SmtpTransactionTests.DotStuffing_LinesStartingWithDotSurviveTheRoundTrip` | PASS | 2286 |
| `SmtpTransactionTests.Server421_ClosesSessionAndIsTransient` | PASS | 2167 |
| `SmtpTransactionTests.T08_SuccessfulDelivery_IsAcceptedNotDelivered` | PASS | 2186 |
| `SmtpTransactionTests.T09_MultipleRecipients_AllGetRcptTo` | PASS | 2206 |
| `SmtpTransactionTests.T09_SomeRecipientsRejected_IsPartiallyAccepted` | PASS | 2215 |
| `SmtpTransactionTests.T13_Server450OnRcpt_IsTransient` | PASS | 2199 |
| `SmtpTransactionTests.T13_Server450_IsTransientAndRetryable` | PASS | 2167 |
| `SmtpTransactionTests.T14_Server550_IsPermanentAndNotRetryable` | PASS | 2187 |
| `SmtpTransactionTests.T16_ConnectionLostAtDataCommand_IsNetworkFailureSafeToRetry` | PASS | 2290 |
| `SmtpTransactionTests.T16_ConnectionLostDuringDataBody_IsNeverAcceptedNorBlindlyRetried` | PASS | 2251 |
| `SmtpTransactionTests.T24_MessageLargerThanServerSize_IsRejectedBeforeMailFrom` | PASS | 2190 |
| `SmtpTransactionTests.T24_Server552AfterData_IsPermanent` | PASS | 2201 |
| `SmtpTransactionTests.T25_ConnectionLostAfterEndOfData_IsUnknownOutcome` | PASS | 2239 |
| `SqliteQueueProcessingTests.Cancel_QueuedMessageIsNeverSent` | PASS | 247 |
| `SqliteQueueProcessingTests.Credentials_AreNeverWrittenToLogsOrTranscripts` | PASS | 4518 |
| `SqliteQueueProcessingTests.T08_SubmittedMessage_IsDeliveredByTheWorkerAndMarkedAccepted` | PASS | 6936 |
| `SqliteQueueProcessingTests.T16_ConnectionLostDuringData_IsRetriedSafely` | PASS | 4640 |
| `SqliteQueueProcessingTests.T17_BackoffGrowsExponentiallyBetweenAttempts` | PASS | 2474 |
| `SqliteQueueProcessingTests.T17_TransientFailure_IsRetriedByTheWorkerAfterTheBackoff` | PASS | 2516 |
| `SqliteQueueProcessingTests.T18_AuthenticationFailure_IsNotRetriedAndMarkedFailed` | PASS | 2336 |
| `SqliteQueueProcessingTests.T18_PermanentFailure_IsNotRetried` | PASS | 2377 |
| `SqliteQueueProcessingTests.T18_PermanentRejectionAfterData_MarksAllRecipientsRejected` | PASS | 2523 |
| `SqliteQueueProcessingTests.T19_DuplicateQueueProcessing_ConcurrentWorkersNeverClaimTheSameMessage` | PASS | 4373 |
| `SqliteQueueProcessingTests.T19_IdempotencyKey_ResubmissionReturnsTheOriginalMessage` | PASS | 2493 |
| `SqliteQueueProcessingTests.T20_DeadLetteredMessage_CanBeRequeuedManuallyAndIsDelivered` | PASS | 9171 |
| `SqliteQueueProcessingTests.T20_ExhaustedRetries_MoveTheMessageToTheDeadLetterQueue` | PASS | 6639 |
| `SqliteQueueProcessingTests.T22_ConcurrentProcessing_DeliversAllMessagesWithinConnectionLimits` | PASS | 4432 |
| `SqliteQueueProcessingTests.T23_ConfigurationIsolation_EachMessageUsesItsOwnServerAndCredentials` | PASS | 2693 |
| `SqliteQueueProcessingTests.T23_DisabledConfiguration_DefersMessagesWithoutConsumingAttempts` | PASS | 343 |
| `SqliteQueueProcessingTests.T24_MessageLargerThanConfigurationLimit_IsRejectedAtSubmission` | PASS | 183 |
| `SqliteQueueProcessingTests.T25_UnknownOutcome_IsNeverRetriedAutomatically` | PASS | 2381 |
| `SqliteQueueProcessingTests.T25_UnknownOutcome_ManualRetryRequiresExplicitDuplicateConfirmation` | PASS | 4693 |
| `SqliteSchemaAndQueryTests.AuditLog_RecordsConfigurationAndMessageEventsWithoutSecrets` | PASS | 7475 |
| `SqliteSchemaAndQueryTests.IdempotencyKey_IsEnforcedByAUniqueIndex` | PASS | 282 |
| `SqliteSchemaAndQueryTests.LeaseRecovery_CrashBeforeCommitPointIsRequeued_AfterCommitPointIsUnknown` | PASS | 2739 |
| `SqliteSchemaAndQueryTests.Monitoring_SummaryAndFilters_ReflectDeliveryOutcomes` | PASS | 2974 |
| `SqliteSchemaAndQueryTests.QueueItem_ConcurrentModificationIsDetected` | PASS | 301 |
| `SqliteSchemaAndQueryTests.T19_ConcurrentClaims_OnTheDatabaseNeverOverlap` | PASS | 1482 |

## Database-backed suites (included above)

| Suite | Covers |
|---|---|
| `SqliteQueueProcessingTests` | all engine scenarios (T08, T16–T20, T22–T25, cancel, credential redaction) on a real database |
| `SqliteSchemaAndQueryTests` | 10 concurrent claimers on the database (T19), idempotency unique index, optimistic concurrency on the queue row, monitoring summary / response codes / health / filters, audit log, crash recovery before vs after the commit point |

## How to run

```bash
dotnet test
dotnet test --filter "FullyQualifiedName~T25"
dotnet test --logger "trx;LogFileName=results.trx"   # machine-readable report
```
