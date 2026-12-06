using System.Text;
using GooseSlackBridge.Models;

namespace GooseSlackBridge.Parsing;

public static class GooseCommandParser
{
    public static GooseRequest Parse(string? input)
    {
        var tokens = Tokenize(input ?? string.Empty);
        if (tokens.Count == 0)
            return new GooseRequest(GooseCommandType.Help);

        return tokens[0].ToLowerInvariant() switch
        {
            "help" => new GooseRequest(GooseCommandType.Help),
            "status" => new GooseRequest(GooseCommandType.Status),
            "sessions" => new GooseRequest(GooseCommandType.SessionList),
            "cancel" => new GooseRequest(GooseCommandType.Cancel, SessionName: tokens.ElementAtOrDefault(1)),
            "mode" => ParseMode(tokens),
            "recipe" => ParseRecipe(tokens),
            "schedule" => ParseSchedule(tokens),
            "model" => ParseModel(tokens),
            _ => ParseRun(tokens)
        };
    }

    private static GooseRequest ParseMode(IReadOnlyList<string> tokens)
    {
        if (tokens.Count != 2 || !new[] { "auto", "smart_approve", "chat" }.Contains(tokens[1], StringComparer.OrdinalIgnoreCase))
            return new GooseRequest(GooseCommandType.Help);
        return new GooseRequest(GooseCommandType.SetMode, ModeOverride: tokens[1].ToLowerInvariant());
    }

    private static GooseRequest ParseRecipe(IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 2 && tokens[1].Equals("list", StringComparison.OrdinalIgnoreCase))
            return new GooseRequest(GooseCommandType.RecipeList);
        if (tokens.Count < 3 || !tokens[1].Equals("run", StringComparison.OrdinalIgnoreCase))
            return new GooseRequest(GooseCommandType.Help);

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in tokens.Skip(3))
        {
            var separator = token.IndexOf('=');
            if (separator <= 0)
                return new GooseRequest(GooseCommandType.Help);
            parameters[token[..separator]] = token[(separator + 1)..];
        }

        return new GooseRequest(GooseCommandType.RecipeRun, RecipeName: tokens[2], RecipeParams: parameters);
    }

    private static GooseRequest ParseSchedule(IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 2 && tokens[1].Equals("list", StringComparison.OrdinalIgnoreCase))
            return new GooseRequest(GooseCommandType.ScheduleList);
        if (tokens.Count == 3 && tokens[1].Equals("run", StringComparison.OrdinalIgnoreCase))
            return new GooseRequest(GooseCommandType.ScheduleRunNow, ScheduleId: tokens[2]);
        if (tokens.Count == 3 && tokens[1].Equals("remove", StringComparison.OrdinalIgnoreCase))
            return new GooseRequest(GooseCommandType.ScheduleRemove, ScheduleId: tokens[2]);
        if (tokens.Count == 5 && tokens[1].Equals("add", StringComparison.OrdinalIgnoreCase))
            return new GooseRequest(
                GooseCommandType.ScheduleAdd,
                ScheduleId: tokens[2],
                CronExpression: tokens[3],
                RecipeName: tokens[4]);
        return new GooseRequest(GooseCommandType.Help);
    }

    private static GooseRequest ParseModel(IReadOnlyList<string> tokens)
    {
        var action = tokens.ElementAtOrDefault(1)?.ToLowerInvariant();
        return action switch
        {
            null or "current" or "list" when tokens.Count <= 2 => new GooseRequest(GooseCommandType.ModelStatus),
            "search" when tokens.Count > 2 => new GooseRequest(GooseCommandType.ModelSearch, Prompt: string.Join(' ', tokens.Skip(2))),
            "set" when tokens.Count == 3 => new GooseRequest(GooseCommandType.ModelSet, ModelOverride: tokens[2]),
            "replace" when tokens.Count == 4 => new GooseRequest(GooseCommandType.ModelReplace, OldModel: tokens[2], ModelOverride: tokens[3]),
            "delete" when tokens.Count == 3 => new GooseRequest(GooseCommandType.ModelDelete, ModelOverride: tokens[2]),
            _ when tokens.Count == 3 => new GooseRequest(
                GooseCommandType.SetModelOverride,
                ProviderOverride: tokens[1],
                ModelOverride: tokens[2]),
            _ => new GooseRequest(GooseCommandType.Help)
        };
    }

    private static GooseRequest ParseRun(IReadOnlyList<string> tokens)
    {
        var request = new GooseRequest(GooseCommandType.RunPrompt);
        var prompt = new List<string>();
        var optionsEnded = false;
        var index = 0;
        while (index < tokens.Count)
        {
            var token = tokens[index++];
            if (optionsEnded || !token.StartsWith("-", StringComparison.Ordinal))
            {
                prompt.Add(token);
                optionsEnded = true;
                continue;
            }

            switch (token)
            {
                case "--":
                    optionsEnded = true;
                    break;
                case "-r":
                    request = request with { Resume = true };
                    if (index + 1 < tokens.Count && !tokens[index].StartsWith("-", StringComparison.Ordinal))
                        request = request with { SessionName = tokens[index++] };
                    break;
                case "--resume":
                    request = request with { Resume = true };
                    break;
                case "--no-session":
                    request = request with { NoSession = true };
                    break;
                case "-n":
                case "--name":
                    if (!TryTakeValue(tokens, ref index, out var sessionName))
                        return new GooseRequest(GooseCommandType.Help);
                    request = request with { SessionName = sessionName };
                    break;
                case "--dir":
                    if (!TryTakeValue(tokens, ref index, out var workingDirectory))
                        return new GooseRequest(GooseCommandType.Help);
                    request = request with { WorkingDirectory = workingDirectory };
                    break;
                case "--provider":
                    if (!TryTakeValue(tokens, ref index, out var provider))
                        return new GooseRequest(GooseCommandType.Help);
                    request = request with { ProviderOverride = provider };
                    break;
                case "--model":
                    if (!TryTakeValue(tokens, ref index, out var model))
                        return new GooseRequest(GooseCommandType.Help);
                    request = request with { ModelOverride = model };
                    break;
                case "--ext":
                    if (!TryTakeValue(tokens, ref index, out var extensions))
                        return new GooseRequest(GooseCommandType.Help);
                    request = request with { BuiltinExtensions = extensions };
                    break;
                default:
                    return new GooseRequest(GooseCommandType.Help);
            }
        }

        var promptText = string.Join(' ', prompt).Trim();
        return promptText.Length == 0
            ? new GooseRequest(GooseCommandType.Help)
            : request with { Prompt = promptText };
    }

    private static bool TryTakeValue(IReadOnlyList<string> tokens, ref int index, out string value)
    {
        value = string.Empty;
        if (index >= tokens.Count || tokens[index].StartsWith("-", StringComparison.Ordinal))
            return false;
        value = tokens[index++];
        return value.Length > 0;
    }

    private static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        var token = new StringBuilder();
        char quote = '\0';
        var escaping = false;
        var tokenStarted = false;

        foreach (var character in input)
        {
            if (escaping)
            {
                if (quote != '\0' && character != quote && character != '\\')
                    token.Append('\\');
                token.Append(character);
                escaping = false;
                tokenStarted = true;
                continue;
            }

            if (character == '\\' && quote != '\0')
            {
                escaping = true;
                continue;
            }

            if (quote != '\0')
            {
                if (character == quote)
                    quote = '\0';
                else
                    token.Append(character);
                tokenStarted = true;
                continue;
            }

            if (character == '"' ||
                (character == '\'' && (!tokenStarted || (token.Length > 0 && token[^1] == '='))))
            {
                quote = character;
                tokenStarted = true;
            }
            else if (char.IsWhiteSpace(character))
            {
                if (tokenStarted)
                {
                    tokens.Add(token.ToString());
                    token.Clear();
                    tokenStarted = false;
                }
            }
            else
            {
                token.Append(character);
                tokenStarted = true;
            }
        }

        if (escaping || quote != '\0')
            return [];
        if (tokenStarted)
            tokens.Add(token.ToString());
        return tokens;
    }
}
