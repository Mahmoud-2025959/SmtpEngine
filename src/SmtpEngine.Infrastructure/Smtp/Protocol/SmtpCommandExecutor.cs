using SmtpEngine.Application.Smtp;
using SmtpEngine.Infrastructure.Smtp.Connection;

namespace SmtpEngine.Infrastructure.Smtp.Protocol;

/// <summary>Sends one command, reads its reply and validates the reply code before the caller proceeds.</summary>
public interface ISmtpCommandExecutor
{
    Task<SmtpReply> ExecuteAsync(string command, string? transcriptLine, CancellationToken cancellationToken);

    /// <summary>Executes and throws <see cref="SmtpSessionException"/> unless the reply code is one of <paramref name="expectedCodes"/>.</summary>
    Task<SmtpReply> ExpectAsync(string command, string? transcriptLine, CancellationToken cancellationToken, params int[] expectedCodes);

    Task<SmtpReply> ReadAsync(CancellationToken cancellationToken);
}

public sealed class SmtpCommandExecutor : ISmtpCommandExecutor
{
    private readonly ISmtpConnection _connection;

    public SmtpCommandExecutor(ISmtpConnection connection)
    {
        _connection = connection;
    }

    public async Task<SmtpReply> ExecuteAsync(string command, string? transcriptLine, CancellationToken cancellationToken)
    {
        await _connection.WriteLineAsync(command, transcriptLine, cancellationToken);
        return await _connection.ReadReplyAsync(cancellationToken);
    }

    public async Task<SmtpReply> ExpectAsync(string command, string? transcriptLine, CancellationToken cancellationToken, params int[] expectedCodes)
    {
        var reply = await ExecuteAsync(command, transcriptLine, cancellationToken);
        if (!expectedCodes.Contains(reply.Code))
        {
            throw SmtpSessionException.Unexpected(transcriptLine ?? FirstWord(command), reply);
        }

        return reply;
    }

    public Task<SmtpReply> ReadAsync(CancellationToken cancellationToken) => _connection.ReadReplyAsync(cancellationToken);

    private static string FirstWord(string command)
    {
        var space = command.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? command : command[..space];
    }
}
