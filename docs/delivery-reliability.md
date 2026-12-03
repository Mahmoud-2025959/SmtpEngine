# Delivery engine, queue and reliability

## 1. Message lifecycle

```mermaid
stateDiagram-v2
    [*] --> Queued : SendEmailAsync (validated, persisted, enqueued)
    Queued --> Processing : worker claims (atomic) + attempt started
    RetryScheduled --> Processing : due again (AvailableAtUtc <= now)
    Processing --> Accepted : 250 after DATA (all recipients)
    Processing --> PartiallyAccepted : 250, some recipients 5xx
    Processing --> RetryScheduled : 4xx / network before commit point
    Processing --> Rejected : 5xx (permanent)
    Processing --> Failed : authentication / configuration
    Processing --> DeadLettered : retryable but attempts exhausted
    Processing --> Unknown : connection lost after the end-of-data marker
    Queued --> Cancelled : cancel (only while waiting)
    RetryScheduled --> Cancelled
    Failed --> Queued : manual retry
    Rejected --> Queued : manual retry
    DeadLettered --> Queued : requeue from DLQ
    Unknown --> Queued : manual retry with acceptPossibleDuplicate=true
```

`Accepted` = accepted **by the SMTP server**. It is never presented as inbox delivery.

## 2. Submission (`SendEmailAsync`)

1. **Idempotency key**: if a message with the same key exists, return it (`IsDuplicate = true`) and audit it.
2. Resolve the configuration (explicit id or `DefaultSmtpConfigurationName`); disabled configurations are refused.
3. Validate the whole request at once (addresses, CR/LF injection, recipient limit, header names, attachment count /
   size / extension / signature) – all errors are returned together.
4. Create the aggregate (Message-ID fixed now so every retry sends the same identity).
5. Build the MIME once to enforce the configuration's `MaxMessageSizeBytes` (T24).
6. **Persist message + queue row + audit entry in one transaction** – nothing is sent before it is durable.

## 3. Claiming – no double processing

```sql
-- 1) candidates (no lock)
SELECT TOP (@batch) Id FROM EmailQueue WHERE Status = 0 AND AvailableAtUtc <= @now ORDER BY AvailableAtUtc;
-- 2) atomic claim: the WHERE is re-checked under the row lock, only one worker can match a row
UPDATE EmailQueue SET Status = 1, LeaseOwner = @worker, LeaseToken = @token, LeaseExpiresAtUtc = @expires,
       ClaimCount = ClaimCount + 1, ConcurrencyStamp = @token, UpdatedAtUtc = @now
WHERE Id IN (@candidates) AND Status = 0 AND AvailableAtUtc <= @now;
-- 3) read back exactly what this worker won
SELECT Id, EmailMessageId FROM EmailQueue WHERE LeaseToken = @token;
```

* The handler re-checks `IsHeldBy(token)` before doing anything and every later change goes through an optimistic
  concurrency check (`ConcurrencyStamp`) – a racing API cancel or lease recovery fails instead of overwriting.
* If the message is already final (e.g. a duplicate wake-up), the queue row is completed **without sending** (idempotent processing).
* Proven by `T19_DuplicateQueueProcessing_ConcurrentWorkersNeverClaimTheSameMessage` (8 workers, 20 messages, every
  message exactly one attempt) and `T19_ConcurrentClaims_OnTheDatabaseNeverOverlap` (10 claimers on SQLite).

## 4. Retries

* Policy: `delay(n) = min(MaxDelay, BaseDelay · 2^(n-1)) · (1 ± Jitter)`; defaults 30 s base, 1 h cap, ±20 %, 5 attempts.
* A retry is **just a queue row with a future `AvailableAtUtc`** – the same worker loop picks it up when it is due;
  there is no separate "retry method" that could be forgotten. `T17_TransientFailure_IsRetriedByTheWorkerAfterTheBackoff`
  shows: 450 → `RetryScheduled` → not claimed before the delay → claimed after the clock passes it → `Accepted`, 2 attempts.
* Only `Transient` and `Network` are retried. `Permanent` → `Rejected`; `Authentication` / `Configuration` → `Failed`.
* Exhausted retries → `DeadLettered` + a row in `DeadLetterMessages` (T20). Operators can requeue it
  (`POST /api/dead-letters/{id}/requeue`) or retry any failed message (`POST /api/emails/{id}/retry`).
* A disabled configuration defers messages without consuming an attempt.

## 5. Connection lost after DATA – the unknown outcome

The server may accept the message at the instant it receives `CRLF.CRLF`. If the connection drops before its reply
arrives, the client **cannot know** whether the message was accepted. Retrying blindly risks a duplicate; giving up
silently risks loss. The engine therefore distinguishes three windows:

| When the failure happens | What the server can have done | Engine decision |
|---|---|---|
| Before `DATA`'s `354`, or while the body is still being written (write fails) | nothing – an unterminated DATA section is discarded (RFC 5321 §4.1.1.4) | `Network` → automatic retry |
| After the end marker was sent, no reply received (timeout / reset) | maybe accepted | `UnknownOutcome` → status `Unknown`, **no automatic retry**, visible in monitoring |
| Explicit reply to the end marker (`4xx` / `5xx`) | definitively not accepted | normal transient / permanent handling |

How it is made crash-safe:

1. Before writing the end marker the transport calls `IDeliveryCheckpoint.MarkCommitPointAsync`, which **persists**
   `CommitPointReachedAtUtc` on the attempt. If that save fails, the connection is abandoned *before* the end marker
   (so the server discards the message) and the attempt is a safe network failure.
2. After the commit point, cancellation (e.g. a worker shutdown) is ignored; only the command timeout applies, so a
   graceful stop does not create unknown outcomes.
3. If the worker process dies, its lease expires. `LeaseRecoveryService` looks at the in-flight attempt:
   no commit point → requeue (nothing was submitted); commit point reached → `Unknown`.
4. `Unknown` messages can be retried only with `acceptPossibleDuplicate=true` – an explicit, audited human decision.
   The constant `Message-ID` lets recipients' systems de-duplicate if it happens.

Tests: `T25_ConnectionLostAfterEndOfData_IsUnknownOutcome`, `T25_UnknownOutcome_IsNeverRetriedAutomatically`,
`T25_UnknownOutcome_ManualRetryRequiresExplicitDuplicateConfirmation`,
`LeaseRecovery_CrashBeforeCommitPointIsRequeued_AfterCommitPointIsUnknown`, `T16_*`.

## 6. Avoiding duplicates – summary

| Mechanism | Protects against |
|---|---|
| Idempotency key (unique index) | client re-submitting the same request |
| One queue row per message (unique index) | double enqueue |
| Atomic claim + lease token + concurrency stamp | two workers sending the same message |
| Final-state check before sending | re-processing a completed message |
| Commit point + `Unknown` state | retrying after the server may already have accepted |
| Partial acceptance tracking per recipient | re-sending to recipients who already accepted |
| Fixed `Message-ID` | downstream de-duplication if an operator chooses to resend |

## 7. Cancellation

Only `Queued` / `RetryScheduled` messages can be cancelled (both the message and its queue row move atomically).
While a worker holds the lease the message may already be past DATA, so cancellation is refused with `409`.
