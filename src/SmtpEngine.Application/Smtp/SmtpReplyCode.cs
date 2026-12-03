namespace SmtpEngine.Application.Smtp;

/// <summary>SMTP reply codes used by the engine (RFC 5321 §4.2.3, RFC 4954, RFC 3207).</summary>
public static class SmtpReplyCode
{
    public const int ServiceReady = 220;
    public const int ServiceClosing = 221;
    public const int AuthenticationSucceeded = 235;
    public const int Ok = 250;
    public const int UserNotLocalWillForward = 251;
    public const int CannotVerifyWillAttempt = 252;
    public const int AuthenticationChallenge = 334;
    public const int StartMailInput = 354;
    public const int ServiceUnavailable = 421;
    public const int MailboxUnavailableTemporarily = 450;
    public const int LocalProcessingError = 451;
    public const int InsufficientStorage = 452;
    public const int TemporaryAuthenticationFailure = 454;
    public const int SyntaxError = 500;
    public const int ParameterSyntaxError = 501;
    public const int CommandNotImplemented = 502;
    public const int BadSequence = 503;
    public const int ParameterNotImplemented = 504;
    public const int AuthenticationRequired = 530;
    public const int AuthenticationMechanismTooWeak = 534;
    public const int AuthenticationCredentialsInvalid = 535;
    public const int EncryptionRequiredForAuthentication = 538;
    public const int MailboxUnavailable = 550;
    public const int UserNotLocal = 551;
    public const int MessageSizeExceeded = 552;
    public const int MailboxNameNotAllowed = 553;
    public const int TransactionFailed = 554;
    public const int ParametersNotRecognized = 555;

    public static bool IsAuthenticationFailure(int code) =>
        code is AuthenticationRequired or AuthenticationMechanismTooWeak or AuthenticationCredentialsInvalid or EncryptionRequiredForAuthentication;

    public static bool IsAcceptedRecipient(int code) =>
        code is Ok or UserNotLocalWillForward or CannotVerifyWillAttempt;
}
