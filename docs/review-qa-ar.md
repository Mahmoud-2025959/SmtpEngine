# مذاكرة أسئلة المراجعة – SMTP Engine

كل سؤال هنا متقسم 4 أجزاء:

- **قولها كده:** الإجابة اللي تقولها للمراجع في 20 ثانية.
- **الفكرة:** الشرح اللي لازم تكون فاهمه.
- **في الكود:** فين ده عندنا بالظبط، عشان لو قالك "وريني".
- **سؤال ممكن يجي بعدها:** الـ follow-up المتوقع وإجابته.

> نصيحة: افتح الملف ده في VS Code جنب الكود، وافتح كل ملف مذكور وانت بتقرا. المراجع مش عايز تحفظ، عايز يشوف إنك فاهم إيه اللي بيحصل جوه.

---

## 1. إيه اللي بيحصل بعد ما نفتح TCP connection مع SMTP server؟

**قولها كده:**
السيرفر هو اللي بيتكلم الأول. بيبعت greeting بالكود `220`، وإحنا مش بنبعت أي حاجة قبل ما نستلمه. بعدها بنعرّف نفسنا بـ `EHLO`، والسيرفر بيرد بالإمكانيات اللي عنده.

**الفكرة:**
- الترتيب: TCP connect، ثم `220` greeting، ثم `EHLO`، ثم `STARTTLS`، ثم `EHLO` تاني، ثم `AUTH`، ثم المعاملة نفسها (`MAIL FROM` و `RCPT TO` و `DATA`).
- لو السيرفر رد بأي كود غير `220`، زي `554` يعني "مش هخدمك"، بنقفل فورًا.
- في الـ **Implicit TLS** (port 465)، الـ TLS handshake بيحصل **قبل** الـ greeting، فالـ `220` نفسه بيوصل متشفر.
- كل خطوة ليها timeout. الاتصال نفسه عليه `ConnectionTimeout`، وكل أمر عليه `CommandTimeout`.

**في الكود:**
- `src/SmtpEngine.Infrastructure/Smtp/Connection/SmtpConnection.cs`، الـ method اسمها `OpenAsync`. فيها `TcpClient.ConnectAsync`، ولو الـ TLS mode هو `ImplicitTls` بيعمل handshake على طول.
- `src/SmtpEngine.Infrastructure/Smtp/Client/SmtpClientSession.cs`، الـ method اسمها `OpenAsync`:

```csharp
Stage = SmtpTransactionStage.Greeting;
var greeting = await _executor.ReadAsync(cancellationToken);
if (greeting.Code != SmtpReplyCode.ServiceReady)      // 220
{
    throw SmtpSessionException.Unexpected("greeting", greeting);
}
```

- الـ test اللي بيثبت ده: `T01_SuccessfulSmtpConnection_ReadsGreetingAndQuits`.

**سؤال ممكن يجي بعدها:** "لو السيرفر مردش خالص؟"
عندنا `CommandTimeout`. لو الـ greeting موصلش في الوقت ده، بنرمي `Timeout`، والـ classifier بيعتبرها `Network`، يعني retry آمن لأن مفيش حاجة اتبعتت. الـ test اللي بيثبتها: `T15_ConnectionTimeout_WhenServerNeverGreets`، والسيرفر فيه مستني 10 ثواني والـ timeout ثانية واحدة.

---

## 2. إيه الفرق بين HELO و EHLO؟

**قولها كده:**
`HELO` هو الأمر القديم من RFC 821، ورده سطر واحد من غير أي إضافات. `EHLO` هو Extended SMTP، ورده بيكون multiline فيه قايمة بالإمكانيات زي `STARTTLS` و `AUTH` و `SIZE`. من غير `EHLO` مفيش TLS ولا authentication.

**الفكرة:**
- رد `EHLO` بيبقى شكله كده:

```
250-mx.example.com greets you
250-SIZE 35882577        ← أقصى حجم رسالة
250-STARTTLS             ← يقدر يرقّي الاتصال لـ TLS
250 AUTH PLAIN LOGIN     ← طرق الـ authentication المتاحة
```

- إحنا بنبعت `EHLO` دايمًا. لو السيرفر قديم ورد بـ `500` أو `502` أو `504`، بنرجع لـ `HELO`، لكن ساعتها مفيش STARTTLS ولا AUTH.
- بنحلل كل capability. مثلًا `SIZE` بنستخدمه عشان نرفض الرسالة الكبيرة **قبل** ما نبعتها.
- بعد الـ STARTTLS **لازم** نبعت `EHLO` تاني، ودي في السؤال الجاي.

**في الكود:**
- `SmtpClientSession.HelloAsync`، وفيها الـ fallback لـ `HELO`.
- `src/SmtpEngine.Infrastructure/Smtp/Protocol/SmtpCapabilities.cs`. بيحلل الـ capabilities، وبيدمج كمان الشكل القديم `AUTH=LOGIN` اللي بعض السيرفرات لسه بتبعته.
- الـ tests اللي بتثبت ده: `T02_EhloResponse_IsParsedIntoCapabilities` و `HeloFallback_WhenServerRejectsEhlo`.

**سؤال ممكن يجي بعدها:** "إيه اللي بتبعته بعد كلمة EHLO؟"
الـ domain أو الـ hostname بتاع الـ client. عندنا ده إعداد في كل configuration اسمه `ClientHostName`، ولو مش موجود بنستخدم اسم الجهاز.

---

## 3. ليه STARTTLS مهم؟

**قولها كده:**
الاتصال على port 587 أو 25 بيبدأ plaintext. `STARTTLS` بيرقّي **نفس** الـ TCP connection لـ TLS، فالباسورد والمحتوى بيتشفروا، وكمان بنتأكد من هوية السيرفر من الـ certificate بتاعه. من غيره الـ AUTH بيتبعت base64، يعني أي حد في النص يقدر يقراه.

**الفكرة:** دي النقط اللي هتعلّي درجتك:
1. **مفيش downgrade:** لو الـ configuration بتقول `StartTls` والسيرفر مقالش `STARTTLS` في رد `EHLO`، بنفشل ومش بنكمل plaintext. ده بيحمي من هجوم الـ STARTTLS stripping، لما حد في النص يشيل الكلمة من رد السيرفر.
2. **الـ certificate validation عمرها ما بتتقفل:** بنعمل validation للـ chain وللـ hostname. ولو السيرفر داخلي والـ certificate بتاعه self-signed، بنستخدم **pinning**، يعني الـ SHA-256 thumbprint لازم يطابق بالظبط.
3. **حماية من STARTTLS injection:** بعد رد `220` على `STARTTLS`، لو لقينا أي بيانات زيادة في الـ buffer قبل الـ handshake، بنقفل الاتصال. ده بيمنع حد في النص إنه يحقن ردود مزيفة قبل التشفير.
4. **EHLO تاني بعد الـ TLS (RFC 3207):** بننسى كل الـ capabilities اللي عرفناها قبل التشفير، لأنها ممكن تكون اتعدلت في السكة.

**في الكود:**
- `SmtpClientSession.StartTlsAsync`:

```csharp
if (!Capabilities.SupportsStartTls)
    throw new SmtpSessionException(SmtpFailureKind.TlsNotSupportedByServer, "...");
await _executor!.ExpectAsync(SmtpCommand.StartTls, null, cancellationToken, SmtpReplyCode.ServiceReady);
await _connection!.UpgradeToTlsAsync(cancellationToken);
Capabilities = SmtpCapabilities.None;   // RFC 3207: انسى اللي عرفته قبل التشفير
await HelloAsync(cancellationToken);    // EHLO تاني
```

- `src/SmtpEngine.Infrastructure/Smtp/Connection/TlsCertificateValidator.cs`، وفيه منطق الـ pinning.
- `src/SmtpEngine.Infrastructure/Smtp/Protocol/SmtpLineReader.cs`، الـ method اسمها `SwitchStream`، وفيها حماية الـ injection.
- الـ tests: `T04_StartTls_UpgradesConnectionAndRepeatsEhlo`، و `T05_InvalidTlsCertificate_IsRejectedAndNoCredentialsAreSent`، و `T07_StartTlsRequiredButNotAdvertised_FailsAsConfiguration`.

**سؤال ممكن يجي بعدها:** "طب لو الـ certificate بتاع السيرفر الداخلي self-signed، هتقفل الـ validation؟"
لأ، التاسك نفسه بيمنع ده. بنحط الـ SHA-256 thumbprint في `PinnedCertificateThumbprint`، والـ validator بيقبل الـ chain اللي مش trusted **بشرط** إن الـ thumbprint يطابق، والـ hostname صح، والـ certificate لسه صالح. يعني ده **أشد** من الـ validation العادي، مش أضعف.

---

## 4. الـ SMTP authentication بتشتغل إزاي؟

**قولها كده:**
بتستخدم SASL (RFC 4954) وبتحصل بعد الـ TLS. في `AUTH PLAIN` بنبعت سطر واحد base64 فيه `\0username\0password`. في `AUTH LOGIN` السيرفر بيسأل عن الـ username ثم الـ password، وإحنا بنرد بكل واحد base64. الرد `235` معناه نجاح، و`535` معناه بيانات غلط.

**الفكرة:**
- **PLAIN:**

```
C: AUTH PLAIN AHVzZXIAcGFzcw==        ← base64("\0user\0pass")
S: 235 2.7.0 Authentication successful
```

- **LOGIN:**

```
C: AUTH LOGIN
S: 334 VXNlcm5hbWU6      ← "Username:" بالـ base64
C: dXNlcg==              ← base64(username)
S: 334 UGFzc3dvcmQ6      ← "Password:" بالـ base64
C: cGFzcw==              ← base64(password)
S: 235 ...
```

- **أهم نقطة:** الـ base64 **encoding مش encryption**. أي حد يقدر يفكه. عشان كده بنرفض نبعت AUTH لو الاتصال مش TLS، وده متطبق في مكانين: الـ domain بيرفض configuration فيها AUTH من غير TLS، والـ session بتتأكد إن الـ stream متشفر فعلًا قبل ما تبعت.
- **Strategy pattern:** كل طريقة authentication عبارة عن class لوحدها. لو حبينا نضيف XOAUTH2 بتاع Microsoft 365، نكتب class جديدة من غير ما نلمس الـ session.
- **الباسورد:**
  - متخزن **AES-256-GCM** في الـ database.
  - بيتفك بس لحظة فتح الـ session.
  - في الـ transcript بيظهر `<redacted>`.
- **الـ `535` مفيهاش retry:** الباسورد الغلط مش هيبقى صح لوحده، وكمان المحاولات الكتير ممكن تقفل الحساب.

**في الكود:**
- `src/SmtpEngine.Infrastructure/Smtp/Authentication/SmtpAuthenticators.cs`، وفيه `PlainAuthenticator` و `LoginAuthenticator`. لاحظ إن كل سطر فيه بيانات سرية بيتبعت معاه نسخة `<redacted>` للـ transcript:

```csharp
var reply = await executor.ExecuteAsync(
    $"{SmtpCommand.Auth} {Keyword} {payload}",               // ده اللي بيتبعت على الـ socket
    $"{SmtpCommand.Auth} {Keyword} {TranscriptText.Redacted}", // ده اللي بيتسجل
    cancellationToken);
```

- `SmtpClientSession.AuthenticateAsync`، وفيها رفض الـ AUTH من غير TLS.
- `src/SmtpEngine.Infrastructure/Security/AesGcmCredentialProtector.cs`.
- الـ tests: `T06_AuthLogin_SucceedsAndRedactsCredentials`، و `T07_FailedAuthentication_Returns535AndIsReported`، و `Credentials_AreNeverWrittenToLogsOrTranscripts`. التالت بيمسك كل سطر log في إرسال كامل وبيدور فيه على الباسورد وعلى الـ base64 بتاعه.

**سؤال ممكن يجي بعدها:** "الباسورد متخزن إزاي؟ ولو الـ key اتسرق؟"
بنخزنه بالشكل ده: `v1:k1:<base64(nonce + tag + ciphertext)>`.
- الـ nonce عشوائي لكل قيمة، والـ tag بيكشف أي تلاعب.
- الـ key مش في الكود ولا في `appsettings`. بيتحط في user-secrets على جهاز التطوير، وفي environment variable أو secret store على الـ production.
- فيه **key rotation**: نضيف `k2` ونخليه الـ active، والقيم القديمة المكتوب عليها `k1` لسه بتتفك عادي.

---

## 5. إيه الفرق بين إن الـ SMTP server يقبل الرسالة وإنها توصل فعلًا؟

**قولها كده:**
الـ `250` بعد الـ DATA معناه إن **السيرفر ده** استلم الرسالة وبقى مسؤول عنها، مش إنها وصلت الـ inbox. بعد كده ممكن تتحول لسيرفر تاني، أو تروح Spam، أو تترد كـ bounce بعد ساعات. عشان كده الحالة عندنا اسمها `Accepted` ومش `Delivered`.

**الفكرة:**
- اللي ممكن يحصل بعد الـ `250` وإحنا مش شايفينه:
  - السيرفر يحول الرسالة لسيرفر تاني (relay).
  - الـ spam filter يحطها في Spam أو في quarantine.
  - الـ mailbox يكون مليان أو اتمسح، فيرجع **bounce** (اسمه DSN) للـ envelope sender بعدين.
- عشان نعرف الوصول الحقيقي محتاجين حاجات خارج نطاق التاسك: نعالج رسايل الـ DSN، أو نقرا bounce mailbox، أو نستخدم webhooks من الـ provider.
- الـ API نفسه بيقول كده صراحة في وصف الحالة.

**في الكود:**
- `src/SmtpEngine.Domain/Enums/Enums.cs`، في الـ enum اسمه `EmailStatus`. اقرا الـ comment اللي على `Accepted`.
- `src/SmtpEngine.Application/Emails/EmailDeliveryService.cs`، في `DeliveryStatusDescriptions`:

```csharp
EmailStatus.Accepted => "Accepted by the SMTP server. This confirms hand-off to the server, not delivery to the recipient's inbox.",
```

- الـ test: `T08_SuccessfulDelivery_IsAcceptedNotDelivered`.

**سؤال ممكن يجي بعدها:** "طب إزاي ممكن تعرف إنها وصلت؟"
فيه 3 طرق ممكنة كتحسين:
1. نطلب **DSN** بالـ extension اسمها `NOTIFY=SUCCESS` على `RCPT TO`، لو السيرفر بيدعمها.
2. نقرا الـ bounce mailbox ونربط كل رد برسالته عن طريق الـ `Message-ID`.
3. نستخدم webhooks من الـ provider.

---

## 6. ليه الـ SMTP بيستخدم response codes؟

**قولها كده:**
عشان الـ machine تفهمها بغض النظر عن اللغة. **أول رقم** هو اللي بيحدد إحنا هنعمل إيه: 2 نجاح، 3 كمّل وابعت، 4 فشل مؤقت جرب تاني، 5 فشل دائم متجربش. وإحنا بنتأكد من الكود بعد **كل** أمر قبل ما نكمل.

**الفكرة:**

| الكود | المعنى | إحنا بنعمل إيه |
|---|---|---|
| `2xx` (220، 235، 250) | نجح | نكمل |
| `3xx` (334، 354) | كمّل، ابعتلي الباقي | نبعت البيانات |
| `4xx` (421، 450، 451، 452) | مؤقت | retry بعدين |
| `5xx` (550، 552، 554) | دائم | منعملش retry |

- **التاني رقم** بيحدد النوع: x0x مشكلة syntax، وx2x مشكلة اتصال، وx5x مشكلة في الـ mail system.
- **الـ enhanced status codes** (RFC 3463) بتدي تفاصيل أكتر، زي `5.1.1` يعني الـ mailbox مش موجود، و`5.7.8` يعني بيانات الـ AUTH غلط.
- **الـ multiline reply:** لو بعد الكود فيه `-` يعني لسه فيه سطور جاية، ولو فيه مسافة يبقى ده آخر سطر. لازم كل السطور يكون ليها نفس الكود.
- **حماية:** فيه حد أقصى 200 سطر و8KB للسطر الواحد، عشان سيرفر خبيث ميقدرش يملا الـ memory.

**في الكود:**
- `src/SmtpEngine.Infrastructure/Smtp/Protocol/SmtpResponseParser.cs`.
- `src/SmtpEngine.Infrastructure/Smtp/Protocol/SmtpCommandExecutor.cs`، الـ method اسمها `ExpectAsync`. بتبعت الأمر، وبتقرا الرد، وبترمي exception لو الكود مش المتوقع.
- `src/SmtpEngine.Application/Smtp/SmtpReplyCode.cs`. كل الأكواد عبارة عن constants، ومفيش ولا magic number في الكود.
- الـ tests: `T03_MultilineResponse_IsParsedWithAllLinesAndEnhancedCode`، و `T03_MalformedMultilineResponse_IsAProtocolViolation`، وده بيجرب 4 أشكال ردود بايظة.

---

## 7. إيه اللي بيحصل لو الاتصال وقع بعد الـ DATA؟ ⭐ (أهم سؤال)

**قولها كده:**
ده بيعتمد على **إمتى بالظبط**. لو وقع قبل ما نبعت علامة النهاية `CRLF.CRLF`، السيرفر بيرمي الرسالة الناقصة، فالـ retry آمن. لو وقع **بعد** ما بعتناها وقبل ما الرد يوصل، السيرفر **ممكن** يكون قبلها. ساعتها الحالة بتبقى `Unknown`، ومفيش retry أوتوماتيك، لأن الـ retry ممكن يعمل رسالة مكررة.

**الفكرة:** فيه 3 حالات، ولازم تكون حافظهم:

| إمتى وقع | السيرفر ممكن يكون عمل إيه | قرارنا |
|---|---|---|
| قبل رد `354` على `DATA`، أو والـ body لسه بيتبعت | ولا حاجة. الرسالة الناقصة بتترمي (RFC 5321 §4.1.1.4) | `Network`، retry أوتوماتيك |
| بعد ما بعتنا `.` ومجاش رد | **ممكن** يكون قبلها | `Unknown`، مفيش retry |
| جه رد صريح على `.` (`4xx` أو `5xx`) | أكيد مقبلهاش | transient أو permanent عادي |

**التصميم اللي بيخلي ده آمن حتى لو الـ worker نفسه وقع:**
1. **الـ commit point:** قبل ما نبعت `.` بلحظة، بنسجل في الـ database إن المحاولة دي وصلت لنقطة الـ commit.
2. **لو التسجيل ده فشل** لأن الـ database واقعة مثلًا، بنقفل الـ connection **قبل** ما نبعت `.`، فالسيرفر يرمي الرسالة، والـ retry يفضل آمن.
3. **بعد الـ commit point** بنتجاهل الـ cancellation. يعني لو الـ worker بيتقفل بشكل طبيعي، بيستنى الرد عشان ميعملش `Unknown` من غير داعي.
4. **لو الـ worker وقع فجأة:** الـ lease بتاعه بتخلص. `LeaseRecoveryService` بيبص على المحاولة اللي كانت شغالة: لو موصلتش للـ commit point بيرجع الرسالة الـ queue، ولو وصلت بيحطها `Unknown`.
5. **الـ retry اليدوي لـ `Unknown`** محتاج `acceptPossibleDuplicate=true`. ده قرار بشري متسجل في الـ audit log. رسالة الـ OTP عادي تتكرر، لكن الفاتورة لأ.

**في الكود:**
- `SmtpClientSession.SendMailAsync`، وده أهم جزء تفهمه:

```csharp
Stage = SmtpTransactionStage.SendingContent;
await _connection!.WriteRawAsync(encoded, "<message content: ...>", cancellationToken);

await checkpoint.MarkCommitPointAsync(cancellationToken);   // ← نسجل في الـ DB قبل النقطة

CommitPointReached = true;
Stage = SmtpTransactionStage.AwaitingFinalReply;
await _connection.WriteRawAsync(SmtpWire.EndOfData, ".", CancellationToken.None); // مش بنلغي بعد كده
var finalReply = await executor.ReadAsync(CancellationToken.None);
```

- `src/SmtpEngine.Application/Delivery/SmtpErrorClassifier.cs`:

```csharp
// الرد الصريح على نهاية الـ DATA (حتى لو 4xx/5xx) نهائي؛ الصمت بس هو الـ Unknown
if (result.CommitPointReached && result.FailureKind != SmtpFailureKind.UnexpectedReply)
    return Build(DeliveryOutcome.Unknown, SmtpErrorCategory.UnknownOutcome, ...);
```

- `src/SmtpEngine.Application/Delivery/LeaseRecoveryService.cs` و `EmailMessage.RecoverAbandonedAttempt`.
- الـ tests:
  - `T25_ConnectionLostAfterEndOfData_IsUnknownOutcome`. السيرفر استلم الرسالة كاملة فعلًا، يعني لو كنا عملنا retry كانت هتتكرر.
  - `T16_ConnectionLostAtDataCommand_IsNetworkFailureSafeToRetry`.
  - `LeaseRecovery_CrashBeforeCommitPointIsRequeued_AfterCommitPointIsUnknown`.
- **في البروفة:** الملف `docs/demo-evidence/status-unknown.json`.

**سؤال ممكن يجي بعدها:** "ليه مبعتش الرسالة تاني وخلاص؟ أكيد أحسن من إنها تضيع."
الاتنين وحشين، لكن القرار ده **business decision** مش تقني. لو بعتناها تاني أوتوماتيك، ممكن العميل يستلم الفاتورة مرتين. فبنسيبها ظاهرة في الـ monitoring وتحت الـ `Unknown` count، والـ operator يقرر. وكمان الـ `Message-ID` ثابت في كل المحاولات، فالأنظمة عند المستلم تقدر تكتشف التكرار لو حصل.

---

## 8. إزاي بتمنع تكرار الإيميلات وقت الـ retry؟

**قولها كده:**
بأكتر من طبقة حماية، وكل طبقة بتقفل باب مختلف. فيه idempotency key للـ client، وصف واحد في الـ queue لكل رسالة، و atomic claim عشان مفيش اتنين workers ياخدوا نفس الرسالة، و commit point عشان منعملش retry بعد قبول محتمل، وتتبع لكل recipient لوحده.

**الفكرة:**

| الحماية | بتمنع إيه | فين |
|---|---|---|
| **Idempotency key** (unique index) | الـ client يبعت نفس الـ request مرتين | `EmailDeliveryService.FindDuplicateAsync` |
| **صف واحد في الـ queue لكل رسالة** (unique index) | الرسالة تتحط في الـ queue مرتين | `EmailQueueItemConfiguration` |
| **Atomic claim و lease token** | اتنين workers يبعتوا نفس الرسالة | `EfEmailQueue.ClaimBatchAsync` |
| **Concurrency stamp** | API يلغي رسالة في نفس اللحظة اللي worker بياخدها | `EmailQueueItem.ConcurrencyStamp` |
| **Final-state check** | رسالة خلصت تتبعت تاني | `MessageDeliveryHandler.HandleAsync` |
| **Commit point و `Unknown`** | retry بعد ما السيرفر ممكن يكون قبل | السؤال 7 |
| **تتبع كل recipient** | يتبعت تاني لحد قبلها قبل كده | `EmailMessage.PendingRecipients` |
| **`Message-ID` ثابت** | المستلم يقدر يكتشف التكرار | `EmailMessage.Create` |

**الـ atomic claim:** ده أكيد هيتسأل عليه:

```sql
UPDATE EmailQueue
SET Status = Processing, LeaseOwner = @worker, LeaseToken = @token, LeaseExpiresAtUtc = @expires
WHERE Id IN (@candidates) AND Status = Pending AND AvailableAtUtc <= @now
```

لما اتنين workers يحاولوا ياخدوا نفس الصف، الـ database بتقفل الصف للأول. التاني لما ييجي دوره، الـ `WHERE` بيتقيم تاني، فبيلاقي الحالة بقت `Processing` ومش بيعدل حاجة. بعدها كل worker بيقرا **بس** الصفوف اللي عليها الـ token بتاعه.

**في الكود:**
- `src/SmtpEngine.Persistence/Repositories/Repositories.cs`، في class اسمه `EfEmailQueue`.
- الـ tests:
  - `T19_DuplicateQueueProcessing_ConcurrentWorkersNeverClaimTheSameMessage`: 8 workers على 20 رسالة، وكل رسالة اتعملها محاولة واحدة بالظبط.
  - `T19_ConcurrentClaims_OnTheDatabaseNeverOverlap`: 10 workers على SQLite حقيقي.
  - `T19_IdempotencyKey_ResubmissionReturnsTheOriginalMessage`.
- **في البروفة:** 40 رسالة اتقسموا 19 و21 على الـ 2 workers، وكل رسالة اتعملها محاولة واحدة.

**سؤال ممكن يجي بعدها:** "ليه مستخدمتش `SELECT ... WITH (UPDLOCK, READPAST)`؟"
الطريقة دي شغالة على SQL Server بس. الـ UPDATE الشرطي شغال بنفس الشكل على SQL Server و SQLite، فقدرنا نختبره في الـ integration tests على database حقيقية، ومفيش أي hint مربوط بـ provider معين.

---

## 9. الـ MIME boundaries بتشتغل إزاي؟

**قولها كده:**
الرسالة اللي فيها أكتر من جزء بتعلن عن **boundary** في الـ `Content-Type`. كل جزء بيبدأ بـ `--boundary` في سطر لوحده، وليه headers خاصة بيه. آخر جزء بيتقفل بـ `--boundary--`. والأجزاء ممكن تبقى جوه بعض.

**الفكرة:** الشكل اللي بنبنيه:

```
Content-Type: multipart/mixed; boundary="=_SmtpEngine_A1B2..."

--=_SmtpEngine_A1B2...
Content-Type: multipart/related; boundary="=_SmtpEngine_C3D4..."   ← لو فيه صور inline

  --=_SmtpEngine_C3D4...
  Content-Type: multipart/alternative; boundary="=_SmtpEngine_E5F6..."

    --=_SmtpEngine_E5F6...
    Content-Type: text/plain; charset=utf-8      ← النسخة العادية
    --=_SmtpEngine_E5F6...
    Content-Type: text/html; charset=utf-8       ← الـ HTML آخر واحد، لأن الأخير هو المفضل
    --=_SmtpEngine_E5F6...--

  --=_SmtpEngine_C3D4...
  Content-Type: image/png
  Content-ID: <logo>                             ← الـ HTML بيستخدمها كده: <img src="cid:logo">
  --=_SmtpEngine_C3D4...--

--=_SmtpEngine_A1B2...
Content-Type: application/pdf
Content-Disposition: attachment; filename="report.pdf"
--=_SmtpEngine_A1B2...--
```

- **الأنواع التلاتة:**
  - `mixed`: الرسالة ومعاها attachments.
  - `related`: الـ HTML ومعاه صوره.
  - `alternative`: نفس المحتوى بشكلين، text و HTML.
- **الـ boundary لازم ميظهرش جوه المحتوى أبدًا.** بتاعنا عبارة عن `=_SmtpEngine_` ثم 32 حرف hex عشوائي. وبما إن كل المحتوى base64، والـ base64 مفيهوش حرف `_` أصلًا، فاستحالة يحصل تصادم.
- **Composite pattern:** كل entity إما leaf، يعني محتوى، أو multipart، يعني container فيه entities تانية. والكتابة بتحصل recursive.

**في الكود:**
- `src/SmtpEngine.Infrastructure/Mime/MimeEntities.cs`، وفيه `MimeEntity` و `MimeLeaf` و `MimeMultipart`.
- `src/SmtpEngine.Infrastructure/Mime/MimeMessageBuilder.cs`، الـ method اسمها `BuildBody`.
- الـ tests: `T11_FullStructure_MixedRelatedAlternative` و `Boundaries_AreUniqueAndNeverAppearInsideEncodedContent`.

**سؤال ممكن يجي بعدها:** "والـ BCC بيظهر في الرسالة؟"
لأ خالص. الـ BCC موجود في الـ envelope بس، يعني في `RCPT TO`، وعمره ما بيتكتب في الـ headers. فيه test بيدور على العنوان في الرسالة كلها ومبيلاقيهوش: `T09_BccRecipients_AreNeverWrittenToHeaders`.

---

## 10. الـ attachments بتتعمل لها encoding إزاي؟

**قولها كده:**
الـ SMTP بروتوكول نصي 7-bit، وليه حد أقصى لطول السطر. فالملفات الـ binary بتتحول **base64**: كل 3 bytes بيبقوا 4 حروف ASCII، والحجم بيزيد حوالي 33%. وبنقسمها سطور كل سطر 76 حرف، ونحط `Content-Transfer-Encoding: base64`.

**الفكرة:**
- **كل attachment ليه:**
  - `Content-Type`، زي `application/pdf`.
  - `Content-Disposition: attachment; filename=...`.
  - `Content-Transfer-Encoding: base64`.
- **الصور الـ inline** بيبقى معاها `Content-Disposition: inline` و `Content-ID`.
- **أسماء الملفات العربي** بتتكتب بـ **RFC 2231**، زي `filename*=UTF-8''%D8%AA...`، ومعاها `name=` القديم عشان البرامج القديمة.
- **الـ Subject العربي** بيتكتب بـ **RFC 2047** encoded words، زي `=?UTF-8?B?...?=`. كل word أقصاه 75 حرف، وبنقسم على حدود الحروف عشان ميتقطعش حرف عربي من النص.
- **النتيجة:** كل byte بيتبعت على الخط ASCII. يعني مش محتاجين السيرفر يدعم `8BITMIME` ولا `SMTPUTF8`، والرسالة بتشتغل مع أي سيرفر.
- **قبل الـ encoding بنعمل validation:**
  - الحجم، وعدد الملفات، والامتدادات الممنوعة زي `.exe` و `.ps1`.
  - إن نوع الملف المكتوب يطابق محتواه الحقيقي (magic number). يعني ملف `.exe` متسمي `photo.png` بيترفض.

**في الكود:**
- `MimeWriter.WriteBase64` في `MimeEntities.cs`، وفيه التقسيم لـ 76 حرف.
- `src/SmtpEngine.Infrastructure/Mime/MimeHeaderEncoder.cs`، وفيه RFC 2047 و 2231.
- `src/SmtpEngine.Application/Security/AttachmentContentInspector.cs`.
- الـ tests:
  - `T11_Attachment_IsBase64EncodedInMultipartMixed`، وبيتأكد إن كل سطر طوله 76 أو أقل، وإن الـ decode بيرجع نفس الـ bytes.
  - `T12_ArabicSubjectBodyAndNames_AreEncodedAsUtf8`.
  - `AttachmentInspector_BlocksDisguisedExecutables`.

**وإيه هو الـ dot-stuffing؟** (ممكن يتسأل)
علامة نهاية الـ DATA هي سطر فيه `.` لوحدها. طب لو الرسالة نفسها فيها سطر بيبدأ بـ `.`؟ بنضيف `.` زيادة قبله، فيبقى `..`، والسيرفر بيشيلها لما يستلم. ده موجود في `SmtpDataEncoder.cs`، والـ test اللي بيثبته `DotStuffing_LinesStartingWithDotSurviveTheRoundTrip`.

---

## 11. إيه الفرق بين الـ transient والـ permanent errors؟

**قولها كده:**
الـ **transient** يعني الرسالة ممكن تنجح لو جربنا بعدين، زي كل الـ `4xx` ومشاكل الشبكة اللي بتحصل قبل الـ commit point. دول بنعمل لهم retry بـ exponential backoff، ولو المحاولات خلصت بيروحوا الـ DLQ. الـ **permanent** يعني تكرار المحاولة مش هيفيد، زي `5xx`. دول بنقفلهم على `Rejected` ومفيش retry.

**الفكرة:** الـ classifier عندنا مش بيبص على أول رقم بس، بيبص كمان على **المرحلة** اللي الفشل حصل فيها:

| الحالة | التصنيف | الإجراء |
|---|---|---|
| `421`، `450`، `451`، `452`، `454` | Transient | retry |
| timeout أو connection reset أو DNS، **قبل** الـ commit point | Network | retry |
| `550`، `552`، `553`، `554` جوه المعاملة | Permanent | `Rejected` |
| `530`، `534`، `535`، `538` | Authentication | `Failed`، الباسورد الغلط مش هيصلح نفسه |
| `5xx` قبل `MAIL FROM`، أو certificate غلط، أو مفيش STARTTLS | Configuration | `Failed` |
| صمت بعد الـ `.` | UnknownOutcome | `Unknown` |

- **الـ backoff:** معادلته `delay = min(max, base × 2^(n-1)) × (1 ± 20%)`. القيم الافتراضية: 30 ثانية، ثم 60، ثم 120، وهكذا لحد ساعة كحد أقصى.
- **الـ jitter (± 20%):** لو 1000 رسالة فشلوا في نفس اللحظة، مش هيرجعوا يضربوا السيرفر كلهم في نفس الثانية.
- **مفيش retry method منفصلة:** الـ retry عبارة عن صف في الـ queue عليه `AvailableAtUtc` في المستقبل، ونفس الـ worker loop بياخده لما ميعاده ييجي. التاسك كاتب صراحة إنه مش عايز retry method محدش بيناديها، وده بيحل المشكلة دي من الأساس.
- **الـ partial acceptance:** لو recipient من 3 رد `450`، اللي قبلوا خلاص بيتقفلوا، والـ retry بيروح للي اتأجل بس.

**في الكود:**
- `src/SmtpEngine.Application/Delivery/SmtpErrorClassifier.cs`، وده **مكان واحد** بيقرر كل حاجة.
- `src/SmtpEngine.Application/Delivery/RetryPolicy.cs`.
- `src/SmtpEngine.Application/Delivery/MessageDeliveryHandler.cs`، الـ method اسمها `ApplyFailure`.
- الـ tests:
  - `T17_TransientFailure_IsRetriedByTheWorkerAfterTheBackoff`. ده بيثبت إن الرسالة **متتاخدش** قبل الميعاد، وتتاخد بعده.
  - `T17_BackoffGrowsExponentiallyBetweenAttempts`، والأوقات فيه 30 ثم 60.
  - `T18_PermanentFailure_IsNotRetried` و `T20_ExhaustedRetries_MoveTheMessageToTheDeadLetterQueue`.
- **في البروفة:** الملفات `status-450-first.json` ثم `status-450-final.json`.

**سؤال ممكن يجي بعدها:** "والـ DLQ بيحصل فيها إيه؟"
الرسالة بتفضل محفوظة فيها ومعاها السبب وعدد المحاولات وآخر كود. الـ operator يقدر:
- يشوفها من `GET /api/dead-letters`.
- يرجعها الـ queue من `POST /api/dead-letters/{id}/requeue`، بعد ما يصلح المشكلة مثلًا.

ولو المشكلة كانت الـ configuration بنفسها، يقدر يعطلها، وساعتها الرسايل بتستنى **من غير** ما تستهلك محاولات.

---

## 12. إزاي بتدير الـ SMTP connections المتزامنة بأمان؟

**قولها كده:**
عندنا **connection pool** لكل configuration، وعليه semaphore بيحدد أقصى عدد connections متفتحة في نفس الوقت. وفيه كمان حد أقصى على مستوى الـ process كله. الـ session بيستخدمها معاملة واحدة بس في المرة، وبتتعاد بس لو حالتها نضيفة. وبنعملها health check بـ `NOOP` لو كانت قاعدة فاضية، وبتتقفل بعد idle timeout، ودايمًا بتتعملها dispose.

**الفكرة:**
- **ليه الـ pool مهم؟** فتح connection جديد معناه TCP، ثم EHLO، ثم STARTTLS، ثم TLS handshake، ثم EHLO، ثم AUTH، وده حوالي 7 round trips. إعادة الاستخدام بتبدأ من `MAIL FROM` على طول. قسناها وطلعت **أسرع من 24 لـ 33 مرة**، والتفاصيل في `docs/performance.md`.
- **الأمان:**
  1. **الحد الأقصى:** semaphore بعدد `MaxConcurrentConnections`. السيرفرات بترد بـ "421 Too many connections" لو عدينا الحد.
  2. **الـ lease:** الـ session مع معاملة واحدة بس، ومش بتتشارك بين threads.
  3. **حالة نضيفة بس:** بنرجعها الـ pool بعد `250`، أو بعد رد سلبي بشرط إن `RSET` ينجح. لو حصل timeout أو protocol error أو `421`، بنقفلها.
  4. **السيرفر ممكن يقفل الـ connection الفاضية:** فبنعمل `NOOP` قبل ما نعيد استخدامها. ولو ماتت قبل `MAIL FROM`، بنجرب connection جديد مرة واحدة من غير ما ده يعتبر محاولة، لأن مفيش حاجة اتبعتت.
  5. **تعديل الـ configuration:** الـ pool مربوط بالـ **version** بتاعة الـ configuration. لو اتغير الباسورد، الـ connections القديمة بتتقفل ومش بتتعاد.
  6. **`await using`:** الـ session دايمًا بترجع الـ pool أو بتتقفل، حتى لو حصل exception.
  7. **Rate limiter:** لكل configuration، بعدد رسايل في الدقيقة، عشان حدود الـ providers زي Gmail.
- **الـ trade-off:** إعادة الاستخدام سريعة، لكن بتسيب sockets مفتوحة، ولازم نتأكد إن الـ session نضيفة. فتح connection جديد كل مرة أبسط، لكنه بطيء، وممكن الـ provider يعمل throttling بسببه. اخترنا إعادة الاستخدام كـ default، وفيه option يقفلها.

**في الكود:**
- `src/SmtpEngine.Infrastructure/Smtp/Client/SmtpConnectionPool.cs`.
- `src/SmtpEngine.Infrastructure/Smtp/SmtpTransport.cs`، وفيه `TryRecoverSessionAsync` (الـ RSET) و `IsStaleConnectionFailure`.
- الـ tests:
  - `ConnectionPool_RespectsPerConfigurationConcurrencyLimit`: السيرفر عمره ما شاف أكتر من 2 connections.
  - `T22_ConcurrentProcessing_DeliversAllMessagesWithinConnectionLimits`.
  - `ConnectionReuse_StaleConnectionIsReplacedTransparently`.
  - `ConnectionReusePerformanceTests`.

---

## أسئلة تانية ممكن تيجي

**"ليه Clean Architecture؟ وإيه فايدة كل الـ interfaces دي؟"**
الـ dependencies ماشية لجوه بس، وده متثبت بـ `ArchitectureTests`. الـ Domain مبيعتمدش على أي حاجة، والـ Application مبيعرفش EF ولا sockets. وكل interface ليه implementation حقيقي وسبب عشان يتعمل. الدليل الأقوى إن نفس سيناريوهات الـ engine بتشتغل مرتين بالظبط: مرة على in-memory store ومرة على SQLite، من غير ما نغير سطر في الـ Application.

**"إيه الـ design patterns اللي استخدمتها؟"**
- **Strategy:** للـ authenticators والـ retry policy.
- **Factory:** لإنشاء الـ connections والـ sessions.
- **Object Pool:** للـ connections.
- **Composite:** لبنية الـ MIME.
- **Aggregate و state machine:** في `EmailMessage`. أي انتقال حالة مش مسموح بيرمي `InvalidStateException`.
- **Unit of Work و Repository:** للـ persistence.
- **Options pattern مع validation:** عشان مفيش magic numbers، وأي إعداد غلط بيوقع البرنامج وهو بيبدأ.

**"ليه الـ API منفصل عن الـ Worker؟"**
عشان كل واحد يكبر لوحده. تقدر تشغل 5 workers وAPI واحد، والـ database هي اللي بتنسق بينهم عن طريق الـ atomic claim. وكمان لو الـ worker وقع، الـ API بيفضل يستقبل رسايل عادي.

**"إزاي بتمنع header injection؟"**
أي `\r` أو `\n` جوه الـ subject أو الأسماء أو قيم الـ headers بيترفض في 3 أماكن: في الـ domain، وفي الـ validator، وفي الـ MIME encoder نفسه. يعني حتى لو حد عدّى من طبقة، التانية بتمسكه. كمان العناوين بتتعملها validation صارمة، فمحدش يقدر يحقن أمر `RCPT TO` جوه إيميل. والـ `From` لازم يكون من domain الـ configuration، عشان محدش يستخدم الـ engine ينتحل شخصية domain تاني. الـ tests بتاعة ده: `T21_*`.

**"اختبرت إزاي من غير سيرفر حقيقي؟"**
كتبنا `FakeSmtpServer` بنفسنا. سيرفر SMTP حقيقي على socket، فيه STARTTLS بـ certificate، و AUTH، ونقدر نتحكم في رده على كل أمر: نخليه يرد بـ 450 أو 550، أو يتأخر، أو يقفل الاتصال في أي لحظة. ومعاه اختبرنا كمان على **Gmail حقيقي** ونجح، والنتيجة في `docs/test-results/real-provider.trx`.

**"ليه بتستخدم `TimeProvider`؟"**
عشان نختبر الـ retry من غير ما نستنى. الـ test بيقدّم الساعة 31 ثانية ويتأكد إن الـ worker أخد الرسالة، بدل `Thread.Sleep`. ده بيخلي الـ tests سريعة ونتيجتها ثابتة كل مرة.

---

## ترتيب الـ demo المقترح (15 دقيقة)

1. **دقيقة، الكود:** افتح `SmtpConnection.cs` (فيه `TcpClient` و `SslStream`)، و `SmtpClientSession.cs`، والـ csproj اللي مفيهوش أي SMTP package، و `ArchitectureTests`.
2. **دقيقتين، الـ Validate:** من Swagger، اعمل `POST /api/smtp-configurations/{id}/validate` واعرض الـ transcript. وريه الـ STARTTLS، والـ EHLO التاني، والـ `<redacted>`.
3. **دقيقتين، HTML وعربي:** ابعت الاتنين، واعرض الـ status والـ attempts ومعاهم الـ transcript. ولو معاك Gmail، افتح الرسالة اللي وصلت.
4. **3 دقايق، الـ 450 والـ retry:** اعرض `RetryScheduled` وبعدها `Accepted`، ومعاهم الـ attempts: الأولى 450 والتانية 250.
5. **دقيقة، الـ 550:** اعرض `Rejected`، ومحاولة واحدة، ومفيش ميعاد retry.
6. **3 دقايق، الـ Unknown:** اشرح الجدول اللي في السؤال 7، واعرض الـ `409`، وبعدها الـ retry بـ `acceptPossibleDuplicate`.
7. **دقيقة، الـ workers:** ابعت bulk، وبعدين اعرض الـ `workerId` المختلف في الـ attempts، واعرض سطر الـ pool في الـ worker log.
8. **دقيقة، الـ credentials:** اعرض `hasPassword`، وعمود `v1:k1:...` في الـ database، ووريه إن الباسورد مش موجود في الـ logs.
9. **دقيقة، الـ monitoring:** اعرض `summary` و `response-codes` و `configuration-health`.

**قبلها بساعة** شغّل `scripts\demo-rehearsal.ps1` واتأكد إن النتيجة 26 من 26.
