using System.Collections.Concurrent;
using GooseSlackBridge.Execution;
using GooseSlackBridge.Models;
using GooseSlackBridge.Parsing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SlackNet;
using SlackNet.Events;
using SlackNet.Interaction;
using SlackNet.WebApi;

namespace GooseSlackBridge.Slack;

public sealed class GooseSlashHandler(
    GooseProcessRunner runner,
    ISlackApiClient slack,
    IConfiguration configuration,
    ILogger<GooseSlashHandler> logger) : ISlashCommandHandler, IEventHandler<MessageEvent>
{
    private const int MessageLimit = 3800;
    private readonly ConcurrentDictionary<string, string> _threadSessionNames = new(StringComparer.Ordinal);

    public Task<SlashCommandResponse> Handle(SlashCommand command)
    {
        var allowedUserId = configuration["Slack:AllowedUserId"];
        if (string.IsNullOrEmpty(allowedUserId) ||
            !string.Equals(command.UserId, allowedUserId, StringComparison.Ordinal))
        {
            return Task.FromResult(new SlashCommandResponse
            {
                ResponseType = ResponseType.Ephemeral,
                Message = new Message { Text = "You are not authorized to use this Goose bridge." }
            });
        }

        var request = GooseCommandParser.Parse(command.Text);
        _ = Task.Run(() => StartSlashRunAsync(command.ChannelId, request));
        return Task.FromResult(new SlashCommandResponse
        {
            ResponseType = ResponseType.InChannel,
            Message = new Message { Text = "Goose request accepted. Starting in a thread..." }
        });
    }

    public async Task Handle(MessageEvent slackEvent)
    {
        var allowedUserId = configuration["Slack:AllowedUserId"];
        if (slackEvent.BotId is not null ||
            slackEvent.ThreadTs is null ||
            string.IsNullOrEmpty(allowedUserId) ||
            !string.Equals(slackEvent.User, allowedUserId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(slackEvent.Text))
            return;

        var sessionKey = GetSessionKey(slackEvent.Channel, slackEvent.ThreadTs);
        var request = GooseCommandParser.Parse(slackEvent.Text);
        if (request.Command == GooseCommandType.RunPrompt)
            request = request with
            {
                Resume = true,
                SessionName = _threadSessionNames.GetValueOrDefault(sessionKey, sessionKey)
            };

        await StartThreadReplyAsync(slackEvent.Channel, slackEvent.ThreadTs, sessionKey, request);
    }

    private async Task StartSlashRunAsync(string channel, GooseRequest request)
    {
        try
        {
            var root = await slack.Chat.PostMessage(new Message
            {
                Channel = channel,
                Text = "Goose is starting..."
            });
            var sessionKey = GetSessionKey(channel, root.Ts);
            if (!request.NoSession)
                _threadSessionNames[sessionKey] = request.SessionName ?? sessionKey;
            await ExecuteAndUpdateAsync(channel, root.Ts, root.Ts, sessionKey, request);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unable to start a Goose slash-command run");
        }
    }

    private async Task StartThreadReplyAsync(string channel, string threadTs, string sessionKey, GooseRequest request)
    {
        try
        {
            var reply = await slack.Chat.PostMessage(new Message
            {
                Channel = channel,
                ThreadTs = threadTs,
                Text = "Goose is working..."
            });
            await ExecuteAndUpdateAsync(channel, threadTs, reply.Ts, sessionKey, request);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unable to start a Goose thread reply for {SessionKey}", sessionKey);
        }
    }

    private async Task ExecuteAndUpdateAsync(
        string channel,
        string threadTs,
        string responseTs,
        string sessionKey,
        GooseRequest request)
    {
        try
        {
            var lastProgressUpdate = DateTimeOffset.MinValue;
            var result = await runner.ExecuteAsync(
                request,
                sessionKey,
                async progress =>
                {
                    await UpdateMessageAsync(channel, responseTs, progress);
                    lastProgressUpdate = DateTimeOffset.UtcNow;
                });
            if (lastProgressUpdate != DateTimeOffset.MinValue)
            {
                var elapsed = DateTimeOffset.UtcNow - lastProgressUpdate;
                if (elapsed < TimeSpan.FromMilliseconds(1500))
                    await Task.Delay(TimeSpan.FromMilliseconds(1500) - elapsed);
            }
            var chunks = SplitMessage(string.IsNullOrWhiteSpace(result) ? "Goose completed without text output." : result);
            await UpdateMessageAsync(channel, responseTs, chunks[0]);
            foreach (var chunk in chunks.Skip(1))
            {
                await slack.Chat.PostMessage(new Message
                {
                    Channel = channel,
                    ThreadTs = threadTs,
                    Text = chunk
                });
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Goose run failed for session {SessionKey}", sessionKey);
            await UpdateMessageAsync(channel, responseTs, $"Goose run failed: {exception.Message}");
        }
    }

    private Task UpdateMessageAsync(string channel, string responseTs, string text) =>
        slack.Chat.Update(new MessageUpdate
        {
            ChannelId = channel,
            Ts = responseTs,
            Text = TruncateMessage(text)
        });

    private static string GetSessionKey(string channel, string threadTs) =>
        $"slack_{channel}_{threadTs.Replace('.', '_')}";

    private static string TruncateMessage(string text) =>
        text.Length <= MessageLimit
            ? text
            : $"…{text[^(MessageLimit - 1)..]}";

    private static List<string> SplitMessage(string text)
    {
        var chunks = new List<string>();
        while (text.Length > MessageLimit)
        {
            var splitAt = text.LastIndexOf('\n', MessageLimit);
            if (splitAt < MessageLimit / 2)
                splitAt = MessageLimit;
            chunks.Add(text[..splitAt]);
            text = text[splitAt..].TrimStart('\n');
        }
        chunks.Add(text);
        return chunks;
    }
}
